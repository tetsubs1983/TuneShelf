using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace TuneShelf.Core.Online;

/// <summary>音声指紋で見つかった曲 (どの盤の何曲目か)。</summary>
public sealed record AcoustMatch(
    double Score, string RecordingId, string Title, string Artist, TimeSpan Length,
    string ReleaseId, string Album, string AlbumArtist, string Year, string Country,
    int Disc, int DiscCount, int Track, int TrackCount);

/// <summary>
/// AcoustID (https://acoustid.org): 音声指紋 (Chromaprint) から MusicBrainz の曲・盤を探すオープンなデータベース。
/// 利用には無料の API キー (アプリケーション キー) が必要。アクセスは 1 秒 3 回まで。
/// </summary>
public static class AcoustId
{
    /// <summary>API キーを登録するページ。</summary>
    public const string RegisterUrl = "https://acoustid.org/new-application";

    private static Task Throttle(CancellationToken ct) => Http.ThrottleAsync("acoustid", TimeSpan.FromMilliseconds(350), ct);

    /// <summary>指紋と長さで検索し、曲 × 盤 × 何曲目 の候補を返す (一致度の高い順)。</summary>
    public static async Task<List<AcoustMatch>> LookupAsync(string apiKey, string fingerprint, TimeSpan duration, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("AcoustID の API キーが設定されていません");
        JsonDocument doc;
        for (var attempt = 0; ; attempt++)
        {
            await Throttle(ct);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client"] = apiKey.Trim(),
                ["format"] = "json",
                ["duration"] = ((int)Math.Round(duration.TotalSeconds)).ToString(),
                ["fingerprint"] = fingerprint,
                ["meta"] = "recordings releases tracks compress",
            });
            using var res = await Http.Client.PostAsync("https://api.acoustid.org/v2/lookup", form, ct);
            if (res.StatusCode is HttpStatusCode.ServiceUnavailable or (HttpStatusCode)429 or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), ct);
                continue;
            }
            await using var s = await res.Content.ReadAsStreamAsync(ct);
            doc = await JsonDocument.ParseAsync(s, cancellationToken: ct);
            break;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.Str("status") != "ok")
            {
                var msg = root.Obj("error").Str("message");
                throw new HttpRequestException(msg.Contains("invalid API key", StringComparison.OrdinalIgnoreCase) || msg.Contains("client", StringComparison.OrdinalIgnoreCase)
                    ? "AcoustID の API キーが正しくありません (" + msg + ")" : "AcoustID: " + (msg == "" ? "検索に失敗しました" : msg));
            }
            return Parse(root);
        }
    }

    /// <summary>検索結果 (JSON) を「曲 × 盤 × 何曲目」の一覧にする。</summary>
    public static List<AcoustMatch> Parse(JsonElement root)
    {
        var list = new List<AcoustMatch>();
        foreach (var r in root.Arr("results").Items())
        {
            var score = r.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetDouble() : 0;
            foreach (var rec in r.Arr("recordings").Items())
            {
                var recArtist = Artists(rec.Arr("artists"));
                var recLen = TimeSpan.FromSeconds(rec.Int("duration"));
                var title = rec.Str("title");
                var releases = rec.Arr("releases").Items().ToList();
                if (releases.Count == 0)
                {
                    if (title != "") list.Add(new AcoustMatch(score, rec.Str("id"), title, recArtist, recLen, "", "", "", "", "", 0, 0, 0, 0));
                    continue;
                }
                foreach (var rel in releases)
                {
                    var relArtist = Artists(rel.Arr("artists"));
                    var date = rel.Obj("date");
                    var year = date.Int("year") is > 0 and var y ? y.ToString() : "";
                    var mediums = rel.Arr("mediums").Items().ToList();
                    foreach (var m in mediums)
                        foreach (var t in m.Arr("tracks").Items())
                        {
                            var tArtist = Artists(t.Arr("artists"));
                            list.Add(new AcoustMatch(score, rec.Str("id"), t.Str("title") is { Length: > 0 } tt ? tt : title,
                                tArtist != "" ? tArtist : recArtist, recLen, rel.Str("id"), rel.Str("title"),
                                relArtist != "" ? relArtist : recArtist, year, rel.Str("country"),
                                Math.Max(1, m.Int("position")), Math.Max(1, rel.Int("medium_count")), t.Int("position"), m.Int("track_count")));
                        }
                    if (mediums.Count == 0)
                        list.Add(new AcoustMatch(score, rec.Str("id"), title, recArtist, recLen, rel.Str("id"), rel.Str("title"),
                            relArtist != "" ? relArtist : recArtist, year, rel.Str("country"), 1, Math.Max(1, rel.Int("medium_count")), 0, rel.Int("track_count")));
                }
            }
        }
        return list.OrderByDescending(m => m.Score).ToList();
    }

    private static string Artists(JsonElement arr)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var a in arr.Items())
        {
            sb.Append(a.Str("name"));
            sb.Append(a.Str("joinphrase"));
        }
        var s = sb.ToString().Trim();
        // joinphrase が無い複数アーティストは「; 」でつなぐ
        if (s == "" ) return "";
        var names = arr.Items().Select(a => a.Str("name")).Where(n => n != "").ToList();
        return arr.Items().Any(a => a.Str("joinphrase") != "") || names.Count <= 1 ? s : string.Join("; ", names);
    }
}
