using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace TuneShelf.Core.Online;

/// <summary>共有 HttpClient とサービスごとのアクセス間隔制御。</summary>
public static class Http
{
    public const string AppVersion = "0.26.0";
    /// <summary>MusicBrainz の規約に従いアプリ名を名乗る (個人情報は含めない)。</summary>
    public static readonly string UserAgent = $"TuneShelf/{AppVersion} ( Windows desktop music tag editor )";

    public static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return h;
    }

    private static readonly Dictionary<string, (SemaphoreSlim Gate, DateTime Last)> _gates = new();

    /// <summary>同じホストへのアクセスを minInterval 以上空ける (MusicBrainz は 1 秒 1 回まで)。</summary>
    public static async Task ThrottleAsync(string key, TimeSpan minInterval, CancellationToken ct)
    {
        SemaphoreSlim gate;
        lock (_gates)
        {
            if (!_gates.TryGetValue(key, out var g)) _gates[key] = g = (new SemaphoreSlim(1, 1), DateTime.MinValue);
            gate = g.Gate;
        }
        await gate.WaitAsync(ct);
        try
        {
            DateTime last;
            lock (_gates) last = _gates[key].Last;
            var wait = last + minInterval - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            lock (_gates) _gates[key] = (gate, DateTime.UtcNow);
        }
        finally { gate.Release(); }
    }

    public static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var res = await Client.GetAsync(url, ct);
            // iTunes はアクセスが多すぎると 403 を返すので、それも一時的な制限として扱う
            if (res.StatusCode is (HttpStatusCode)503 or (HttpStatusCode)429 or (HttpStatusCode)502 or (HttpStatusCode)504 ||
                (res.StatusCode == HttpStatusCode.Forbidden && url.Contains("itunes.apple.com")))
            {
                // 混雑・レート制限: Retry-After (なければ 3,6,12 秒) 待って再試行。Wikidata は指示どおり最大 60 秒待つ
                var wikidata = url.Contains("wikidata.org");
                if (attempt >= (wikidata ? 4 : 2)) throw new HttpRequestException($"サーバーが混雑しているか、一時的に利用できません (HTTP {(int)res.StatusCode})。少し待ってから再試行してください。");
                var wait = res.Headers.RetryAfter?.Delta
                    ?? (res.Headers.RetryAfter?.Date is { } until ? until - DateTimeOffset.UtcNow : (TimeSpan?)null)
                    ?? TimeSpan.FromSeconds(3 << attempt);
                var max = TimeSpan.FromSeconds(wikidata ? 60 : 10);
                await Task.Delay(wait > max ? max : wait < TimeSpan.Zero ? TimeSpan.FromSeconds(1) : wait, ct);
                continue;
            }
            res.EnsureSuccessStatusCode();
            await using var s = await res.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(s, cancellationToken: ct);
        }
    }

    public static async Task<byte[]> GetBytesAsync(string url, CancellationToken ct)
    {
        // 画像・バイナリは「JSON しか受け付けない」と伝えると断るサーバー (AccurateRip など) があるので、何でも受け付ける
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd("*/*");
        using var res = await Client.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    public static string Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public static int Int(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    public static JsonElement Arr(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v : default;

    public static IEnumerable<JsonElement> Items(this JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    public static JsonElement Obj(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
}
