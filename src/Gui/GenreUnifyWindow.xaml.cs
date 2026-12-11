using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

/// <summary>
/// アーティストごとにジャンルをそろえる: 同じアーティストなのに DB の登録内容の違いでアルバムごとにジャンルが分かれている
/// (= 仕訳でいくつものジャンルフォルダに散らばる) ものを一覧にし、選んだアーティストの曲を 1 つのジャンルにそろえる。
/// 「国・地域のジャンルも付ける」では MusicBrainz でアーティストの国を調べ、Pop → J-Pop / K-Pop / C-Pop のように付け替える。
/// </summary>
public partial class GenreUnifyWindow : ToolWindow
{
    public sealed class Item : INotifyPropertyChanged
    {
        private bool _include;
        private string _target = "";
        private readonly IReadOnlyList<ArtistGenreSong> _songs;

        public required ArtistGenreGroup Group { get; init; }
        public string Artist => Group.Artist;
        public string CountryName => RegionalGenre.CountryName(Group.Country);
        public required string Current { get; init; }
        public required string Detail { get; init; }
        public required List<string> Choices { get; init; }
        public required string Note { get; init; }
        /// <summary>おすすめのまま選んでよいもの (いちばん多いジャンルがはっきりしている / 空を埋めるだけ / 国による付け替えだけ)。</summary>
        public required bool Clear { get; init; }

        public Item(IReadOnlyList<ArtistGenreSong> songs) => _songs = songs;

        public bool Include { get => _include; set { if (_include != value) { _include = value; On(); } } }
        public string Target
        {
            get => _target;
            set { value ??= ""; if (_target != value) { _target = value; On(); On(nameof(ChangeCount)); } }
        }
        /// <summary>そろえると変わる曲の数 (表記ゆれの統一も含む)。</summary>
        public int ChangeCount => Target.Trim() == "" ? 0 : Group.Songs.Count(i => _songs[i].Genre != Target.Trim());

