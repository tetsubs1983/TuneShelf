using System.IO;
using System.Text;
using System.Text.Json;

namespace TuneShelf.Core.Online;

/// <summary>
/// 日本のストアで取得した海外アーティストのアルバムを、本国の表記 (アーティスト名・アルバム名・曲名) に直す。
/// 日本のストアは海外のアーティスト名をカタカナで返す (テイラー・スウィフト、ダフト・パンク など) ため、
/// MusicBrainz でアーティストの国を確かめ、本国のストアにある同じアルバムから表記を取り直す。
/// </summary>
public static partial class ITunes
{
    /// <summary>海外のアーティストは本国の表記にする (設定で切り替え)。</summary>
    public static bool PreferOriginalNames { get; set; } = true;

    /// <summary>調べたアーティストの記録 (カタカナ名 → 本来の名前と国) の保存先。null なら記録しない。</summary>
    public static string? OriginalNamesCachePath { get; set; }

    /// <summary>検証用: 表記を直した経過。</summary>
    public static Action<string>? OriginalNamesTrace { get; set; }

    /// <summary>カタカナで書かれた名前か (ひらがな・漢字を含むものは日本語の名前とみなす)。</summary>
    public static bool LooksTransliterated(string s)
    {
        bool kana = false;
        foreach (var ch in s)
        {
            if (ch is >= 'ァ' and <= 'ヺ' || ch is >= 'ｦ' and <= 'ﾝ') kana = true;           // カタカナ (全角・半角)
            else if (ch is >= 'ぁ' and <= 'ゟ' || ch is >= '一' and <= '鿿' || ch is >= '㐀' and <= '䶿' || ch == '々') return false;   // ひらがな・漢字
        }
        return kana;
    }

    private sealed record StoreAlbum(string Title, string Artist, List<ReleaseTrack> Tracks);

    private static async Task ApplyOriginalNamesAsync(ReleaseCandidate c, string country, string? queryArtist, CancellationToken ct)
    {
        if (!PreferOriginalNames || !country.Equals("JP", StringComparison.OrdinalIgnoreCase)) return;
        if (c.IsCompilation || !LooksTransliterated(c.Artist)) return;
        var kana = c.Artist;

        StoreAlbum? us = null; bool usTried = false;
        async Task<StoreAlbum?> Us() { if (!usTried) { usTried = true; us = await LookupStoreAsync(c.Id, "US", ct); } return us; }

        // 1) アーティストを特定 (カタカナの別名 → 手元のタグの名前 → 米国のストアの名前 の順に MusicBrainz で調べる)
        // (手元のタグの名前は別のアーティストのこともあるので、それだけで分かったときは記録せず、アーティスト名だけの置き換えもしない)
        var fromTag = false;
        var who = await IdentifyAsync(kana, async () =>
        {
            var names = new List<(string, bool)>();
            if (await Us() is { } u && !HasJapanese(u.Artist)) names.Add((u.Artist, true));
            if (!string.IsNullOrWhiteSpace(queryArtist) && !HasJapanese(queryArtist)) names.Add((queryArtist.Trim(), false));
            return names;
        }, trusted => fromTag = !trusted, ct);
        OriginalNamesTrace?.Invoke($"{kana}: {(who == null ? "不明" : $"{who.Value.Name} [{who.Value.Country}]")}{(fromTag ? " (タグから)" : "")}");
        if (who is not { } w || w.Country is "" or "JP") return;

        // 2) 本国のストアの同じアルバム (無ければ米国・英国のストア、それも無ければ本国のストアで検索)
        StoreAlbum? home = w.Country == "US" ? await Us() : await LookupStoreAsync(c.Id, w.Country, ct);
        home ??= await Us();
        if (home == null && w.Country != "GB") home = await LookupStoreAsync(c.Id, "GB", ct);
        home ??= await SearchStoreAsync(w.Name, c, w.Country, ct);
        if (home == null && w.Country != "US") home = await SearchStoreAsync(w.Name, c, "US", ct);

        if (home != null && !LooksTransliterated(home.Artist))
        {
            OriginalNamesTrace?.Invoke($"  → {home.Artist} / {home.Title} ({home.Tracks.Count} 曲)");
            CopyNames(c, home, kana, w.Name);
        }
        else if (!fromTag)
        {
            // アルバムが見つからなければ、アーティスト名だけ直す
            OriginalNamesTrace?.Invoke($"  → アーティスト名だけ {w.Name}");
            c.Artist = c.Artist.Replace(kana, w.Name);
            foreach (var t in c.Tracks) t.Artist = t.Artist.Replace(kana, w.Name);
        }
    }

    private static bool HasJapanese(string s) => s.Any(ch => ch is >= 'ぁ' and <= 'ヿ' || ch is >= '一' and <= '鿿');

    private static void CopyNames(ReleaseCandidate c, StoreAlbum home, string kana, string name)
    {
        c.Title = home.Title;
        c.Artist = home.Artist;
        var byPos = home.Tracks.GroupBy(t => (t.Disc, t.Number)).ToDictionary(g => g.Key, g => g.First());
        foreach (var t in c.Tracks)
        {
            // 同じ位置で長さもほぼ同じ曲だけ取り直す (日本盤のボーナストラックなどは名前の置き換えだけ)
            if (byPos.TryGetValue((t.Disc, t.Number), out var h) &&
                (t.Length == TimeSpan.Zero || h.Length == TimeSpan.Zero || Math.Abs((t.Length - h.Length).TotalSeconds) <= 5))
            {
                t.Title = h.Title;
                t.Artist = h.Artist;
            }
            else t.Artist = t.Artist.Replace(kana, name);
        }
    }

