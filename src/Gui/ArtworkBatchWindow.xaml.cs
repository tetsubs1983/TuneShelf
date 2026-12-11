using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

/// <summary>
/// アートワークをアルバムごとにまとめて探す。アートワークのない曲があるアルバム (または全曲にない・あるアルバム・すべて) を一覧にし、
/// ネットで候補を探して、よく一致したものは自動でチェックする。気に入らなければ「ほかの候補」で選び直せる。
/// 同じアルバムのほかの曲に画像があるときは、まずそれを候補にする (ネットを使わない)。
/// </summary>
public partial class ArtworkBatchWindow : ToolWindow
{
    /// <summary>1 枚のアルバム (曲は MainWindow の行)。</summary>
    public sealed class Entry
    {
        public required string Artist { get; init; }
        public required string Album { get; init; }
        public required List<TrackRow> Rows { get; init; }
    }

    public enum PickState { NotSearched, Searching, FromAlbum, Found, Check, Manual, NotFound, Failed }

    public sealed class Item : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new(n)); }

        public required Entry Entry { get; init; }
        public string Album => Entry.Album == "" ? "(アルバム名なし)" : Entry.Album;
        public string Artist => Entry.Artist;
        public int Total => Entry.Rows.Count;
        public int MissingCount { get; init; }
        public string Songs => MissingCount == 0 ? $"{Total} 曲" : MissingCount == Total ? $"{Total} 曲 (全曲なし)" : $"{Total} 曲 (なし {MissingCount})";

        /// <summary>今の画像の代表 (画像のある曲)。表の縮小画像はその行のものを使う。</summary>
        public TrackRow? CurrentRow { get; init; }
        public string CurrentInfo => CurrentRow?.CurrentArtwork?.Summary ?? "アートワークなし";
        public long CurrentSort => CurrentRow?.ArtworkSortKey ?? 0;
        /// <summary>画像が小さい (縦横どちらかが 500px 未満) 曲がある。</summary>
        public bool SmallArt => Entry.Rows.Any(r => r.CurrentArtwork is { } a && Math.Min(a.Width, a.Height) < 500);

        private bool _include;
        public bool Include { get => _include; set { if (_include == value) return; _include = value; Raise(nameof(Include)); Changed?.Invoke(); } }
        public Action? Changed { get; set; }

        private PickState _state;
        public PickState StateValue { get => _state; set { _state = value; Raise(nameof(State), nameof(StateOrder)); } }
        public string State => _state switch
        {
            PickState.NotSearched => "", PickState.Searching => "検索中...", PickState.FromAlbum => "アルバム内の画像",
            PickState.Found => "見つかった", PickState.Check => "要確認", PickState.Manual => "選んだ画像",
            PickState.NotFound => "見つからない", _ => "検索できない",
        };
        public int StateOrder => _state switch
        {
            PickState.Check => 0, PickState.Found => 1, PickState.Manual => 2, PickState.FromAlbum => 3, PickState.NotFound => 4,
            PickState.Failed => 5, PickState.Searching => 6, _ => 7,
        };

        /// <summary>候補 (ネット)。Bytes があればそちら (手で選んだ画像・アルバム内の画像) を使う。</summary>
        public ArtworkCandidate? Candidate { get; private set; }
        public byte[]? Bytes { get; private set; }
        public BitmapSource? Pick { get; private set; }
        public string PickInfo { get; private set; } = "";
        public double Score { get; private set; } = -1;
        public bool HasPick => Pick != null;
        public bool Searched { get; set; }

        public void SetPick(BitmapSource img, ArtworkCandidate? c, byte[]? bytes, double score, string info)
        {
            Pick = img; Candidate = c; Bytes = bytes; Score = score; PickInfo = info;
            Raise(nameof(Pick), nameof(PickInfo), nameof(Score), nameof(HasPick));
        }

        /// <summary>設定する曲: アルバム内の画像なら画像のない曲だけ、ネットの画像ならアルバムの全曲 (1 つの画像にそろえる)。</summary>
        public List<TrackRow> Targets => StateValue == PickState.FromAlbum ? Entry.Rows.Where(r => r.CurrentArtwork == null).ToList() : Entry.Rows;
    }

    private readonly AppSettings _settings;
    private readonly ObservableCollection<Item> _items = [];
    private readonly ICollectionView _view;
    private readonly DispatcherTimer _filterTimer;
    private CancellationTokenSource? _searchCts;
    private readonly CancellationTokenSource _closeCts = new();
    private bool _busy;

    /// <summary>OK のとき: 設定する曲と画像。</summary>
    public List<(List<TrackRow> Rows, byte[] Image)> Result { get; } = [];
    public bool SaveAfter => AfterBox.SelectedIndex == 1;
    public override bool IsBusy => _busy;

    public ArtworkBatchWindow(List<Entry> albums, AppSettings settings, string what)
    {
        InitializeComponent();
        _settings = settings;
        foreach (var e in albums)
        {
            var missing = e.Rows.Count(r => r.CurrentArtwork == null);
            var withArt = e.Rows.FirstOrDefault(r => r.CurrentArtwork != null);
            var it = new Item { Entry = e, MissingCount = missing, CurrentRow = withArt };
            // 同じアルバムのほかの曲に画像があれば、それを候補に (画像のない曲だけに設定)
            if (missing > 0 && withArt?.CurrentArtwork is { Decodable: true } a && Artwork.Thumbnail(a.Data, 120) is { } img)
            {
                it.SetPick(img, null, a.Data, 1.0, $"同じアルバムのほかの曲の画像 ({a.Summary}) — 画像のない {missing} 曲に設定します");
                it.StateValue = PickState.FromAlbum;
                it.Include = true;
            }
            _items.Add(it);
        }
        foreach (var it in _items) it.Changed = UpdateStatus;
        _view = CollectionViewSource.GetDefaultView(_items);
        _view.SortDescriptions.Add(new SortDescription(nameof(Item.Artist), ListSortDirection.Ascending));
        _view.SortDescriptions.Add(new SortDescription(nameof(Item.Album), ListSortDirection.Ascending));
        _view.Filter = o => o is Item i && Visible(i);
        Grid.ItemsSource = _view;
        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); _view.Refresh(); UpdateStatus(); };

        ShowBox.SelectedIndex = Math.Clamp(settings.ArtBatchFilter, 0, 4);
        AfterBox.SelectedIndex = Math.Clamp(settings.ArtBatchAfter, 0, 1);
        IntroText.Text = $"{what}の {albums.Count} 枚のアルバムです。「候補を探す」で表示中のアルバムのアートワークをネット " +
                         "(iTunes・Deezer・Cover Art Archive・Wikipedia・VGMdb、語学教材などは本・オーディオブックの表紙も) で探し、よく一致したものはチェックします。" +
                         "違う画像はダブルクリック (「ほかの候補...」) で選び直せます。チェックしたアルバムだけに設定します (「保存」まではファイルは変わりません)。";
        Closed += (_, _) => { _searchCts?.Cancel(); _closeCts.Cancel(); };
        UpdateStatus();
    }

    private bool Visible(Item i)
    {
        var ok = ShowBox.SelectedIndex switch
        {
            0 => i.MissingCount > 0,
            1 => i.MissingCount == i.Total,
            2 => i.MissingCount == 0,
            4 => i.SmallArt,
            _ => true,
        };
        if (!ok) return false;
        var f = FilterBox.Text.Trim();
        return f == "" || i.Album.Contains(f, StringComparison.OrdinalIgnoreCase) || i.Artist.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<Item> Shown => _view.Cast<Item>();

    private void UpdateStatus()
    {
        if (_busy || _searchCts != null) return;
        var shown = Shown.ToList();
        var chk = _items.Count(i => i.Include);
        StatusText.Text = $"表示 {shown.Count} 枚 (全 {_items.Count} 枚、アートワークのない曲があるアルバム {_items.Count(i => i.MissingCount > 0)} 枚)" +
                          $" / 候補あり {_items.Count(i => i.HasPick)} 枚 / チェック {chk} 枚" +
                          (_items.Any(i => i.StateValue == PickState.Check) ? $" / 要確認 {_items.Count(i => i.StateValue == PickState.Check)} 枚" : "");
        OkButton.IsEnabled = chk > 0;
    }

    private void ShowBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_view == null) return;
        _view.Refresh();
        UpdateStatus();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) { _filterTimer?.Stop(); _filterTimer?.Start(); }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.Include = false;
        UpdateStatus();
    }

    // ---------- まとめて探す ----------

    private async void Find_Click(object sender, RoutedEventArgs e)
    {
        if (_searchCts != null) { _searchCts.Cancel(); return; } // 探している途中なら止める
        await SearchAsync(Shown.Where(i => !i.Searched && i.StateValue == PickState.NotSearched).ToList());
    }

    /// <summary>候補を探す (同時に 3 枚まで。iTunes は 2 秒に 1 回までなので、それ以上増やしても速くならない)。</summary>
    internal async Task SearchAsync(List<Item> targets)
    {
        if (targets.Count == 0) { StatusText.Text = "探していないアルバムはありません (選び直すときはダブルクリック)"; return; }
        _searchCts = CancellationTokenSource.CreateLinkedTokenSource(_closeCts.Token);
        var ct = _searchCts.Token;
        FindButton.Content = "止める";
        OkButton.IsEnabled = false;
        var done = 0;
        var queue = new Queue<Item>(targets);
        var started = DateTime.Now;
        void Progress()
        {
            var eta = done > 2 ? TimeSpan.FromSeconds((DateTime.Now - started).TotalSeconds / done * (targets.Count - done)) : (TimeSpan?)null;
            StatusText.Text = $"探しています... {done} / {targets.Count} 枚" + (eta is { } t ? $" (残り約 {(t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} 分" : $"{t.TotalSeconds:0} 秒")})" : "") +
                              $" — 見つかった {targets.Count(i => i.StateValue == PickState.Found)}・要確認 {targets.Count(i => i.StateValue == PickState.Check)}・見つからない {targets.Count(i => i.StateValue is PickState.NotFound or PickState.Failed)}";
        }
        Progress();
        async Task Worker()
        {
            while (!ct.IsCancellationRequested && queue.TryDequeue(out var it))
            {
                await FindOneAsync(it, ct);
                done++;
                Progress();
            }
        }
        try { await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Worker())); }
        catch (OperationCanceledException) { }
        finally
        {
            foreach (var i in targets.Where(i => i.StateValue == PickState.Searching)) i.StateValue = PickState.NotSearched;
            _searchCts.Dispose(); _searchCts = null;
            if (IsLoaded) FindButton.Content = "候補を探す";
        }
        UpdateStatus();
        if (ct.IsCancellationRequested && !_closeCts.IsCancellationRequested) StatusText.Text = $"止めました ({done} / {targets.Count} 枚)。もう一度「候補を探す」で続きから探します — " + StatusText.Text;
    }

    private async Task FindOneAsync(Item it, CancellationToken ct)
    {
        it.StateValue = PickState.Searching;
        try
        {
            var artist = it.Artist.StartsWith('(') ? "" : it.Artist;
            var list = await CoverArt.SearchAsync(artist, it.Entry.Album, _settings.ITunesCountry, ct, CoverArtScope.Quick);
            if (list.FirstOrDefault() is not { Score: >= 0.85 })
                list = CoverArt.Rank(list.Concat(await CoverArt.SearchAsync(artist, it.Entry.Album, _settings.ITunesCountry, ct, CoverArtScope.Rest)));
            it.Searched = true;
            // 画像が取れた最初の候補 (Cover Art Archive などは画像が無いことがある)
            // 一致度 50% 未満は別のもの (同じ言葉を含むだけ) なので候補にしない
            foreach (var c in list.Where(c => c.Score >= 0.5).Take(6))
            {
                ct.ThrowIfCancellationRequested();
                BitmapSource? img = null;
                try { img = Artwork.Thumbnail(await Http.GetBytesAsync(c.ThumbUrl, ct), 120); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { }
                if (img == null) continue;
                it.SetPick(img, c, null, c.Score, Describe(c));
                // 本の表紙は、題名だけ一致 (著者がアーティストと違う) なら自動では選ばない (同じ題名の別の本のことがある)
                var sure = c.Score >= 0.8 && (!CoverArt.IsBookSource(c.Source) || CoverArt.Score(artist, it.Entry.Album, c) >= 0.8);
                it.StateValue = sure ? PickState.Found : PickState.Check;
                it.Include = sure;
                return;
            }
            it.StateValue = PickState.NotFound;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { it.StateValue = PickState.NotSearched; throw; }
        catch { it.StateValue = PickState.Failed; }
    }

    private static string Describe(ArtworkCandidate c) =>
        $"{c.Source} · 一致 {c.Score * 100:0}% · " + c.Caption.Replace("\n", " / ") + (c.Size > 0 ? $" ({c.Size}px)" : "");

    // ---------- 1 枚ずつ選び直す ----------

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) != null) Other_Click(sender, e);
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var x = d; x != null; x = System.Windows.Media.VisualTreeHelper.GetParent(x) is { } p ? p : null)
            if (x is T t) return t;
        return null;
    }

    private void Other_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is not Item it) { StatusText.Text = "アルバムを選んでください"; return; }
        var w = new ArtworkSearchWindow(it.Artist, it.Entry.Album, _settings) { Owner = this };
        if (w.ShowDialog() != true || w.Result == null) return;
        var img = Artwork.Thumbnail(w.Result, 120);
        if (img == null) return;
        it.SetPick(img, null, w.Result, 1.0, $"選んだ画像 ({Artwork.Inspect(w.Result).Summary})");
        it.StateValue = PickState.Manual;
        it.Searched = true;
        it.Include = true;
        UpdateStatus();
    }

    // ---------- 設定 ----------

    private async void Ok_Click(object sender, RoutedEventArgs e) => await AcceptAsync();

    internal async Task AcceptAsync()
    {
        _searchCts?.Cancel();
        var chosen = _items.Where(i => i.Include && i.HasPick).ToList();
        if (chosen.Count == 0) return;
        _settings.ArtBatchFilter = ShowBox.SelectedIndex;
        _settings.ArtBatchAfter = AfterBox.SelectedIndex;
        _busy = true;
        OkButton.IsEnabled = false; FindButton.IsEnabled = false;
        var failed = new List<string>();
        var done = 0;
        try
        {
            using var gate = new SemaphoreSlim(4);
            var results = await Task.WhenAll(chosen.Select(async it =>
            {
                await gate.WaitAsync(_closeCts.Token);
                try
                {
                    var bytes = it.Bytes ?? await ArtworkSearchWindow.DownloadAsync(it.Candidate!, _closeCts.Token);
                    StatusText.Text = $"高解像度の画像をダウンロード中... {++done} / {chosen.Count} 枚";
                    return (it, bytes);
                }
                finally { gate.Release(); }
            }));
            foreach (var (it, bytes) in results)
                if (bytes != null) Result.Add((it.Targets, bytes));
                else failed.Add($"{it.Artist} / {it.Album}");
        }
        catch (OperationCanceledException) { return; }
        finally { _busy = false; }
        if (failed.Count > 0 && Result.Count > 0 &&
            MessageBox.Show(this, $"{failed.Count} 枚は画像をダウンロードできませんでした:\n" + string.Join("\n", failed.Take(15)) +
                $"\n\nダウンロードできた {Result.Count} 枚を設定しますか？", "アートワークをまとめて探す", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            Result.Clear(); OkButton.IsEnabled = true; FindButton.IsEnabled = true; UpdateStatus(); return;
        }
        if (Result.Count == 0) { StatusText.Text = "画像をダウンロードできませんでした"; OkButton.IsEnabled = true; FindButton.IsEnabled = true; return; }
        DialogResult = true;
    }

    // ---------- 検証用 ----------
    internal List<Item> Items => _items.ToList();
    internal List<Item> ShownItems => Shown.ToList();
    internal void SetShowForTest(int index) => ShowBox.SelectedIndex = index;
    internal Task SearchShownForTest(int max) => SearchAsync(Shown.Where(i => i.StateValue == PickState.NotSearched).Take(max).ToList());
}
