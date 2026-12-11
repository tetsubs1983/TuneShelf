using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>
/// 重複を探す: 音声データが同じファイル・曲名とアーティストと長さが同じ曲をグループにして表示し、
/// チェックした曲を「_未整理\重複」へ移す (元に戻せる) かごみ箱へ移す。
/// 数万件でも軽く動くように、WPF のグループ表示・コレクションビューの絞り込みは使わず、
/// 件数は変更のたびに数え直さず増減だけ記録し、表示の更新はまとめて 1 回にする。
/// </summary>
public partial class DuplicateWindow : ToolWindow
{
    public sealed class Item : INotifyPropertyChanged
    {
        private bool _include;
        public required DupSong Song { get; init; }
        public required DupMember Member { get; init; }
        public required int GroupNo { get; init; }
        /// <summary>組ごとに背景を交互に変える。</summary>
        public bool Odd => GroupNo % 2 == 1;
        public required string Mark { get; init; }
        public string Title => Song.Title;
        public string Artist => Song.Artist;
        public string Album => Song.Album;
        public required string Quality { get; init; }
        public required string Length { get; init; }
        public string Reason => Member.Reason;
        public string Path => Song.Path;
        /// <summary>絞り込み用 (小文字)。</summary>
        public required string SearchKey { get; init; }
        /// <summary>Include が変わったとき (窓が件数を増減する)。</summary>
        internal Action<Item, bool>? Changed;
        public bool Include
        {
            get => _include;
            set
            {
                if (_include == value) return;
                _include = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Include)));
                Changed?.Invoke(this, value);
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly IReadOnlyList<DupSong> _songs;
    private readonly AppSettings _settings;
    private readonly string _what;
    /// <summary>調べた音声データのハッシュ (パス → 更新日時・ハッシュ)。窓を開き直しても、変わっていないファイルは読み直さない。</summary>
    private static readonly ConcurrentDictionary<string, (long Ticks, string? Hash)> HashCache = new(StringComparer.OrdinalIgnoreCase);

    private static string? CachedHash(string path)
    {
        long ticks;
        try { ticks = System.IO.File.GetLastWriteTimeUtc(path).Ticks; } catch { return null; }
        if (HashCache.TryGetValue(path, out var c) && c.Ticks == ticks) return c.Hash;
        var h = TagRecovery.SampledAudioHash(path);
        HashCache[path] = (ticks, h);
        return h;
    }
    private List<Item> _items = [];
    private List<Item> _visible = [];
    /// <summary>組ごとの曲数と、選んだ曲数 (全部選んだ組を数えるため)。</summary>
    private int[] _groupSize = [], _groupSelected = [];
    private int _selected, _fullGroups;
    private CancellationTokenSource? _cts;
    private bool _loading = true, _statusQueued;
    private readonly DispatcherTimer _filterTimer;
    private string _progressText = "";

    /// <summary>チェックした曲のパス。</summary>
    public List<string> Selected { get; } = [];
    public bool ToRecycleBin => ActionBox.SelectedIndex == 1;
    public bool Accepted { get; private set; }
    internal IReadOnlyList<Item> Items => _items;
    /// <summary>探し終わった (検証用)。</summary>
    internal Task SearchDone { get; private set; } = Task.CompletedTask;

