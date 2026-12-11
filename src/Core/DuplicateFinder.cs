using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TuneShelf.Core;

/// <summary>重複を探す 1 曲ぶんの情報。</summary>
public sealed record DupSong(string Path, string Title, string Artist, string Album, TimeSpan Duration, int Bitrate, string Format, bool Lossless, int TagCount);

/// <summary>重複のグループの 1 曲。</summary>
public sealed class DupMember
{
    /// <summary>入力の並びの番号。</summary>
    public required int Index { get; init; }
    /// <summary>残すおすすめ (グループに 1 曲)。</summary>
    public bool Keep { get; set; }
    /// <summary>残す曲と音声データまで完全に同じ (タグだけ違う / まったく同じファイルのコピー)。</summary>
    public bool SameAudio { get; set; }
    /// <summary>移す・消すおすすめ (同じアルバム・同じフォルダの重複や「(2)」付きのコピー)。別のアルバム (ベスト盤など) の同じ曲は含めない。</summary>
    public bool Suggest { get; set; }
    /// <summary>判定の説明。</summary>
    public string Reason { get; set; } = "";
}

public sealed class DupGroup
{
    public required List<DupMember> Members { get; init; }
    /// <summary>すべて同じ音声データ。</summary>
    public bool AllSameAudio { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
}

public sealed class DupOptions
{
    /// <summary>音声データが同じファイルを調べる (同じ長さのファイルだけ中身を読む)。</summary>
    public bool CompareAudio { get; set; } = true;
    /// <summary>曲名・アーティスト・長さが同じ曲を探す (別の形式・音質のファイルも見つかる)。</summary>
    public bool CompareTags { get; set; } = true;
    /// <summary>別のアルバムの同じ曲 (ベスト盤・コンピレーションなど) も重複として探す。</summary>
    public bool AcrossAlbums { get; set; } = true;
    /// <summary>同じ曲とみなす長さの差 (秒)。</summary>
    public double ToleranceSeconds { get; set; } = 2;
}

/// <summary>
/// ライブラリの重複を探す。
///   1) 音声データが完全に同じファイル (タグだけ違うコピー、「曲名 (2).mp3」など)。長さが同じファイルだけ中身を比べるので速い
///   2) 曲名・アーティスト・長さ (±2 秒) が同じ曲 (MP3 と FLAC の両方がある、同じ曲を 2 回取り込んだ など)
/// ライブ・リミックス・インストなどは曲名が違うので別の曲として扱う。リマスター表記 (「- 2011 Remaster」など) は無視する。
/// </summary>
public static class DuplicateFinder
{
    public static List<DupGroup> Find(IReadOnlyList<DupSong> songs, DupOptions o, Func<string, string?>? audioHash = null,
        IProgress<(int Done, int Total, string Text)>? progress = null, CancellationToken ct = default)
    {
        audioHash ??= TagRecovery.SampledAudioHash;
        var n = songs.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        void Union(int a, int b) { a = Root(a); b = Root(b); if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b); }
        // すでに「_未整理\重複」へ移したものは対象外
        var active = Enumerable.Range(0, n).Where(i => !TagRecovery.IsInDuplicateFolder(songs[i].Path)).ToList();

        // 1) 音声データ: 同じ形式・同じ長さ (ミリ秒) のファイルだけ中身を比べる
        var hashes = new string?[n];
        if (o.CompareAudio)
        {
            var cands = active.Where(i => songs[i].Duration > TimeSpan.Zero)
                // ミリ秒未満は切り捨て (ライブラリのキャッシュに記録した長さと同じ扱いにする)
                .GroupBy(i => (Ext: Path.GetExtension(songs[i].Path).ToLowerInvariant(), Ms: (long)songs[i].Duration.TotalMilliseconds))
                .Where(g => g.Count() > 1).SelectMany(g => g).ToList();
            // ファイルを読むのは時間がかかるので 4 つ並行で
            var done = 0;
            Parallel.ForEach(cands, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, i =>
            {
                hashes[i] = audioHash(songs[i].Path);
                var d = Interlocked.Increment(ref done);
                progress?.Report((d, cands.Count, $"音声データを比べています {d} / {cands.Count}  {Path.GetFileName(songs[i].Path)}"));
            });
            foreach (var g in cands.Where(i => hashes[i] != null).GroupBy(i => hashes[i]!))
                foreach (var i in g.Skip(1)) Union(g.First(), i);
        }

        // 2) 曲名・アーティスト (・アルバム) が同じで、長さが近い
        if (o.CompareTags)
        {
            var keyed = active.Select(i => (i, Key: SongKey(songs[i], o.AcrossAlbums))).Where(x => x.Key != null);
            foreach (var g in keyed.GroupBy(x => x.Key!))
            {
                var list = g.Select(x => x.i).OrderBy(i => songs[i].Duration).ToList();
                for (var k = 1; k < list.Count; k++)
                {
                    var a = songs[list[k - 1]].Duration; var b = songs[list[k]].Duration;
                    if (a == TimeSpan.Zero || b == TimeSpan.Zero || (b - a).TotalSeconds <= o.ToleranceSeconds) Union(list[k - 1], list[k]);
                }
            }
        }

