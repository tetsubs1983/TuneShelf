using System.Net.Http;
using System.Text;

namespace TuneShelf.Core.Online;

/// <summary>
/// gnudb.org (旧 freedb 互換の CDDB サーバー)。CD の TOC で検索する方式で、文字列検索はできない。
/// </summary>
public static class Gnudb
{
    public static string Server { get; set; } = "https://gnudb.gnudb.org/~cddb/cddb.cgi";
    /// <summary>CDDB の hello パラメータのユーザー名。gnudb の規約で登録メールアドレスが必要な場合は設定画面で変更する。</summary>
    public static string HelloUser { get; set; } = "user";

    private static string Hello => $"{Uri.EscapeDataString(HelloUser)}+localhost+TuneShelf+{Http.AppVersion}";

    private static async Task<string[]> CmdAsync(string cmd, CancellationToken ct)
    {
        await Http.ThrottleAsync("gnudb", TimeSpan.FromSeconds(1), ct);
        var url = $"{Server}?cmd={cmd}&hello={Hello}&proto=6";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.Clear();
        using var res = await Http.Client.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        var bytes = await res.Content.ReadAsByteArrayAsync(ct);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch { text = Encoding.Latin1.GetString(bytes); } // proto 5 以前の登録データ
        return text.Replace("\r", "").Split('\n');
    }

    public static async Task<List<ReleaseCandidate>> QueryAsync(DiscToc toc, CancellationToken ct)
    {
        var cmd = $"cddb+query+{toc.CddbId}+{toc.Count}+{string.Join("+", toc.Offsets)}+{toc.LeadOut / 75}";
        var lines = await CmdAsync(cmd, ct);
        if (lines.Length == 0) return [];
        var code = lines[0].Length >= 3 ? lines[0][..3] : "";
        var hits = new List<(string Cat, string Id, string Title)>();
        if (code == "200")
        {
            var p = lines[0][4..].Split(' ', 3);
            if (p.Length == 3 && IsDiscId(p[1])) hits.Add((p[0], p[1], p[2]));
            else throw new InvalidOperationException("gnudb: " + lines[0][4..]); // 「アプリの登録が必要」などの案内
        }
        else if (code is "210" or "211")
        {
            foreach (var l in lines.Skip(1))
            {
                if (l == "." || l == "") break;
                var p = l.Split(' ', 3);
                if (p.Length == 3 && IsDiscId(p[1])) hits.Add((p[0], p[1], p[2]));
            }
        }
        else if (code == "202") return [];
        else throw new InvalidOperationException("gnudb: " + lines[0]);

        var result = new List<ReleaseCandidate>();
        foreach (var (cat, id, title) in hits.Take(10))
        {
            var split = SplitDTitle(title);
            result.Add(new ReleaseCandidate
            {
                Source = "gnudb", Id = $"{cat}/{id}", Artist = split.Artist, Title = split.Album,
                FormatInfo = cat, TrackCount = toc.Count,
            });
        }
        return result;
    }

    private static bool IsDiscId(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, "^[0-9a-fA-F]{8}$");

    public static async Task FillDetailsAsync(ReleaseCandidate c, CancellationToken ct)
    {
        var parts = c.Id.Split('/');
        var lines = await CmdAsync($"cddb+read+{parts[0]}+{parts[1]}", ct);
        if (lines.Length == 0 || !lines[0].StartsWith("210")) throw new InvalidOperationException("gnudb: " + (lines.FirstOrDefault() ?? "応答なし"));
        var fields = new Dictionary<string, StringBuilder>();
        foreach (var l in lines.Skip(1))
        {
            if (l == ".") break;
            if (l.StartsWith('#')) continue;
            var eq = l.IndexOf('=');
            if (eq <= 0) continue;
            var key = l[..eq];
            if (!fields.TryGetValue(key, out var sb)) fields[key] = sb = new StringBuilder();
            sb.Append(l[(eq + 1)..]); // 長い値は同じキーで複数行に分かれる
        }
        string F(string k) => fields.TryGetValue(k, out var v) ? Unescape(v.ToString()) : "";
        var dt = SplitDTitle(F("DTITLE"));
        c.Artist = dt.Artist; c.Title = dt.Album;
        c.Year = F("DYEAR");
        c.Genre = F("DGENRE");
        var tracks = new List<ReleaseTrack>();
        for (var i = 0; fields.ContainsKey($"TTITLE{i}"); i++)
        {
            var t = F($"TTITLE{i}");
            var artist = "";
            // コンピレーションは "アーティスト / 曲名" 形式
            var sep = t.IndexOf(" / ", StringComparison.Ordinal);
            if (sep > 0 && dt.Artist.StartsWith("Various", StringComparison.OrdinalIgnoreCase))
            {
                artist = t[..sep]; t = t[(sep + 3)..];
            }
            tracks.Add(new ReleaseTrack { Disc = 1, Number = i + 1, Title = t, Artist = artist });
        }
        c.Tracks = tracks;
        c.TrackCount = tracks.Count;
        c.IsCompilation = dt.Artist.StartsWith("Various", StringComparison.OrdinalIgnoreCase);
        if (c.IsCompilation) c.Artist = "Various Artists";
        c.Detailed = true;
    }

    private static (string Artist, string Album) SplitDTitle(string s)
    {
        var i = s.IndexOf(" / ", StringComparison.Ordinal);
        return i < 0 ? (s.Trim(), s.Trim()) : (s[..i].Trim(), s[(i + 3)..].Trim());
    }

    private static string Unescape(string s) => s.Replace("\\n", " ").Replace("\\t", " ").Replace("\\\\", "\\").Trim();
}