        public event PropertyChangedEventHandler? PropertyChanged;
        private void On([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private readonly IReadOnlyList<ArtistGenreSong> _songs;
    private readonly IReadOnlyDictionary<string, string> _spellings;
    private readonly AppSettings _settings;
    private readonly ArtistCountries _countries;
    private readonly string _what;
    private List<Item> _items = [];
    private ICollectionView? _view;
    private CancellationTokenSource? _lookupCts;
    private string _lookupText = "";
    private bool _loading = true;

    /// <summary>そろえる曲 (入力の並びの番号) と新しいジャンル。</summary>
    public List<(int Song, string Genre)> Changes { get; } = [];
    public bool Accepted { get; private set; }
    public BulkEditWindow.AfterAction After => (BulkEditWindow.AfterAction)Math.Max(0, AfterBox.SelectedIndex);
    internal IReadOnlyList<Item> Items => _items;
    /// <summary>国を調べ終わった (検証用)。</summary>
    internal Task LookupDone { get; private set; } = Task.CompletedTask;

    /// <param name="songs">対象の曲 (アーティスト・アルバム・今のジャンル)。</param>
    /// <param name="what">対象の説明 (「ライブラリ全体」「選んだ項目」など)。</param>
    public GenreUnifyWindow(IReadOnlyList<ArtistGenreSong> songs, IReadOnlyDictionary<string, string> spellings, AppSettings settings, ArtistCountries countries, string what)
    {
        InitializeComponent();
        _songs = songs;
        _spellings = spellings;
        _settings = settings;
        _countries = countries;
        _what = what;
        AfterBox.SelectedIndex = Math.Clamp(settings.GenreUnifyAfter, 0, 2);
        RegionBox.IsChecked = settings.GenreRegional;
        Rebuild();
        _loading = false;
        Loaded += (_, _) => { if (RegionBox.IsChecked == true) StartLookup(); };
        Closed += (_, _) => _lookupCts?.Cancel();
    }

    private bool Regional => RegionBox.IsChecked == true;

    /// <summary>今わかっている国で一覧を作り直す (チェックとそろえる先は、おすすめが変わらなければ引き継ぐ)。</summary>
    private void Rebuild()
    {
        var old = _items.ToDictionary(i => i.Artist, StringComparer.CurrentCultureIgnoreCase);
        Func<string, string?>? countryOf = Regional ? a => RegionalGenre.CountryFor(a, _countries.Get(a)) : null;
        var groups = ArtistGenres.Find(_songs, _spellings, _settings.VariousArtistsName, countryOf);
        _items = groups.Select(g =>
        {
            string Was(string genre) => g.Merged.TryGetValue(genre, out var m) && m.Count > 0 ? $" (今は {string.Join("・", m)} を含む)" : "";
            var parts = g.Genres.Select(x => $"{x.Genre} {x.Albums}枚" + (g.Merged.TryGetValue(x.Genre, out var m) && m.Count > 0 ? $" ←{string.Join("・", m)}" : "")).ToList();
            if (g.EmptySongs > 0) parts.Add($"(空) {g.EmptySongs}曲");
            var detail = string.Join("\n", g.Genres.Select(x => $"{x.Genre}: アルバム {x.Albums} 枚 / {x.Songs} 曲{Was(x.Genre)}")) +
                         (g.EmptySongs > 0 ? $"\nジャンルなし: {g.EmptySongs} 曲" : "") +
                         (g.Regional ? $"\n{RegionalGenre.CountryName(g.Country)} のアーティストなので、Pop / Rock などを {RegionalGenre.Example(g.Country)} などとして数えています" : "");
            var choices = new List<string> { g.Suggested };
            choices.AddRange(g.Genres.Select(x => x.Genre).Where(x => !choices.Contains(x, StringComparer.CurrentCultureIgnoreCase)));
            choices.AddRange(MainWindow.GenreSuggestions.Where(s => !choices.Contains(s, StringComparer.CurrentCultureIgnoreCase))
                .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase));
            var onlyEmpty = g.Genres.Count == 1 && g.EmptySongs > 0;
            var clear = g.Genres.Count == 1 || g.Share > 0.5;
            var note = g.Genres.Count > 1 && !clear ? "要確認" : onlyEmpty ? "空を埋める" : g.Genres.Count == 1 && g.Regional ? "国で付け替え" : g.Genres.Count == 1 ? "表記をそろえる" : "";
            var item = new Item(_songs)
            {
                Group = g, Current = string.Join(" / ", parts), Detail = detail, Choices = choices, Clear = clear, Note = note,
                Target = g.Suggested, Include = clear,
            };
            if (old.TryGetValue(g.Artist, out var o) && o.Group.Suggested == g.Suggested) { item.Include = o.Include; item.Target = o.Target; }
            return item;
        }).ToList();
        foreach (var i in _items) i.PropertyChanged += (_, _) => UpdateStatus();
        _view = CollectionViewSource.GetDefaultView(_items);
        ApplyFilter();
        Grid.ItemsSource = _view;

        var split = groups.Count(g => g.Split);
        var regional = groups.Count(g => g.Regional);
        var songs = groups.Sum(g => g.Songs.Count);
        IntroText.Text = groups.Count == 0
            ? $"{_what} には、ジャンルが分かれているアーティストはありません。" + (Regional ? "" : "「国・地域のジャンルも付ける」で J-Pop / C-Pop / British Pop / French Pop などへの付け替えも探せます。")
            : $"{_what} で、" + (split > 0 ? $"ジャンルが分かれているアーティスト {split} 組" : "") + (split > 0 && regional > 0 ? "、" : "") +
              (regional > 0 ? $"国・地域のジャンルに付け替えられるアーティスト {regional} 組" : "") + $" (計 {songs} 曲) が見つかりました。" +
              "チェックしたアーティストの曲を「そろえる先」のジャンルに統一します (おすすめはアルバム数がいちばん多いジャンル。▼ や入力で変えられます)。" +
              "「要確認」はジャンルの数が拮抗しているもので、最初はチェックしていません。反映した変更は Ctrl+Z で取り消せます。";
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var sel = _items.Where(i => i.Include && i.Target.Trim() != "").ToList();
        var songs = sel.Sum(i => i.ChangeCount);
        CountText.Text = $"{_items.Count} 組中 {sel.Count} 組を選択";
        StatusText.Text = (_lookupText != "" ? _lookupText + "  " : "") +
                          (sel.Count == 0 ? "そろえるアーティストにチェックを入れてください。" : $"{sel.Count} 組 / {songs} 曲のジャンルが変わります。");
        OkButton.IsEnabled = songs > 0;
    }

    private void RegionBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.GenreRegional = Regional;
        _settings.Save();
        if (Regional) StartLookup();
        else { _lookupCts?.Cancel(); _lookupText = ""; Rebuild(); }
    }