        var groups = new List<DupGroup>();
        foreach (var comp in active.GroupBy(Root).Where(g => g.Count() > 1))
        {
            var idx = comp.ToList();
            var keep = idx.OrderBy(i => TagRecovery.IsCopyName(songs[i].Path) ? 1 : 0)
                .ThenBy(i => songs[i].Lossless ? 0 : 1)
                .ThenByDescending(i => songs[i].Bitrate)
                .ThenByDescending(i => songs[i].TagCount)
                // フォルダ名がアルバム名と合っている方 (本来の場所) を残す
                .ThenBy(i => AlbumKey(songs[i].Album) is { Length: > 0 } a && Letters(Path.GetFileName(Path.GetDirectoryName(songs[i].Path)) ?? "").Contains(a) ? 0 : 1)
                .ThenBy(i => songs[i].Path.Length).ThenBy(i => songs[i].Path, StringComparer.OrdinalIgnoreCase).First();
            var k = songs[keep];
            var members = new List<DupMember>();
            foreach (var i in idx.OrderBy(i => i == keep ? 0 : 1).ThenBy(i => songs[i].Path, StringComparer.OrdinalIgnoreCase))
            {
                var s = songs[i];
                var m = new DupMember { Index = i, Keep = i == keep };
                m.SameAudio = i != keep && hashes[i] != null && hashes[i] == hashes[keep];
                var sameFolder = string.Equals(Path.GetDirectoryName(s.Path), Path.GetDirectoryName(k.Path), StringComparison.OrdinalIgnoreCase);
                var sameAlbum = AlbumKey(s.Album) == AlbumKey(k.Album);
                var copy = TagRecovery.IsCopyName(s.Path);
                if (m.Keep) m.Reason = "残す" + (idx.Any(j => j != keep && (songs[j].Bitrate < k.Bitrate || songs[j].Lossless != k.Lossless)) ? $" (いちばん音質が良い: {Quality(k)})" : "");
                else
                {
                    var parts = new List<string> { m.SameAudio ? "音声データが完全に同じ" : $"同じ曲 ({Quality(s)})" };
                    if (copy) parts.Add("「(2)」などの付いたコピー");
                    if (!sameAlbum && !sameFolder) parts.Add("別のアルバム (ベスト盤など) — 残してもよい");
                    if (!m.SameAudio && s.Duration > TimeSpan.Zero && k.Duration > TimeSpan.Zero && Math.Abs((s.Duration - k.Duration).TotalSeconds) >= 1)
                        parts.Add($"長さが {Math.Abs((s.Duration - k.Duration).TotalSeconds):0} 秒違う");
                    m.Reason = string.Join("・", parts);
                    m.Suggest = sameFolder || sameAlbum || copy;
                }
                members.Add(m);
            }
            groups.Add(new DupGroup
            {
                Members = members, AllSameAudio = members.All(m => m.Keep || m.SameAudio),
                Title = k.Title != "" ? k.Title : Path.GetFileNameWithoutExtension(k.Path), Artist = k.Artist,
            });
        }
        return groups.OrderBy(g => g.Artist, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string Quality(DupSong s) =>
        (s.Format != "" ? s.Format : Path.GetExtension(s.Path).TrimStart('.').ToUpperInvariant()) + (s.Lossless ? " ロスレス" : s.Bitrate > 0 ? $" {s.Bitrate} kbps" : "");

    // ---------- 比べるためのキー ----------

    /// <summary>リマスター・バージョン違いの表記 (同じ曲として扱う)。ライブ・リミックス・インストなどは含めない。</summary>
    private static readonly Regex VersionNote = new(
        @"\s*[\(\[（【]([^\)\]）】]*\b(remaster(ed)?|album version|single version|lp version|original version|bonus track|explicit|clean|mono|stereo)\b[^\)\]）】]*)[\)\]）】]" +
        @"|\s+-\s+(\d{4}\s+)?(digital(ly)?\s+)?remaster(ed)?(\s+\d{4})?(\s+version)?\s*$" +
        @"|\s+-\s+(album|single|lp)\s+version\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string NormalizeTitle(string title)
    {
        var t = TextUtil.ToHalfWidthAscii(title);
        for (var k = 0; k < 3; k++) t = VersionNote.Replace(t, "");
        return Letters(t);
    }

    private static string Letters(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in TextUtil.ToHalfWidthAscii(s).ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    private static string AlbumKey(string album) => Letters(Regex.Replace(album ?? "", @"\s*[\(\[]?(disc|cd)\s*\d+[\)\]]?\s*$", "", RegexOptions.IgnoreCase));

    private static string? SongKey(DupSong s, bool acrossAlbums)
    {
        var title = NormalizeTitle(s.Title);
        if (title == "") return null;
        var artist = Letters(TagTools.MainArtist(s.Artist));
        if (artist == "") return null; // アーティストの無い曲は「Intro」などが別の曲と重なるので、音声データでだけ比べる
        return artist + "\u0001" + title + (acrossAlbums ? "" : "\u0001" + AlbumKey(s.Album));
    }
}