    private static async Task<StoreAlbum?> LookupStoreAsync(string id, string store, CancellationToken ct)
    {
        try
        {
            var results = await LookupAsync(id, store, "en_us", songs: true, ct);
            var coll = results.FirstOrDefault(r => r.Str("wrapperType") == "collection");
            if (coll.ValueKind != JsonValueKind.Object) return null;
            var tracks = results.Where(r => r.Str("wrapperType") == "track" && r.Str("kind") is "song" or "music-video" or "")
                .Select(r => new ReleaseTrack
                {
                    Disc = Math.Max(1, r.Int("discNumber")), Number = r.Int("trackNumber"),
                    Title = r.Str("trackName"), Artist = r.Str("artistName"), Length = TimeSpan.FromMilliseconds(r.Int("trackTimeMillis")),
                }).ToList();
            return new StoreAlbum(coll.Str("collectionName"), coll.Str("artistName"), tracks);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }   // そのストアが無い・アルバムが無い
    }

    /// <summary>本国のストアで同じアルバムを探す (日本盤だけの ID で見つからなかったとき)。曲数と題名が合うものだけ。</summary>
    private static async Task<StoreAlbum?> SearchStoreAsync(string artist, ReleaseCandidate c, string store, CancellationToken ct)
    {
        try
        {
            var title = TitleKey(c.Title);
            if (title == "") return null;
            var list = await SearchAsync(artist, BaseTitle(c.Title), store, ct);
            var hit = list.Where(x => TitleKey(x.Title) == title && !LooksTransliterated(x.Artist))
                .OrderBy(x => Math.Abs(x.TrackCount - c.TrackCount)).FirstOrDefault();
            if (hit == null || Math.Abs(hit.TrackCount - c.TrackCount) > 3) return null;
            return await LookupStoreAsync(hit.Id, store, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>"1989 (Deluxe) - EP" → "1989"。</summary>
    private static string BaseTitle(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+-\s+(Single|EP)$", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*[\(\[][^\)\]]*[\)\]]", "");
        return s.Trim();
    }

    private static string TitleKey(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in TextUtil.ToHalfWidthAscii(BaseTitle(s)).ToLowerInvariant()) if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    // ---------- アーティストの記録 ----------

    private sealed record Identity(string N, string C, DateTime T);
    private static readonly object _idLock = new();
    private static Dictionary<string, Identity>? _ids;

    private static Dictionary<string, Identity> Ids()
    {
        lock (_idLock)
        {
            if (_ids != null) return _ids;
            _ids = new(StringComparer.Ordinal);
            try
            {
                if (OriginalNamesCachePath != null && File.Exists(OriginalNamesCachePath) &&
                    JsonSerializer.Deserialize<Dictionary<string, Identity>>(File.ReadAllText(OriginalNamesCachePath)) is { } d)
                    foreach (var (k, v) in d) _ids[k] = v;
            }
            catch { }
            return _ids;
        }
    }

    private static void Remember(string kana, string name, string country)
    {
        lock (_idLock)
        {
            Ids()[kana] = new Identity(name, country, DateTime.UtcNow);
            if (OriginalNamesCachePath == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(OriginalNamesCachePath)!);
                var tmp = OriginalNamesCachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_ids));
                File.Move(tmp, OriginalNamesCachePath, overwrite: true);
            }
            catch { }
        }
    }

    /// <param name="otherNames">カタカナ名で分からなかったときに調べる名前と、それが確かな名前 (記録してよい) か。</param>
    /// <param name="foundBy">分かった名前が確かなものだったか (カタカナ名・記録から分かったときも true)。</param>
    private static async Task<(string Name, string Country)?> IdentifyAsync(string kana, Func<Task<List<(string Name, bool Trusted)>>> otherNames,
        Action<bool> foundBy, CancellationToken ct)
    {
        Identity? known;
        lock (_idLock) Ids().TryGetValue(kana, out known);
        if (known != null && (known.C != "" || DateTime.UtcNow - known.T < TimeSpan.FromDays(30)))
            return known.C == "" ? null : (known.N, known.C);

        bool answered = false;
        async Task<(string Name, string Country)?> Ask(string name)
        {
            try { var r = await MusicBrainz.ArtistIdentityAsync(name, ct); answered = true; return r; }
            catch (OperationCanceledException) { throw; }
            catch { return null; }   // MusicBrainz が混んでいる: 記録しないで次の機会に調べ直す
        }

        var who = await Ask(kana);
        var trusted = true;
        if (who == null)
            foreach (var (n, t) in await otherNames())
                if ((who = await Ask(n)) != null) { trusted = t; break; }
        foundBy(trusted);
        if (who is { } w) { if (trusted) Remember(kana, w.Name, w.Country); }
        else if (answered) Remember(kana, "", "");
        return who;
    }
}