    /// <summary>まだ記録のないアーティストの国を MusicBrainz で調べる (1 秒に 1 件)。調べながら一覧を更新する。</summary>
    private void StartLookup()
    {
        _lookupCts?.Cancel();
        var cts = _lookupCts = new CancellationTokenSource();
        var todo = ArtistGenres.NeedCountry(_songs, _settings.VariousArtistsName)
            .Where(x => _countries.Get(x.Artist) == null && RegionalGenre.GuessFromName(x.Artist) == null).ToList();
        Rebuild();
        if (todo.Count == 0) { _lookupText = ""; UpdateStatus(); return; }
        LookupDone = LookupAsync(todo, cts.Token);
    }

    private async Task LookupAsync(List<(string Artist, string Album)> todo, CancellationToken ct)
    {
        var done = 0; var errors = 0; var lastRebuild = DateTime.UtcNow;
        try
        {
            foreach (var (artist, album) in todo)
            {
                _lookupText = $"アーティストの国を調べています (MusicBrainz) … {done}/{todo.Count}  残り約 {Remaining(todo.Count - done)}";
                UpdateStatus();
                try
                {
                    var c = await MusicBrainz.ArtistCountryAsync(artist, album, ct);
                    _countries.Set(artist, c);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { errors++; if (errors >= 5 && errors > done / 2) { _lookupText = "国を調べられませんでした (ネットにつながらない・混雑など)。"; break; } }
                done++;
                if (DateTime.UtcNow - lastRebuild > TimeSpan.FromSeconds(8)) { _countries.Save(); Rebuild(); lastRebuild = DateTime.UtcNow; }
            }
            if (done == todo.Count) _lookupText = errors > 0 ? $"国を調べました ({errors} 件は失敗)。" : "";
        }
        catch (OperationCanceledException) { _lookupText = ""; }
        finally { _countries.Save(); }
        if (!ct.IsCancellationRequested && IsLoaded) Rebuild();
    }

    private static string Remaining(int n) => n < 60 ? $"{Math.Max(1, (int)(n * 1.2))} 秒" : $"{(int)Math.Ceiling(n * 1.2 / 60)} 分";

    private void ApplyFilter()
    {
        if (_view == null) return;
        var q = FilterBox.Text.Trim();
        _view.Filter = q == "" ? null : o => o is Item i &&
            (i.Artist.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Current.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
             i.CountryName.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Target.Contains(q, StringComparison.CurrentCultureIgnoreCase));
    }

    private void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();

    private IEnumerable<Item> Visible() => _view?.Cast<Item>() ?? [];
    private void SelectSuggested_Click(object sender, RoutedEventArgs e) { foreach (var i in Visible()) { i.Include = i.Clear; if (i.Clear) i.Target = i.Group.Suggested; } }
    private void SelectAll_Click(object sender, RoutedEventArgs e) { foreach (var i in Visible()) i.Include = true; }
    private void SelectNone_Click(object sender, RoutedEventArgs e) { foreach (var i in Visible()) i.Include = false; }

    // ---- 検証用 ----
    internal void Accept() => Ok_Click(this, new RoutedEventArgs());

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Grid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        Changes.Clear();
        foreach (var i in _items.Where(i => i.Include))
        {
            var t = i.Target.Trim();
            if (t == "") continue;
            foreach (var s in i.Group.Songs) if (_songs[s].Genre != t) Changes.Add((s, t));
        }
        if (Changes.Count == 0) return;
        _lookupCts?.Cancel();
        _settings.GenreUnifyAfter = AfterBox.SelectedIndex;
        _settings.Save();
        Accepted = true;
        DialogResult = true;
    }
}