    public DuplicateWindow(IReadOnlyList<DupSong> songs, AppSettings settings, string what)
    {
        InitializeComponent();
        _songs = songs;
        _settings = settings;
        _what = what;
        AudioBox.IsChecked = settings.DupAudio;
        TagsBox.IsChecked = settings.DupTags;
        AcrossBox.IsChecked = settings.DupAcrossAlbums;
        AcrossBox.IsEnabled = settings.DupTags;
        ActionBox.SelectedIndex = Math.Clamp(settings.DupAction, 0, 1);
        _filterTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => { _filterTimer!.Stop(); ApplyFilter(); }, Dispatcher);
        _filterTimer.Stop();
        _loading = false;
        IntroText.Text = $"{_what} ({songs.Count} 曲) から重複を探します。";
        Loaded += (_, _) => StartSearch();
        Closed += (_, _) => _cts?.Cancel();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.DupAudio = AudioBox.IsChecked == true;
        _settings.DupTags = TagsBox.IsChecked == true;
        _settings.DupAcrossAlbums = AcrossBox.IsChecked == true;
        _settings.Save();
        AcrossBox.IsEnabled = _settings.DupTags;
        StartSearch();
    }

    private void StartSearch()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var o = new DupOptions { CompareAudio = AudioBox.IsChecked == true, CompareTags = TagsBox.IsChecked == true, AcrossAlbums = AcrossBox.IsChecked == true };
        OkButton.IsEnabled = false;
        StatusText.Text = "重複を探しています…";
        SearchDone = SearchAsync(o, cts.Token);
    }

    /// <summary>進み具合は 0.15 秒に 1 回だけ画面に出す (1 ファイルごとに画面を更新すると重い)。</summary>
    private sealed class ThrottledProgress(DuplicateWindow w, CancellationToken ct) : IProgress<(int Done, int Total, string Text)>
    {
        private long _next;
        public void Report((int Done, int Total, string Text) p)
        {
            var now = Environment.TickCount64;
            if (now < Interlocked.Read(ref _next) && p.Done < p.Total) return;
            Interlocked.Exchange(ref _next, now + 150);
            w._progressText = p.Text;
            w.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!ct.IsCancellationRequested) w.StatusText.Text = w._progressText; });
        }
    }

    private async Task SearchAsync(DupOptions o, CancellationToken ct)
    {
        List<DupGroup> groups;
        List<Item> items;
        var old = _items.Where(i => i.Include != i.Member.Suggest).ToDictionary(i => i.Path, i => i.Include, StringComparer.OrdinalIgnoreCase);
        try
        {
            var progress = new ThrottledProgress(this, ct);
            (groups, items) = await Task.Run(() =>
            {
                var g = DuplicateFinder.Find(_songs, o, CachedHash, progress, ct);
                return (g, BuildItems(g, old));
            }, ct);
        }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested) return;
        Show(groups, items);
    }

    /// <summary>表の行を作る (表示する文字列は先に作っておく)。</summary>
    private List<Item> BuildItems(List<DupGroup> groups, Dictionary<string, bool> old)
    {
        var items = new List<Item>(groups.Sum(g => g.Members.Count));
        for (var n = 0; n < groups.Count; n++)
        {
            var g = groups[n];
            foreach (var m in g.Members)
            {
                var s = _songs[m.Index];
                items.Add(new Item
                {
                    Song = s, Member = m, GroupNo = n,
                    Mark = m.Keep ? $"残す ({g.Members.Count})" : m.SameAudio ? "同一" : "重複",
                    Quality = (s.Format != "" ? s.Format : System.IO.Path.GetExtension(s.Path).TrimStart('.').ToUpperInvariant()) +
                              (s.Lossless ? " ロスレス" : s.Bitrate > 0 ? $" {s.Bitrate}k" : ""),
                    Length = s.Duration > TimeSpan.Zero ? TextUtil.FormatDuration(s.Duration) : "",
                    SearchKey = $"{s.Title}\n{s.Artist}\n{s.Album}\n{s.Path}".ToLowerInvariant(),
                    Include = old.TryGetValue(s.Path, out var inc) ? inc : m.Suggest,
                });
            }
        }
        return items;
    }

    private void Show(List<DupGroup> groups, List<Item> items)
    {
        _items = items;
        _groupSize = new int[groups.Count];
        _groupSelected = new int[groups.Count];
        _selected = 0; _fullGroups = 0;
        foreach (var i in _items)
        {
            _groupSize[i.GroupNo]++;
            if (i.Include) { _selected++; _groupSelected[i.GroupNo]++; }
            i.Changed = OnItemChanged;
        }
        for (var g = 0; g < groups.Count; g++) if (_groupSize[g] > 0 && _groupSelected[g] == _groupSize[g]) _fullGroups++;
        ApplyFilter();

        var extra = groups.Sum(g => g.Members.Count - 1);
        IntroText.Text = groups.Count == 0
            ? $"{_what} ({_songs.Count} 曲) には重複は見つかりませんでした。" + (AcrossBox.IsChecked == true || TagsBox.IsChecked != true ? "" : "「別のアルバムの同じ曲も」で、ベスト盤などに入っている同じ曲も探せます。")
            : $"{_what} ({_songs.Count} 曲) で、重複のグループが {groups.Count} 組 (余分な {extra} ファイル) 見つかりました (背景の色が変わるところが組の区切り)。" +
              "各組の「残す」は音質のいちばん良いファイル (ロスレス → ビットレート → タグの多さ → 「(2)」の付かない名前) です。" +
              "同じアルバム・同じフォルダの重複と「(2)」付きのコピーは最初からチェックしてあります。別のアルバム (ベスト盤など) の同じ曲はチェックしていません。";
        UpdateStatus();
    }

    /// <summary>チェックの変更: 件数を増減し、表示の更新は少し後にまとめて 1 回。</summary>
    private void OnItemChanged(Item i, bool on)
    {
        var g = i.GroupNo;
        var wasFull = _groupSelected[g] == _groupSize[g];
        _selected += on ? 1 : -1;
        _groupSelected[g] += on ? 1 : -1;
        var isFull = _groupSelected[g] == _groupSize[g];
        if (wasFull != isFull) _fullGroups += isFull ? 1 : -1;
        if (_statusQueued) return;
        _statusQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _statusQueued = false; UpdateStatus(); });
    }

    private void UpdateStatus()
    {
        StatusText.Text = _selected == 0 ? "移す (消す) ファイルにチェックを入れてください。ダブルクリックでエクスプローラーに表示します。"
            : $"{_selected} ファイルを選択" + (_fullGroups > 0 ? $" — 注意: {_fullGroups} 組はすべてのファイルを選んでいます (1 つも残りません)" : "");
        OkButton.IsEnabled = _selected > 0;
    }

    /// <summary>絞り込み: 1 曲でも当てはまれば、その組全体を表示する。表には絞り込んだ一覧をそのまま渡す。</summary>
    private void ApplyFilter()
    {
        var q = FilterBox.Text.Trim().ToLowerInvariant();
        if (q == "") _visible = _items;
        else
        {
            var groups = new HashSet<int>();
            foreach (var i in _items) if (i.SearchKey.Contains(q, StringComparison.Ordinal)) groups.Add(i.GroupNo);
            _visible = _items.Where(i => groups.Contains(i.GroupNo)).ToList();
        }
        Grid.ItemsSource = _visible;
    }

    private void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // 入力のたびに絞り込むと重いので、打ち終わって 0.25 秒後に 1 回
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void SelectSuggested_Click(object sender, RoutedEventArgs e) { foreach (var i in _visible) i.Include = i.Member.Suggest; }
    private void SelectNone_Click(object sender, RoutedEventArgs e) { foreach (var i in _visible) i.Include = false; }

    private void Grid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is not Item i || e.OriginalSource is System.Windows.Controls.CheckBox) return;
        try { Process.Start("explorer.exe", $"/select,\"{i.Path}\""); } catch { }
    }

    // ---- 検証用 ----
    internal void SelectNoneForTest() => SelectNone_Click(this, new RoutedEventArgs());
    internal void SelectSuggestedForTest() => SelectSuggested_Click(this, new RoutedEventArgs());
    internal void ScrollForTest(int index) { if (Grid.Items.Count > index) Grid.ScrollIntoView(Grid.Items[index]); }
    internal void Accept() { _confirm = false; Ok_Click(this, new RoutedEventArgs()); }
    private bool _confirm = true;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Selected.Clear();
        Selected.AddRange(_items.Where(i => i.Include).Select(i => i.Path));
        if (Selected.Count == 0) return;
        var what = ToRecycleBin ? "ごみ箱へ移します" : $"「{Organizer.UnsortedFolder}\\重複」フォルダへ移します (「整頓」→「前回の整頓を元に戻す」で戻せます)";
        if (_confirm && MessageBox.Show(this, $"{Selected.Count} ファイルを{what}。" + (_fullGroups > 0 ? $"\n\n注意: {_fullGroups} 組はすべてのファイルを選んでいるので、その曲は 1 つも残りません。" : "") + "\n\nよろしいですか？",
                "重複を探す", MessageBoxButton.OKCancel, _fullGroups > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _cts?.Cancel();
        _settings.DupAction = ActionBox.SelectedIndex;
        _settings.Save();
        Accepted = true;
        DialogResult = true;
    }
}
