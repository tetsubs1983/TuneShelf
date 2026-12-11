using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>左側のナビゲーション (ジャンル / アーティスト / アルバム / フォルダ)。</summary>
public sealed class LibNode : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public required string Name { get; init; }
    public string Glyph { get; init; } = "";
    public int Count { get; init; }
    public string? Warning { get; init; }
    public required Func<TrackRow, bool> Filter { get; init; }
    public ObservableCollection<LibNode> Children { get; } = [];
    public string Key { get; init; } = "";

    private bool _expanded;
    public bool IsExpanded { get => _expanded; set { _expanded = value; PropertyChanged?.Invoke(this, new(nameof(IsExpanded))); } }
    private bool _selected;
    public bool IsSelected { get => _selected; set { _selected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    /// <summary>Ctrl / Shift + クリックで複数選択している項目。</summary>
    private bool _multi;
    public bool IsMultiSelected { get => _multi; set { if (_multi == value) return; _multi = value; PropertyChanged?.Invoke(this, new(nameof(IsMultiSelected))); } }

    /// <summary>この項目が表すタグの項目 (ジャンル・アーティスト・アルバム。フォルダなどは null)。</summary>
    public TagField? Field
    {
        get
        {
            var m = System.Text.RegularExpressions.Regex.Matches(Key, @"(?:^|/)(pg|g|a|al|f|i):");
            return m.Count == 0 ? null : m[^1].Groups[1].Value switch
            {
                "pg" or "g" => TagField.Genre,
                "a" => TagField.Artist,
                "al" => TagField.Album,
                _ => null,
            };
        }
    }

    /// <summary>ジャンル・アーティスト・アルバムが無い曲をまとめた項目 (「(ジャンルなし)」など)。</summary>
    public bool IsPlaceholder => Name.StartsWith('(') && Name.EndsWith("なし)");
}

public static class LibraryTree
{
    public static readonly (string Key, string Label)[] Modes =
    [
        ("Genre", "ジャンル (親 › サブ) › アーティスト"),
        ("Artist", "アーティスト → アルバム"),
        ("Album", "アルバム"),
        ("Folder", "フォルダ"),
        ("Issues", "要確認の項目"),
    ];

    private const string NoGenre = "(ジャンルなし)", NoArtist = "(アーティストなし)", NoAlbum = "(アルバムなし)";

    public static string ArtistOf(TrackRow r) => r.AlbumArtist != "" ? r.AlbumArtist : r.Compilation ? "Various Artists" : r.Artist != "" ? r.Artist : NoArtist;
    /// <summary>ツリーのアーティストはフォルダと同じく「ft. 〇〇」以降を除いたメインのアーティストでまとめる。</summary>
    private static string ArtistNodeOf(TrackRow r) => TagTools.MainArtist(ArtistOf(r)) is { Length: > 0 } a ? a : NoArtist;
    private static string ParentOf(TrackRow r) => GenreTaxonomy.ParentOf(r.Genre);
    private static string SubOf(TrackRow r) => r.Genre != "" ? GenreTaxonomy.SubOf(r.Genre, _spellings) : NoGenre;
    /// <summary>ライブラリ内のジャンルの表記ゆれ (Hip Hop / Hip-Hop) をまとめる対応。ツリーを作るたびに更新。</summary>
    private static IReadOnlyDictionary<string, string>? _spellings;
    private static string AlbumOf(TrackRow r) => r.Album != "" ? r.Album : NoAlbum;

    public static List<LibNode> Build(IReadOnlyCollection<TrackRow> rows, string mode)
    {
        _spellings = GenreTaxonomy.BuildSpellings(rows.Select(r => r.Genre));
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        var root = new LibNode { Name = "すべての曲", Glyph = "", Count = rows.Count, Filter = _ => true, Key = "*" };
        var result = new List<LibNode> { root };

        IEnumerable<LibNode> Albums(IEnumerable<TrackRow> rs, string parentKey) =>
            rs.GroupBy(AlbumOf, cmp).OrderBy(g => g.Key == NoAlbum).ThenBy(g => g.Key, cmp).Select(g =>
            {
                var name = g.Key; var list = g.ToList(); var set = list.ToHashSet();
                var years = list.Select(r => r.Year).Where(y => y != "").Distinct().ToList();
                var arts = list.Select(r => r.CurrentArtwork?.Hash ?? "").Distinct().Count();
                string? warn = arts > 1 ? "アートワークが曲によって異なります" : list.Any(r => r.CurrentArtwork == null) ? "アートワークのない曲があります" : null;
                return new LibNode
                {
                    Name = years.Count == 1 ? $"{name} ({years[0]})" : name, Glyph = "", Count = list.Count, Warning = warn,
                    Key = parentKey + "/al:" + name,
                    Filter = set.Contains,
                };
            });

        switch (mode)
        {
            case "Genre":
                // 親ジャンル → サブジャンル → アーティスト → アルバム (フォルダの仕訳と同じ形)
                foreach (var pg in rows.GroupBy(ParentOf, cmp).OrderBy(g => g.Key == GenreTaxonomy.Other).ThenBy(g => g.Key, cmp))
                {
                    var parent = pg.Key;
                    var pn = new LibNode { Name = parent, Glyph = "\uE8D6", Count = pg.Count(), Key = "pg:" + parent, Filter = r => cmp.Equals(ParentOf(r), parent) };
                    foreach (var g in pg.GroupBy(SubOf, cmp).OrderBy(g => g.Key == NoGenre).ThenBy(g => g.Key, cmp))
                    {
                        var genre = g.Key;
                        var gn = new LibNode { Name = genre, Glyph = "\uE8EC", Count = g.Count(), Key = pn.Key + "/g:" + genre, Filter = r => cmp.Equals(ParentOf(r), parent) && cmp.Equals(SubOf(r), genre) };
                        foreach (var a in g.GroupBy(ArtistNodeOf, cmp).OrderBy(a => a.Key, cmp))
                        {
                            var artist = a.Key;
                            var an = new LibNode { Name = artist, Glyph = "\uE77B", Count = a.Count(), Key = gn.Key + "/a:" + artist, Filter = r => cmp.Equals(ParentOf(r), parent) && cmp.Equals(SubOf(r), genre) && cmp.Equals(ArtistNodeOf(r), artist) };
                            foreach (var al in Albums(a, an.Key)) an.Children.Add(al);
                            gn.Children.Add(an);
                        }
                        pn.Children.Add(gn);
                    }
                    result.Add(pn);
                }
                break;
            case "Artist":
                foreach (var a in rows.GroupBy(ArtistNodeOf, cmp).OrderBy(a => a.Key, cmp))
                {
                    var artist = a.Key;
                    var an = new LibNode { Name = artist, Glyph = "", Count = a.Count(), Key = "a:" + artist, Filter = r => cmp.Equals(ArtistNodeOf(r), artist) };
                    foreach (var al in Albums(a, an.Key)) an.Children.Add(al);
                    result.Add(an);
                }
                break;
            case "Album":
                foreach (var g in rows.GroupBy(r => (AlbumOf(r), ArtistNodeOf(r))).OrderBy(g => g.Key.Item1, cmp))
                {
                    var (album, artist) = g.Key; var list = g.ToList();
                    result.Add(new LibNode
                    {
                        Name = $"{album} — {artist}", Glyph = "", Count = list.Count, Key = "al:" + album + "|" + artist,
                        Filter = r => cmp.Equals(AlbumOf(r), album) && cmp.Equals(ArtistNodeOf(r), artist),
                    });
                }
                break;
            case "Folder":
                foreach (var g in rows.GroupBy(r => r.Folder, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, cmp))
                {
                    var folder = g.Key;
                    result.Add(new LibNode
                    {
                        Name = Path.GetFileName(folder) is { Length: > 0 } n ? n : folder, Glyph = "", Count = g.Count(), Key = "f:" + folder,
                        Warning = folder, Filter = r => string.Equals(r.Folder, folder, StringComparison.OrdinalIgnoreCase),
                    });
                }
                break;
            case "Issues":
                (string Name, Func<TrackRow, bool> F)[] checks =
                [
                    ("未保存の変更", r => r.IsDirty),
                    ("読み込みエラー", r => r.ReadError != null),
                    ("アートワークなし", r => r.CurrentArtwork == null),
                    ("アートワークが iPhone 非推奨", r => r.CurrentArtwork != null && Artwork.IPhoneIssues(r.CurrentArtwork, r.CurrentPictureCount, TrackRow.Policy).Count > 0),
                    ("アルバムアーティストなし", r => r.AlbumArtist == ""),
                    ("トラック番号なし", r => r.Track == ""),
                    ("ジャンルなし", r => r.Genre == ""),
                    ("アルバムなし", r => r.Album == ""),
                    ("曲名なし", r => r.Title == ""),
                ];
                foreach (var (name, f) in checks)
                {
                    var n = rows.Count(f);
                    result.Add(new LibNode { Name = name, Glyph = n == 0 ? "" : "", Count = n, Key = "i:" + name, Filter = f });
                }
                break;
        }
        return result;
    }

    public static LibNode? Find(IEnumerable<LibNode> nodes, string key)
    {
        foreach (var n in nodes)
        {
            if (n.Key == key) return n;
            if (Find(n.Children, key) is { } c) { n.IsExpanded = true; return c; }
        }
        return null;
    }
}
