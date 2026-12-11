using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shell;
using Microsoft.Win32;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

public partial class MainWindow : Window
{
    public static ObservableCollection<string> GenreSuggestions { get; } = new(
    [
        "J-Pop", "J-Rock", "アニメ", "ポップ", "ロック", "オルタナティブ", "ダンス", "エレクトロニック", "ヒップホップ/ラップ",
        "R&B/ソウル", "ジャズ", "クラシック", "サウンドトラック", "シンガーソングライター", "歌謡曲", "演歌", "K-Pop",
        "ブルース", "カントリー", "フォーク", "レゲエ", "メタル", "パンク", "ワールド", "ニューエイジ", "イージーリスニング",
        "インストゥルメンタル", "ヴォーカル", "キッズ", "ラテン", "ゲーム", "Pop", "Rock", "Jazz", "Classical", "Soundtrack", "Electronic",
    ]);

    internal readonly AppSettings Settings = AppSettings.Load();
    private ObservableCollection<TrackRow> _rows = [];
    private ListCollectionView _view;
    private readonly UndoManager _undo = new();
    private CancellationTokenSource? _busyCts;
    private Func<TrackRow, bool> _nodeFilter = _ => true;
    private string _nodeKey = "*";
    private string _search = "";
    /// <summary>最後に開いたフォルダ (整頓の既定の整頓先)。</summary>
    private string? _root;

    /// <summary>ウィンドウのタイトル (バージョン付き)。</summary>
    private static string AppTitle => $"TuneShelf v{Http.AppVersion}";

    public MainWindow()
    {
        InitializeComponent();
        Title = AppTitle;
        VersionText.Text = "v" + Http.AppVersion;
        TrackRow.Undo = _undo;
        GenreWeb.Load(AppSettings.GenreWebPath);
        LookupCache.Load(Path.Combine(AppSettings.Dir, "lookup-cache.json.gz")); // 一括取得の前回の結果
        ApplySettingsToCore();
        InitPlayer();
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
        TrackGrid.ItemsSource = _view;
        _view.Filter = FilterRow;

        TreeModeBox.ItemsSource = LibraryTree.Modes.Select(m => new { m.Key, m.Label }).ToList();
        TreeModeBox.SelectedIndex = Math.Max(0, Array.FindIndex(LibraryTree.Modes, m => m.Key == Settings.TreeMode));

        // セル内の文字を縦中央に (編集時の TextBox も同じ高さに)
        var cellText = new Style(typeof(TextBlock));
        cellText.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        cellText.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cellText.Setters.Add(new Setter(MarginProperty, new Thickness(6, 0, 4, 0)));
        foreach (var col in TrackGrid.Columns.OfType<DataGridTextColumn>()) col.ElementStyle = cellText;

        foreach (var col in TrackGrid.Columns)
            if (Settings.HiddenColumns.Contains(ColumnKey(col))) col.Visibility = Visibility.Collapsed;

        Width = Settings.WindowWidth; Height = Settings.WindowHeight;
        if (Settings.WindowMaximized) WindowState = WindowState.Maximized;

        _undo.Changed += UpdateCounts;
        InputBindings.Add(new KeyBinding(new Cmd(() => Save_Click(this, new())), Key.S, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Cmd(() => Open_Click(this, new())), Key.O, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Cmd(() => { SearchBox.Focus(); SearchBox.SelectAll(); }), Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Cmd(() => Lookup_Click(this, new())), Key.L, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Cmd(RebuildTree), Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new Cmd(() => _ = BulkEditAsync(fromTree: LibTree.IsKeyboardFocusWithin)), Key.E, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Cmd(() => PlayerPlay_Click(this, new())), Key.Space, ModifierKeys.Control)); // 再生 / 一時停止 (どこにいても)
        InputBindings.Add(new KeyBinding(new Cmd(() => Rip_Click(this, new())), Key.R, ModifierKeys.Control));

        Drop += Window_Drop;
        DragOver += (_, e) => { e.Effects = !_treeDragging && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        InitTreeDrag();
        InitGridDrag();
        InitTreeSelect();
        Closing += Window_Closing;
        Loaded += async (_, _) =>
        {
            BuildRecentMenu();
            UpdateCounts();
            UpdateSelectionPanel();
            var all = Environment.GetCommandLineArgs().Skip(1).ToList();
            var shot = all.IndexOf("--screenshot") is var si and >= 0 && si + 1 < all.Count ? all[si + 1] : null;
            var args = all.Where(a => a != shot && (Directory.Exists(a) || File.Exists(a))).ToList();
            await Task.Run(() => LibraryCache.Load(AppSettings.CachePath));
            // 画面確認モードでは本来のライブラリ登録を変えない (TUNESHELF_DATA で設定を分けたときは登録も試す)
            var isolated = Environment.GetEnvironmentVariable("TUNESHELF_DATA") is { Length: > 0 };
            if (args.Count > 0) await LoadAsync(args, append: false, register: shot == null || isolated);
            else if (Settings.LoadLibraryOnStartup && Settings.LibraryFolders.Count > 0) await LoadLibraryAsync(rescan: false);
            UpdateLibraryText();
            if (shot != null) await SaveScreenshotAndExit(shot, all.Contains("--autofix"));
        };
    }

    /// <summary>検証・README 用: ウィンドウの描画を PNG に保存して終了する (--screenshot out.png [--autofix])。</summary>
    private async Task SaveScreenshotAndExit(string path, bool autofix)
    {
        if (_rows.Count > 0)
        {
            TrackGrid.SelectedCells.Clear();
            var target = _view.Cast<TrackRow>().FirstOrDefault(r => r.CurrentArtwork != null) ?? _view.Cast<TrackRow>().First();
            TrackGrid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(target, TrackGrid.Columns[4]);
            TrackGrid.SelectedCells.Add(TrackGrid.CurrentCell);
            if (autofix)
            {
                try
                {
                    foreach (var r in _rows.Where(r => r != target)) TrackGrid.SelectedCells.Add(new System.Windows.Controls.DataGridCellInfo(r, TrackGrid.Columns[4]));
                    AutoFix_Click(this, new());
                    if (Environment.GetCommandLineArgs().Contains("--save"))
                    {
                        await SaveAsync();
                        File.WriteAllText(path + ".save.txt", $"dirty={_rows.Count(r => r.IsDirty)} status={StatusText.Text}");
                    }
                }
                catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
            }
        }
        await Task.Delay(1500);
        RenderToPng(this, path);
        if (Environment.GetCommandLineArgs().Contains("--dialogs") && _rows.Count > 0)
        {
            var rows = _rows.Where(r => r.Album == "First Love").ToList();
            if (rows.Count == 0) rows = [.. _rows.Take(3)];
            Window[] dialogs =
            [
                new LookupWindow(rows, Settings),
                new ArtworkSearchWindow(LibraryTree.ArtistOf(rows[0]), rows[0].Album, Settings),
                new OrganizeWindow([.. _rows], rows, _root, Settings),
                new FileNameWindow([.. _rows]),
                new SettingsWindow(Settings),
                new GenreMapWindow(_rows.Select(r => r.Genre).ToList(), Settings),
                new GatherWindow(Settings.LibraryFolders.Where(Directory.Exists).ToList(), UntaggedAudioPaths()),
                new RenameWindow(_rows.Select(r => (r.File.Path, r.OriginalTags.Clone())).ToList(), Settings),
                new BulkEditWindow([.. _rows], Settings, "選択した曲"),
                new RecoverWindow(_rows.Take(20).Select(r => new RecoveryItem { Path = r.File.Path, Current = r.OriginalTags.Clone(), Duration = r.File.Duration }).ToList(), Settings),
            ];
            foreach (var d in dialogs)
            {
                d.Owner = this; d.Show();
                await Task.Delay(d is LookupWindow or ArtworkSearchWindow ? 9000 : 800);
                if (d is OrganizeWindow ow) { ow.PreviewButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(1500); }
                if (d is RecoverWindow rw)
                {
                    rw.StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(1000);
                    for (var i = 0; i < 120 && rw.StartButton.Content as string == "中止"; i++) await Task.Delay(1000);
                    await Task.Delay(500);
                }
                RenderToPng(d, Path.ChangeExtension(path, null) + "-" + d.GetType().Name + ".png");
                d.Close();
            }
        }
        if (Environment.GetCommandLineArgs().Contains("--batch") && _rows.Count > 0)
        {
            var bw = new BatchLookupWindow(_rows.Where(r => r.ReadError == null).GroupBy(AlbumKey).ToList(), Settings) { Owner = this };
            bw.Show();
            await Task.Delay(500);
            bw.StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            for (var i = 0; i < 120 && bw.Progress.Visibility == Visibility.Visible; i++) await Task.Delay(1000);
            await Task.Delay(1000);
            RenderToPng(bw, Path.ChangeExtension(path, null) + "-batch.png");
            bw.Close();
        }
        if (Environment.GetCommandLineArgs().Contains("--batch-apply") && _rows.Count > 0)
        {
            // 一括取得 → 「チェックしたアルバムに反映」→ 保存・仕訳 までを通しで実行
            try
            {
                await BatchLookupAsync(_rows.ToList(), async bw =>
                {
                    await Task.Delay(500);
                    bw.StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(1500);
                    for (var i = 0; i < 180 && bw.Progress.Visibility == Visibility.Visible; i++) await Task.Delay(1000);
                    await Task.Delay(500);
                    RenderToPng(bw, Path.ChangeExtension(path, null) + "-batch.png");
                    bw.ApplyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                });
                await Task.Delay(500);
                File.WriteAllText(path + ".apply.txt",
                    $"dirty={_rows.Count(r => r.IsDirty)}\nstatus={StatusText.Text}\n" +
                    string.Join("\n", _rows.Select(r => $"{r.Genre} | {r.Artist} | {r.AlbumArtist} | {r.Album} | {r.File.Path}")));
                RenderToPng(this, path);
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--play") && _rows.Count > 0)
        {
            // 内蔵プレイヤーで再生 → 途中へシーク → 次の曲 → 再生中の曲のタグを保存 (ファイルを手放して続きから再生) を確かめる (検証用)
            try
            {
                _audio.Volume = 0;
                var all = TrackGrid.Items.Cast<object>().OfType<TrackRow>().Where(r => r.ReadError == null).ToList();
                var formats = new List<string>();
                foreach (var r in all)
                {
                    PlayRow(r);
                    await Task.Delay(900);
                    formats.Add($"  {r.FileName}: playing={_playing == r && _audio.IsPlaying} decoder={_audio.Decoder} pos={_audio.Position.TotalSeconds:F1}/{_audio.Duration.TotalSeconds:F1}");
                }
                File.WriteAllText(path + ".formats.txt", string.Join("\n", formats));
                var first = all[0];
                PlayRow(first);
                await Task.Delay(1500);
                var log = new List<string> { "order=" + string.Join(", ", TrackGrid.Items.Cast<object>().OfType<TrackRow>().Select(r => r.FileName)) + " / view=" + string.Join(", ", _view.Cast<TrackRow>().Select(r => r.FileName)) };
                log.Add($"1 playing={_playing?.FileName} decoder={_audio.Decoder} pos={_audio.Position.TotalSeconds:F1} len={_audio.Duration.TotalSeconds:F1}");
                _audio.Position = TimeSpan.FromSeconds(_audio.Duration.TotalSeconds / 2);
                await Task.Delay(600);
                log.Add($"2 seek pos={_audio.Position.TotalSeconds:F1}");
                RenderToPng(this, Path.ChangeExtension(path, null) + "-play.png");
                PlayerNext_Click(this, new());
                await Task.Delay(800);
                log.Add($"3 next playing={_playing?.FileName} pos={_audio.Position.TotalSeconds:F1}");
                var cur = _playing!;
                cur.Comment = "player test";
                var before = _audio.Position;
                await SaveAsync();
                await Task.Delay(800);
                log.Add($"4 saved dirty={cur.IsDirty} comment={TagIO.Read(cur.File.Path).Tags[TagField.Comment]} playing={_playing?.FileName} isPlaying={_audio.IsPlaying} pos={_audio.Position.TotalSeconds:F1} (before {before.TotalSeconds:F1})");
                log.Add($"status={StatusText.Text}");
                File.WriteAllText(path + ".play.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--tree-drag") && _rows.Count > 0)
        {
            // 左のツリーのアルバムを、エクスプローラーへドロップして移動したのと同じ状態にして後処理を確かめる (検証用)
            try
            {
                LibNode? Find(IEnumerable<LibNode> ns) { foreach (var n in ns) { if (n.Glyph == "" || n.Key.Contains("/al:") || (n.Children.Count == 0 && n.Key != "*")) return n; if (Find(n.Children) is { } c) return c; } return null; }
                var node = Find((IEnumerable<LibNode>)LibTree.ItemsSource)!;
                var rows = _rows.Where(node.Filter).ToList();
                var paths = Organizer.PathsForDrag(rows.Select(r => r.File.Path), Settings.LibraryFolders);
                var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
                var dest = Path.Combine(Path.GetTempPath(), "ts-drag-dest-" + Environment.ProcessId);
                Directory.CreateDirectory(dest);
                foreach (var p in (string[])data.GetData(DataFormats.FileDrop)!)
                    if (Directory.Exists(p)) Directory.Move(p, Path.Combine(dest, Path.GetFileName(p))); else File.Move(p, Path.Combine(dest, Path.GetFileName(p)));
                var before = _rows.Count;
                AfterTreeDrop($"「{node.Name}」", rows, paths, DragDropEffects.Move, paths.Count(Directory.Exists));
                File.WriteAllText(path + ".drag.txt", $"node={node.Name} rows={rows.Count} paths={string.Join(" | ", paths)}\nrowsBefore={before} rowsAfter={_rows.Count}\nmoved={string.Join(" | ", Directory.GetFileSystemEntries(dest, "*", SearchOption.AllDirectories))}\nstatus={StatusText.Text}");
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--recover") && _rows.Count > 0)
        {
            // タグの復旧を画面なしで実行し、調べた結果と反映後のタグを書き出す (検証用。API キーは環境変数 ACOUSTID_KEY)
            try
            {
                var lines = new List<string>();
                await RecoverTagsAsync(confirm: false, Environment.GetEnvironmentVariable("ACOUSTID_KEY") ?? "", items =>
                {
                    foreach (var i in items.OrderBy(i => i.Path))
                        lines.Add($"{Path.GetFileName(i.Path)} | dup={(i.DuplicateOf != null ? Path.GetFileName(i.DuplicateOf.Path) : "")} | {i.Method} {i.Confidence}% | " +
                                  (i.Proposed == null ? "" : $"{i.Proposed[TagField.Track]} {i.Proposed[TagField.Title]} / {i.Proposed[TagField.Artist]} / {i.Proposed[TagField.Album]} / {i.Proposed[TagField.Year]}"));
                });
                lines.Add("status=" + StatusText.Text);
                lines.Add("rows: " + string.Join(" | ", _rows.Select(r => $"{r.FileName}={r.Title}{(r.IsDirty ? "*" : "")}")));
                File.WriteAllText(path + ".recover.txt", string.Join("\n", lines));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--play-continue") && _rows.Count > 0)
        {
            // 再生しながらほかの操作 (検索・ツリー・編集・元に戻す・まとめて編集・保存・選択) をしても、再生が続くかを確かめる (検証用)
            try
            {
                _audio.Volume = 0;
                var log = new List<string>();
                var first = _view.Cast<TrackRow>().First(r => r.ReadError == null);
                var other = _view.Cast<TrackRow>().Last(r => r != first);
                PlayRow(first);
                async Task Step(string name, Func<Task> act)
                {
                    try { await act(); } catch (Exception ex) { log.Add($"{name}: 例外 {ex.Message}"); }
                    await Task.Delay(700);
                    log.Add($"{name}: playing={_playing?.FileName} isPlaying={_audio.IsPlaying} pos={_audio.Position.TotalSeconds:F1}");
                }
                await Step("開始", () => Task.CompletedTask);
                await Step("検索", async () => { SearchBox.Text = "o"; await Task.Delay(300); SearchBox.Text = "zzz"; await Task.Delay(300); });
                await Step("検索を消す", () => { SearchBox.Text = ""; return Task.CompletedTask; });
                await Step("ツリーで選ぶ", () => { var n = Flatten(TreeRoots).Last(); SelectTreeKeys([n.Key]); return Task.CompletedTask; });
                await Step("ツリーを作り直す", () => { RebuildTree(); return Task.CompletedTask; });
                await Step("表で選ぶ", () => { TrackGrid.SelectedCells.Clear(); TrackGrid.SelectedCells.Add(new System.Windows.Controls.DataGridCellInfo(other, TrackGrid.Columns[4])); return Task.CompletedTask; });
                await Step("編集", () => { other.Comment = "x"; AfterBulkChange(); return Task.CompletedTask; });
                await Step("元に戻す", () => { Undo_Click(this, new()); return Task.CompletedTask; });
                await Step("まとめて編集", () => BulkEditAsync(fromTree: false, async w => { await Task.Delay(300); w.SetField(TagField.Comment, "bulk"); w.Accept(); }));
                await Step("保存 (ほかの曲)", () => SaveAsync());
                await Step("再生中の曲を編集して保存", async () => { first.Comment = "playing"; await SaveAsync(); });
                await Step("ファイル名の付け直し", () => RenameRowsAsync([.. _rows], "{Title}"));
                await Step("元に戻す", () => { Undo_Click(this, new()); return Task.CompletedTask; });
                // 別ウィンドウを開いたまま、メイン画面を操作できるか
                await Step("設定を開いたまま検索", async () =>
                {
                    var sw = new SettingsWindow(Settings) { Owner = this };
                    var shown = OpenToolAsync(sw);
                    await Task.Delay(400);
                    var again = await OpenToolAsync(new SettingsWindow(Settings) { Owner = this }); // 2 つ目は開かない
                    SearchBox.Text = "o"; await Task.Delay(400);
                    log.Add($"  main.IsEnabled={IsEnabled} settingsVisible={sw.IsVisible} second={again} status={StatusText.Text} filtered={_view.Cast<object>().Count()}");
                    SearchBox.Text = "";
                    sw.Close();
                    log.Add($"  closedResult={await shown}");
                });
                // 整頓のウィンドウを開いたまま、再生中の曲を移動 → 元に戻す (一覧の場所がすぐ変わり、再生が続くか)
                await Step("整頓 (開いたまま移動・元に戻す)", async () =>
                {
                    await SaveAsync();
                    var dest = Path.Combine(Path.GetTempPath(), "ts-org-" + Environment.ProcessId);
                    void Click(System.Windows.Controls.Button b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await OrganizeAsync(async ow =>
                    {
                        ow.SkipConfirm = true;
                        await Task.Delay(500);
                        ow.DestBox.Text = dest;
                        Click(ow.PreviewButton);
                        for (var i = 0; i < 50 && !ow.RunButton.IsEnabled; i++) await Task.Delay(200);
                        Click(ow.RunButton);
                        for (var i = 0; i < 100 && ow.IsBusy; i++) await Task.Delay(200);
                        await Task.Delay(1000);
                        SearchBox.Text = "o"; await Task.Delay(300); SearchBox.Text = "";
                        log.Add($"  移動後: open={ow.IsVisible} playing={_playing?.File.Path} isPlaying={_audio.IsPlaying} pos={_audio.Position.TotalSeconds:F1} inDest={_rows.Count(r => r.File.Path.StartsWith(dest, StringComparison.OrdinalIgnoreCase))}/{_rows.Count} status={StatusText.Text}");
                        Click(ow.UndoButton);
                        for (var i = 0; i < 100 && ow.IsBusy; i++) await Task.Delay(200);
                        await Task.Delay(1000);
                        log.Add($"  戻した後: playing={_playing?.File.Path} isPlaying={_audio.IsPlaying} pos={_audio.Position.TotalSeconds:F1} inDest={_rows.Count(r => r.File.Path.StartsWith(dest, StringComparison.OrdinalIgnoreCase))} exists={_rows.All(r => File.Exists(r.File.Path))}");
                    });
                });
                // 列見出しで並べ替えたとき、同じアーティスト・アルバムの中はディスク → 曲順 (曲順 1 の曲をディスク 2 にして確かめる)
                foreach (var r in _rows.Where(r => r.TrackNo == 1)) r.Disc = "2";
                foreach (var key in new[] { "Artist", "Album", "Artist" })
                {
                    var col = TrackGrid.Columns.First(c => c.SortMemberPath == key);
                    col.SortDirection = null;
                    Grid_Sorting(TrackGrid, new System.Windows.Controls.DataGridSortingEventArgs(col));
                    var order = _view.Cast<TrackRow>().Select(r => $"{r.Get(key == "Artist" ? TagField.Artist : TagField.Album)}|{r.Disc}|{r.Track}").ToList();
                    log.Add($"sort {key}: " + string.Join("  ", order));
                }
                File.WriteAllText(path + ".playcont.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--rip"))
        {
            // 実際の CD で: 読み込み → DB 検索 → 1 曲目だけ取り込み → ライブラリへ追加 を確かめる (検証用。保存先は一時フォルダ、取り出しはしない)
            try
            {
                var log = new List<string>();
                var lib = Path.Combine(Path.GetTempPath(), "ts-rip-lib-" + Environment.ProcessId);
                await RipCdAsync(async w =>
                {
                    for (var i = 0; i < 120 && !(w.LookupText.Text.Contains("反映") || w.LookupText.Text.Contains("見つかりません")); i++) await Task.Delay(500);
                    // オフセットの自動検出 (AccurateRip に登録のある CD で、未設定のとき) が終わるまで待つ
                    for (var i = 0; i < 120 && !w.RipButton.IsEnabled; i++) await Task.Delay(500);
                    await Task.Delay(3000); // アートワーク
                    log.Add($"offset: '{w.OffsetBox.Text}' hint={w.OffsetHint.Text} status={w.StatusText.Text}");
                    log.Add($"disc: {w.DiscText.Text}");
                    log.Add($"lookup: {w.LookupText.Text}");
                    log.Add($"album={w.AlbumBox.Text} / {w.AlbumArtistBox.Text} / {w.GenreBox.Text} / {w.YearBox.Text} disc={w.DiscBox.Text}/{w.DiscCountBox.Text} art={w.ArtImage.Source != null}");
                    foreach (var r in w.TrackGrid.Items.OfType<RipWindow.RipRow>()) log.Add($"  {r.Number,2} {r.LengthText,6} {r.Title} | {r.Artist}");
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-rip1.png");
                    w.LibraryBox.Text = lib;
                    w.CkEject.IsChecked = false;
                    var pick = (Environment.GetEnvironmentVariable("TS_RIP_TRACKS") ?? "1").Split(',').Select(int.Parse).ToHashSet();
                    foreach (var r in w.TrackGrid.Items.OfType<RipWindow.RipRow>()) r.Include = pick.Contains(r.Number);
                    log.Add($"sample: {w.SampleText.Text}");
                    await w.RipAsync(confirm: false);
                    log.Add($"status: {w.StatusText.Text}");
                    foreach (var r in w.TrackGrid.Items.OfType<RipWindow.RipRow>().Where(r => r.Status != "")) log.Add($"  {r.Number}: {r.Status} / {r.Detail.Replace("\n", " | ")}");
                    await Task.Delay(1500);
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-rip2.png");
                    foreach (var f in w.LastRipped)
                    {
                        var tf = TagIO.Read(f);
                        log.Add($"file: {f} dur={tf.Duration} fmt={tf.Format} {tf.Codec} art={tf.Artwork != null}");
                        log.Add("  tags: " + string.Join(" | ", TrackTags.AllFields.Where(x => tf.Tags[x] != "").Select(x => $"{x}={tf.Tags[x]}")));
                    }
                    if (w.LastLog != null) log.Add("---- log: " + w.LastLog + "\n" + File.ReadAllText(w.LastLog));
                    w.LibraryBox.Text = Settings.LibraryFolders.FirstOrDefault() ?? ""; // 検証用の保存先を覚えさせない
                });
                log.Add($"rows={_rows.Count} inLib={_rows.Count(r => r.File.Path.StartsWith(lib, StringComparison.OrdinalIgnoreCase))} libs={string.Join(";", Settings.LibraryFolders)} status={StatusText.Text}");
                File.WriteAllText(path + ".rip.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--search-bench") && _rows.Count > 0)
        {
            // 検索欄に 1 文字ずつ入力したときの、表示が落ち着くまでの時間を測る (検証用)
            try
            {
                var log = new List<string> { $"rows={_rows.Count}" };
                async Task<double> Idle()
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    return sw.Elapsed.TotalMilliseconds;
                }
                foreach (var q in new[] { "nujabes", "宇多田", "love" })
                {
                    var total = System.Diagnostics.Stopwatch.StartNew();
                    var keys = new List<string>();
                    for (var i = 1; i <= q.Length; i++)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        SearchBox.Text = q[..i];
                        var input = sw.Elapsed.TotalMilliseconds; // 入力 (TextChanged) が返るまで = 文字入力の重さ
                        await Idle();
                        keys.Add($"{q[..i]}:{input:F0}/{sw.Elapsed.TotalMilliseconds:F0}ms");
                        await Task.Delay(40); // 速めのタイピング
                    }
                    var last = System.Diagnostics.Stopwatch.StartNew(); // 入力が止まってから結果が出るまで
                    for (var i = 0; i < 400 && _search != q; i++) await Task.Delay(5);
                    await Idle();
                    if (q == "nujabes") { await Task.Delay(1500); RenderToPng(this, Path.ChangeExtension(path, null) + "-nujabes.png"); } // 縮小画像が裏で読み込まれて表示されるか
                    log.Add($"'{q}' view={_view.Count} 最後の入力から結果まで={last.Elapsed.TotalMilliseconds:F0}ms total={total.Elapsed.TotalMilliseconds:F0}ms  keys(入力/落ち着くまで)=[{string.Join(", ", keys)}]");
                    var sw2 = System.Diagnostics.Stopwatch.StartNew();
                    SearchBox.Text = "";
                    for (var i = 0; i < 400 && _search != ""; i++) await Task.Delay(5);
                    await Idle();
                    log.Add($"  clear: {sw2.Elapsed.TotalMilliseconds:F0}ms view={_view.Count}");
                }
                // 内訳: 並べ替えあり/なしの Refresh、件数の更新
                var t = System.Diagnostics.Stopwatch.StartNew(); _view.Refresh(); log.Add($"refresh(sorted)={t.Elapsed.TotalMilliseconds:F0}ms");
                t.Restart(); UpdateCounts(); log.Add($"updateCounts={t.Elapsed.TotalMilliseconds:F0}ms");
                t.Restart(); _ = _rows.Count(_nodeFilter); log.Add($"nodeFilter={t.Elapsed.TotalMilliseconds:F0}ms");
                var saved = _view.SortDescriptions.ToList(); var saved2 = _view.CustomSort;
                t.Restart(); _view.SortDescriptions.Clear(); log.Add($"refresh(unsorted)={t.Elapsed.TotalMilliseconds:F0}ms");
                using (_view.DeferRefresh()) { if (saved2 != null) _view.CustomSort = saved2; foreach (var s in saved) _view.SortDescriptions.Add(s); }
                await Idle();
                RenderToPng(this, path);
                File.WriteAllText(path + ".search.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--bulk-edit") && _rows.Count > 0)
        {
            // ツリーの複数選択 → ジャンル名をまとめる → アーティスト名の変更 → 表の選択でアルバムを変更 → 元に戻す、を確かめる (検証用)
            try
            {
                var log = new List<string>();
                string Dump() => string.Join("\n", _rows.OrderBy(r => r.FileName).Select(r => $"  {r.FileName}: {r.Genre} | {r.Artist} | {r.AlbumArtist} | {r.Album} | sort={r.Get(TagField.ArtistSort)}{(r.IsDirty ? " *" : "")}"));
                log.Add("before:\n" + Dump());
                Settings.TreeMode = "Genre"; TreeModeBox.SelectedIndex = 0; RebuildTree();
                var genres = Flatten(TreeRoots).Where(n => n.Field == TagField.Genre && n.Key.Contains("/g:")).Take(2).ToList();
                SelectTreeKeys(genres.Select(n => n.Key).ToList());
                log.Add($"multi={string.Join(", ", SelectedNodes().Select(n => n.Name))} view={_view.Count} status={StatusText.Text}");
                RenderToPng(this, Path.ChangeExtension(path, null) + "-multi.png");
                await BulkEditAsync(fromTree: true, async w =>
                {
                    await Task.Delay(800);
                    w.SetField(TagField.Genre, "Merged Genre");
                    await Task.Delay(300);
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-bulk-genre.png");
                    w.Accept();
                });
                log.Add($"after genre: node={_nodeKey} multi={_multiKeys.Count} view={_view.Count} status={StatusText.Text}\n" + Dump());

                Settings.TreeMode = "Artist"; TreeModeBox.SelectedIndex = 1; RebuildTree();
                var artists = Flatten(TreeRoots).Where(n => n.Field == TagField.Artist && !n.IsPlaceholder).Take(2).ToList();
                SelectTreeKeys(artists.Select(n => n.Key).ToList());
                await BulkEditAsync(fromTree: true, async w =>
                {
                    await Task.Delay(800);
                    w.SetArtistRename("Renamed Artist");
                    await Task.Delay(300);
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-bulk-artist.png");
                    w.Accept();
                });
                log.Add($"after artist ({string.Join(", ", artists.Select(a => a.Name))}): node={_nodeKey} view={_view.Count} status={StatusText.Text}\n" + Dump());
                RenderToPng(this, Path.ChangeExtension(path, null) + "-after.png");

                TrackGrid.SelectedCells.Clear();
                foreach (var r in _view.Cast<TrackRow>().Take(2)) TrackGrid.SelectedCells.Add(new System.Windows.Controls.DataGridCellInfo(r, TrackGrid.Columns[4]));
                await BulkEditAsync(fromTree: false, async w => { await Task.Delay(500); w.SetField(TagField.Album, "Bulk Album"); w.Accept(); });
                log.Add($"after grid album: status={StatusText.Text}\n" + Dump());
                Undo_Click(this, new()); Undo_Click(this, new()); Undo_Click(this, new());
                RebuildTree();
                log.Add($"after undo x3: status={StatusText.Text}\n" + Dump());
                File.WriteAllText(path + ".bulk.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--genre-unify") && _rows.Count > 0)
        {
            // アーティストごとのジャンル統一 (国・地域のジャンルも) → 保存して仕訳 → 結果を記録 (検証用。テスト用のコピーで実行すること)
            try
            {
                var log = new List<string>();
                var quick = QuickGenreGroups(_rows.Where(r => r.ReadError == null).ToList());
                log.Add($"quick groups={quick.Count}: {string.Join(", ", quick.Take(10).Select(g => $"{g.Artist}→{g.Suggested}"))}");
                var changed = await UnifyArtistGenresAsync(fromTree: false, drive: async w =>
                {
                    await Task.Delay(800);
                    await w.LookupDone;
                    await Task.Delay(500);
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-unify.png");
                    foreach (var i in w.Items)
                        log.Add($"  [{(i.Include ? "x" : " ")}] {i.Artist} ({i.CountryName}) : {i.Current} → {i.Target} ({i.ChangeCount} 曲) {i.Note}");
                    w.AfterBox.SelectedIndex = 2;
                    w.Accept();
                });
                log.Add($"changed={changed.Count} status={StatusText.Text}");
                log.AddRange(_rows.OrderBy(r => r.File.Path).Select(r => $"  {r.Genre} | {LibraryTree.ArtistOf(r)} | {r.Album} | {r.File.Path}"));
                File.WriteAllText(path + ".unify.txt", string.Join("\n", log));
                RenderToPng(this, path);
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--dup-perf"))
        {
            // 重複ウィンドウの速さを測る (検証用。存在しないパスの架空の曲 2 万曲 = 1 万組)
            try
            {
                var log = new LogList(path + ".perf.txt");
                var songs = new List<DupSong>();
                for (var g = 0; g < 10000; g++)
                    for (var k = 0; k < 2; k++)
                        songs.Add(new DupSong(Path.GetTempPath() + $@"ts-perf-none\Artist {g % 500}\Album {g}\{g:00000} Song{(k == 1 ? " (2)" : "")}.mp3", $"Song {g}", $"Artist {g % 500}", $"Album {g}",
                            TimeSpan.FromSeconds(180 + g % 120), 320 - k * 64, "MP3", false, 8));
                async Task Idle() => await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var w = new DuplicateWindow(songs, Settings, "性能テスト") { Owner = this };
                var shown = OpenToolAsync(w);
                await Task.Delay(100);
                log.Add($"opened: {sw.ElapsedMilliseconds} ms");
                await w.SearchDone;
                log.Add($"search done: {sw.ElapsedMilliseconds} ms");
                await Idle();
                log.Add($"open+search+show: {sw.ElapsedMilliseconds} ms  items={w.Items.Count}");
                async Task Measure(string name, Action a) { sw.Restart(); a(); await Idle(); log.Add($"{name}: {sw.ElapsedMilliseconds} ms  status={w.StatusText.Text}"); }
                await Measure("select none", w.SelectNoneForTest);
                await Measure("select suggested", w.SelectSuggestedForTest);
                await Measure("toggle 1 item", () => w.Items[1].Include = !w.Items[1].Include);
                await Measure("filter 'Artist 12'", () => w.FilterBox.Text = "Artist 12");
                await Task.Delay(400); await Idle();
                await Measure("filter clear", () => w.FilterBox.Text = "");
                await Task.Delay(400); await Idle();
                sw.Restart();
                for (var s = 0; s < 20; s++) { w.ScrollForTest(s * 500); await Idle(); }
                log.Add($"scroll 20 pages: {sw.ElapsedMilliseconds} ms");
                RenderToPng(w, Path.ChangeExtension(path, null) + "-perf.png");
                w.Close(); await shown;
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--duplicates") && _rows.Count > 0)
        {
            // 重複を探す → おすすめのまま「_未整理\重複」へ移す → 結果を記録 (検証用。テスト用のコピーで実行すること)
            try
            {
                var log = new List<string>();
                await FindDuplicatesAsync(fromTree: false, drive: async w =>
                {
                    await Task.Delay(800);
                    await w.SearchDone;
                    await Task.Delay(500);
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-dups.png");
                    log.Add(w.IntroText.Text);
                    foreach (var i in w.Items)
                        log.Add($"  #{i.GroupNo} [{(i.Include ? "x" : " ")}] {i.Mark} | {i.Title} | {i.Artist} | {i.Album} | {i.Quality} | {i.Length} | {i.Reason} | {i.Path}");
                    w.ActionBox.SelectedIndex = Environment.GetCommandLineArgs().Contains("--dup-recycle") ? 1 : 0;
                    w.Accept();
                });
                log.Add($"status={StatusText.Text}");
                log.AddRange(_rows.OrderBy(r => r.File.Path).Select(r => $"  {r.File.Path}"));
                File.WriteAllText(path + ".dups.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--grid-drag") && _rows.Count >= 4)
        {
            // 表からのドラッグ (検証用。テスト用のコピーで実行すること): 選択中のセルを押しても選択が保たれる / 離すとそのセルだけ選ぶ /
            // 渡すファイル / 移動された曲は一覧から外れる
            try
            {
                var log = new List<string>();
                async Task Idle() => await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var titleCol = TrackGrid.Columns.First(c => c.SortMemberPath == "Title");
                var items = _view.Cast<TrackRow>().Take(3).ToList();
                TrackGrid.UnselectAllCells();
                foreach (var r in items) TrackGrid.SelectedCells.Add(new System.Windows.Controls.DataGridCellInfo(r, titleCol));
                await Idle();
                System.Windows.Controls.DataGridCell? CellOf(TrackRow r)
                {
                    TrackGrid.ScrollIntoView(r, titleCol);
                    var row = (System.Windows.Controls.DataGridRow?)TrackGrid.ItemContainerGenerator.ContainerFromItem(r);
                    return row == null ? null : titleCol.GetCellContent(row)?.Parent as System.Windows.Controls.DataGridCell;
                }
                void Press(UIElement target, RoutedEvent ev)
                {
                    var a = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = ev, Source = target };
                    target.RaiseEvent(a);
                }
                var cell = CellOf(items[1])!;
                var text = System.Windows.Media.VisualTreeHelper.GetChildrenCount(cell) > 0 ? FindChild<TextBlock>(cell) as UIElement ?? cell : cell;
                Press(text, Mouse.PreviewMouseDownEvent);
                await Idle();
                log.Add($"押した後: 選択 {TrackGrid.SelectedCells.Count} セル / ドラッグ待ち={_gridDragStart != null}");
                SkipDoDragDropForTest = true; DragRowsOut(SelectedRows()); // 実際のドラッグ (OLE) はマウス操作が要るので、渡すデータまで
                var files = (string[]?)LastDragData?.GetData(DataFormats.FileDrop) ?? [];
                log.Add($"渡すファイル {files.Length}: " + string.Join(" | ", files.Select(Path.GetFileName)));
                log.Add($"取りやめ後: 一覧 {_rows.Count} 曲 status={StatusText.Text}");
                _gridDragStart = new Point(0, 0); _gridDragCell = cell; // 押したまま動かさずに離した
                Press(text, Mouse.PreviewMouseUpEvent);
                await Idle();
                log.Add($"離した後: 選択 {TrackGrid.SelectedCells.Count} セル ({string.Join(",", SelectedRows().Select(r => r.Title))})");
                // 移動されたとき (エクスプローラーで別のフォルダへ) → 一覧から外れる
                var moved = items[0];
                var dest = Path.Combine(Path.GetTempPath(), "ts-drag-dest");
                Directory.CreateDirectory(dest);
                File.Move(moved.File.Path, Path.Combine(dest, Path.GetFileName(moved.File.Path)), true);
                var before = _rows.Count;
                AfterTreeDrop("選んだ曲 ", items, items.Select(r => r.File.Path).ToList(), DragDropEffects.Move, 0);
                log.Add($"移動後: 一覧 {before} → {_rows.Count} 曲 status={StatusText.Text}");
                RenderToPng(this, Path.ChangeExtension(path, null) + "-drag.png");
                File.WriteAllText(path + ".drag.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--art-batch") && _rows.Count > 0)
        {
            // アートワークをまとめて探す → 候補を探す → チェックしたものを設定して保存 (検証用。テスト用のコピーで実行すること)
            try
            {
                var log = new List<string>();
                // 表の「画像」の列で並べ替え (アートワークなしが先)
                var col = TrackGrid.Columns.First(c => c.SortMemberPath == nameof(TrackRow.ArtworkSortKey));
                col.SortDirection = null;
                Grid_Sorting(TrackGrid, new System.Windows.Controls.DataGridSortingEventArgs(col));
                log.Add("grid sort: " + string.Join("  ", _view.Cast<TrackRow>().Select(r => $"{r.ArtworkSortKey}:{r.Album}").Take(40)));
                await FindMissingArtworkAsync(fromTree: false, drive: async w =>
                {
                    await Task.Delay(800);
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-art1.png");
                    void Dump(string title)
                    {
                        log.Add($"== {title}: shown={w.ShownItems.Count} status={w.StatusText.Text}");
                        foreach (var i in w.ShownItems)
                            log.Add($"  [{(i.Include ? "x" : " ")}] {i.State} | {i.Album} | {i.Artist} | {i.Songs} | {i.CurrentInfo} | {i.PickInfo}");
                    }
                    Dump("初期");
                    for (var k = 1; k <= 4; k++) { w.SetShowForTest(k); await Task.Delay(200); Dump($"表示 {k}"); }
                    w.SetShowForTest(0);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    await w.SearchShownForTest(12);
                    log.Add($"search: {sw.ElapsedMilliseconds} ms");
                    await Task.Delay(500);
                    Dump("検索後");
                    RenderToPng(w, Path.ChangeExtension(path, null) + "-art2.png");
                    w.AfterBox.SelectedIndex = 1;
                    await w.AcceptAsync();
                });
                for (var i = 0; i < 100 && _rows.Any(r => r.IsDirty); i++) await Task.Delay(200);
                log.Add($"status={StatusText.Text}");
                log.AddRange(_rows.OrderBy(r => r.File.Path).Select(r => $"  {r.ArtworkSummary} dirty={r.IsDirty} | {r.File.Path}"));
                File.WriteAllText(path + ".art.txt", string.Join("\n", log));
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--leftovers"))
        {
            // 「音源の無いフォルダを『_未整理』へまとめる」を確認なしで実行 (検証用)
            try
            {
                await GatherLeftoverFoldersAsync(confirm: false);
                File.WriteAllText(path + ".leftovers.txt", $"status={StatusText.Text}\njournal={Settings.LastJournal}");
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        if (Environment.GetCommandLineArgs().Contains("--sort-all") && _rows.Count > 0)
        {
            // 「ライブラリ全体を仕訳」を確認なしで実行 (検証用)
            try
            {
                var before = StatusText.Text;
                await SaveAndSortAsync(_rows.Where(r => Settings.LibraryRootOf(r.File.Path) != null).ToList(), tidyRoot: true);
                File.WriteAllText(path + ".sort.txt", $"loaded={before}\nstatus={StatusText.Text}\n" +
                    string.Join("\n", _rows.Select(r => $"{r.Artist} | {r.Title} | {r.File.Path}")));
                RenderToPng(this, path);
            }
            catch (Exception ex) { File.WriteAllText(path + ".err.txt", ex.ToString()); }
        }
        foreach (var r in _rows) r.Revert(); // 終了確認を出さない
        Application.Current.Shutdown();
    }

    private static void RenderToPng(Window win, string path)
    {
        win.UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(win);
        var content = (FrameworkElement)win.Content;
        var (ActualWidth, ActualHeight) = (win.ActualWidth, win.ActualHeight);
        var w = (int)(ActualWidth * dpi.DpiScaleX); var h = (int)(ActualHeight * dpi.DpiScaleY);
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((System.Windows.Media.Brush)win.FindResource("ApplicationBackgroundBrush"), null, new Rect(0, 0, ActualWidth, ActualHeight));
            var m = content.Margin;
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(content), null, new Rect(m.Left, m.Top, content.ActualWidth, content.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    internal void ApplySettingsToCore()
    {
        TrackRow.Policy = Settings.ArtworkPolicy;
        GenreTaxonomy.Overrides = Settings.GenreOverrides;
        Gnudb.HelloUser = string.IsNullOrWhiteSpace(Settings.GnudbUser) ? "user" : Settings.GnudbUser.Trim();
    }

    // ================= 読み込み =================

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "音源が入っているフォルダ・ドライブを選択 (ライブラリとして登録され、次回起動時も表示されます)", Multiselect = true };
        if (_root != null) dlg.InitialDirectory = _root;
        if (dlg.ShowDialog(this) == true) await LoadAsync(dlg.FolderNames, append: false);
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "ライブラリに追加するフォルダ・ドライブを選択", Multiselect = true };
        if (dlg.ShowDialog(this) == true) await LoadAsync(dlg.FolderNames, append: true);
    }

    private void BuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var f in Settings.RecentFolders.Where(Directory.Exists))
        {
            var mi = new MenuItem { Header = f.Replace("_", "__") };
            mi.Click += async (_, _) => await LoadAsync([f], append: false);
            RecentMenu.Items.Add(mi);
        }
        if (RecentMenu.Items.Count == 0) RecentMenu.Items.Add(new MenuItem { Header = "(最近使ったフォルダはありません)", IsEnabled = false });
        OpenButton.ContextMenuOpening -= OpenButton_ContextMenuOpening;
        OpenButton.ContextMenuOpening += OpenButton_ContextMenuOpening;
    }

    private void OpenButton_ContextMenuOpening(object sender, ContextMenuEventArgs e) => BuildRecentMenu();

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Handled || _treeDragging || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return; // 左のツリーから自分自身へのドロップは無視
        var append = _rows.Count > 0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (_rows.Count > 0 && !append)
        {
            var r = MessageBox.Show(this, "今の一覧に追加しますか？\n\n「はい」= 追加、「いいえ」= 入れ替え", "TuneShelf", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            append = r == MessageBoxResult.Yes;
        }
        await LoadAsync(paths, append);
    }

    // ================= ライブラリ (登録したフォルダ・ドライブ) =================

    /// <summary>登録したフォルダをすべて読み込む。rescan=true ならキャッシュを使わずにファイルから読み直す。</summary>
    internal async Task LoadLibraryAsync(bool rescan)
    {
        var present = Settings.LibraryFolders.Where(Directory.Exists).ToList();
        var missing = Settings.LibraryFolders.Count - present.Count;
        if (present.Count == 0)
        {
            SetStatus(missing > 0 ? $"登録したフォルダ {missing} 件が見つかりません (ドライブが接続されていない可能性があります)" : "登録したフォルダはありません");
            return;
        }
        await LoadAsync(present, append: false, register: false, rescan: rescan);
        if (missing > 0) SetStatus(StatusText.Text + $" — 見つからない登録フォルダ {missing} 件 (未接続のドライブ?)");
    }

    private void UpdateLibraryText()
    {
        var n = Settings.LibraryFolders.Count;
        LibraryText.Text = n > 0 ? $"ライブラリ ({n})" : "ライブラリ";
    }

    private void LibraryButton_Click(object sender, RoutedEventArgs e)
    {
        BuildLibraryMenu();
        LibraryMenu.PlacementTarget = LibraryButton;
        LibraryMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        LibraryMenu.IsOpen = true;
    }

    private void BuildLibraryMenu()
    {
        LibraryMenu.Items.Clear();
        if (Settings.LibraryFolders.Count == 0)
            LibraryMenu.Items.Add(new MenuItem { Header = "(登録したフォルダはありません。「フォルダを開く」「追加」で登録されます)", IsEnabled = false });
        foreach (var f in Settings.LibraryFolders.ToList())
        {
            var exists = Directory.Exists(f);
            var count = _rows.Count(r => AppSettings.IsUnder(r.File.Path, f));
            var mi = new MenuItem { Header = f.Replace("_", "__") + (exists ? $"  ({count} 曲)" : "  (見つかりません)") };
            var reveal = new MenuItem { Header = "エクスプローラーで開く", IsEnabled = exists };
            reveal.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", $"\"{f}\"");
            var remove = new MenuItem { Header = "登録を解除 (ファイルは消しません)" };
            remove.Click += (_, _) => RemoveLibraryFolder(f);
            mi.Items.Add(reveal); mi.Items.Add(remove);
            LibraryMenu.Items.Add(mi);
        }
        LibraryMenu.Items.Add(new Separator());
        var add = new MenuItem { Header = "フォルダ・ドライブを登録..." };
        add.Click += (_, _) => AddFolder_Click(this, new());
        LibraryMenu.Items.Add(add);
        var reload = new MenuItem { Header = "読み直す (変更のあったファイルだけ)", IsEnabled = Settings.LibraryFolders.Count > 0 };
        reload.Click += async (_, _) => await LoadLibraryAsync(rescan: false);
        LibraryMenu.Items.Add(reload);
        var rescan = new MenuItem { Header = "すべてのファイルを読み直す (キャッシュを使わない)", IsEnabled = Settings.LibraryFolders.Count > 0 };
        rescan.Click += async (_, _) => await LoadLibraryAsync(rescan: true);
        LibraryMenu.Items.Add(rescan);
        var genres = new MenuItem { Header = "ジャンルの分類 (親ジャンル・ネットの情報)...", IsEnabled = _rows.Count > 0 };
        genres.Click += (_, _) => OpenGenreMap();
        LibraryMenu.Items.Add(new Separator());
        var sortAll = new MenuItem { Header = "ライブラリ全体を仕訳 (親ジャンル\\サブジャンル\\アーティスト\\アルバム)...", IsEnabled = _rows.Count > 0 && Settings.LibraryFolders.Count > 0 };
        sortAll.Click += async (_, _) => await SortWholeLibraryAsync();
        LibraryMenu.Items.Add(sortAll);
        var unify = new MenuItem { Header = "アーティストごとにジャンルをそろえる (J-Pop / British Pop など国別も)...", IsEnabled = _rows.Count > 0,
            ToolTip = "同じアーティストなのにアルバムごとにジャンルが分かれている (仕訳でフォルダが散らばる) ものを 1 つのジャンルにそろえる。\n国が分かるアーティストは Pop → J-Pop のように付け替えることもできる" };
        unify.Click += (_, _) => _ = UnifyArtistGenresAsync(fromTree: false);
        LibraryMenu.Items.Add(unify);
        var dups = new MenuItem { Header = "重複を探す (同じ音声・同じ曲)...", IsEnabled = _rows.Count > 1,
            ToolTip = "音声データがまったく同じファイルや、曲名・アーティスト・長さが同じ曲 (MP3 と FLAC の両方など) を探し、\n余分なファイルを「_未整理\\重複」かごみ箱へ移す" };
        dups.Click += (_, _) => _ = FindDuplicatesAsync(fromTree: false);
        LibraryMenu.Items.Add(dups);
        var arts = new MenuItem { Header = "アートワークのないアルバムを探す (ネットでまとめて)...", IsEnabled = _rows.Count > 0,
            ToolTip = "アートワークのない曲があるアルバムを一覧にして、iTunes・Deezer・Cover Art Archive・Wikipedia・VGMdb・本の表紙から\nまとめて画像を探して設定する (アートワークのあるアルバムも表示できる)" };
        arts.Click += (_, _) => _ = FindMissingArtworkAsync(fromTree: false);
        LibraryMenu.Items.Add(arts);
        var recover = new MenuItem { Header = "タグの復旧 (音声指紋・曲の長さ・重複の検出)...", IsEnabled = _rows.Count > 0, ToolTip = "整理に失敗して同名ファイルが大量にできた・タグが壊れたときに、音声から本当のタグを調べて直す (表示中の曲、または選択した曲)" };
        recover.Click += (_, _) => _ = RecoverTagsAsync(confirm: true);
        LibraryMenu.Items.Add(recover);
        var rename = new MenuItem { Header = "ファイル名の復旧 (タグから付け直す)...", IsEnabled = _rows.Count > 0, ToolTip = "同じ名前・(2) 付き・track01 などになったファイル名を、タグ (曲名・番号) から付け直す。フォルダはそのまま" };
        rename.Click += (_, _) => _ = RenameFromTagsAsync();
        LibraryMenu.Items.Add(rename);
        var leftovers = new MenuItem { Header = "残ったファイル・タグの無い曲を種類別 (Zip・Jpg・Mp3 …) にまとめる...", IsEnabled = Settings.LibraryFolders.Any(Directory.Exists) };
        leftovers.Click += async (_, _) => await GatherLeftoverFoldersAsync(confirm: true);
        LibraryMenu.Items.Add(leftovers);
        LibraryMenu.Items.Add(genres);
        var startup = new MenuItem { Header = "起動時にライブラリを読み込む", IsCheckable = true, IsChecked = Settings.LoadLibraryOnStartup };
        startup.Click += (_, _) => { Settings.LoadLibraryOnStartup = startup.IsChecked; Settings.Save(); };
        LibraryMenu.Items.Add(startup);
    }

    /// <summary>登録したフォルダの全曲を、親ジャンル\サブジャンル\アーティスト\アルバムに仕訳し直し、分けられないものは「_未整理」へまとめる。</summary>
    internal async Task SortWholeLibraryAsync()
    {
        CommitEdit();
        var rows = _rows.Where(r => Settings.LibraryRootOf(r.File.Path) != null).ToList();
        if (rows.Count == 0) { MessageBox.Show(this, "登録したフォルダの曲がありません。", "ライブラリ全体を仕訳"); return; }
        var dirty = _rows.Count(r => r.IsDirty);
        var repaired = _rows.Count(r => r.EncodingRepaired && r.IsDirty);
        var msg = $"登録したフォルダの {rows.Count} 曲を、タグを元に「親ジャンル\\サブジャンル\\アーティスト\\アルバム」へ仕訳し直します (実際のファイルを移動します)。\n\n" +
                  (dirty > 0 ? $"・未保存の変更がある {dirty} 曲は先に保存します" + (repaired > 0 ? $" (文字化けを直した {repaired} 曲を含む)" : "") + "。\n" : "") +
                  $"・タグが無い曲・読めない曲と、Zip や Jpg など音源以外だけが残ったフォルダの中身は、「{Organizer.UnsortedFolder}」の中に種類別のフォルダ (Mp3・Wav・Zip・Jpg …) を作ってまとめます。\n" +
                  "・元のフォルダ・空になったフォルダは削除します。\n\n" +
                  "「整頓」→「前回の整頓を元に戻す」で取り消せます。実行しますか？";
        if (MessageBox.Show(this, msg, "ライブラリ全体を仕訳", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        // ジャンルが分かれたアーティストがいれば、フォルダが散らばらないよう先にそろえるか聞く
        var split = QuickGenreGroups(rows.Where(r => r.ReadError == null).ToList());
        if (split.Count > 0)
        {
            var ask = $"同じアーティストなのにジャンルが分かれている (またはJ-Pop などに付け替えられる) アーティストが {split.Count} 組あります" +
                      $" ({string.Join("、", split.Take(5).Select(g => g.Artist))}{(split.Count > 5 ? " …" : "")})。\n" +
                      "このまま仕訳すると、同じアーティストの曲がいくつものジャンルフォルダに分かれます。\n\n" +
                      "先にジャンルをそろえますか？ (「いいえ」でそのまま仕訳します)";
            var r = MessageBox.Show(this, ask, "ライブラリ全体を仕訳", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes)
            {
                var gen = _rowsGen;
                await UnifyArtistGenresAsync(fromTree: false, sortAfter: false);
                if (RowsReloadedSince(gen)) return;
            }
        }
        await SaveAndSortAsync(rows, tidyRoot: true);
    }

    /// <summary>
    /// 仕訳しきれずに残ったファイル (音源以外だけが残ったフォルダの中身・タグの無い曲) を、登録フォルダごとに
    /// 「_未整理\Zip」「_未整理\Jpg」「_未整理\Mp3」… のように種類別のフォルダへまとめる。元のフォルダは空になって削除される。
    /// 整頓の記録に残るので「前回の整頓を元に戻す」で戻せる。
    /// </summary>
    /// <param name="confirm">確認画面を出す (false は検証用: 両方のチェックがオンの状態で実行)。</param>
    internal async Task GatherLeftoverFoldersAsync(bool confirm)
    {
        CommitEdit();
        var roots = Settings.LibraryFolders.Where(Directory.Exists).ToList();
        if (roots.Count == 0) { MessageBox.Show(this, "登録したフォルダがありません。", "残ったファイルを種類別にまとめる"); return; }
        if (_rows.Any(r => r.IsDirty) && confirm &&
            MessageBox.Show(this, "タグの有無は保存済みのタグで判断します。未保存の変更を先に保存しますか？", "残ったファイルを種類別にまとめる", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes &&
            !await SaveAsync()) return;

        var untagged = UntaggedAudioPaths();
        // ライブラリ直下に置かれた、タグのある曲 (親ジャンルへ仕訳する)
        var rootSongs = _rows.Where(r => r.ReadError == null && !untagged.Contains(r.File.Path) &&
                                         roots.Any(root => string.Equals(Path.GetDirectoryName(r.File.Path)?.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                             .ToList();
        List<(string Root, List<PlanItem> Items)> plans;
        int folderCount;
        var sortRoot = rootSongs.Count > 0;
        if (confirm)
        {
            var gen = _rowsGen;
            var w = new GatherWindow(roots, untagged, rootSongs.Count) { Owner = this };
            if (!await OpenToolAsync(w) || w.Result == null || RowsReloadedSince(gen)) return;
            plans = w.Result; folderCount = w.FolderCount; sortRoot = w.SortRootSongs;
        }
        else
        {
            var gp = await Task.Run(() => roots.Select(r => (r, Organizer.PlanGatherByType(r, untagged))).ToList());
            plans = gp.Where(x => x.Item2.Items.Count > 0).Select(x => (x.r, x.Item2.Items)).ToList();
            folderCount = gp.Sum(x => x.Item2.Folders.Count);
        }
        string? sortJournal = null;
        if (sortRoot)
        {
            var prev = Settings.LastJournal;
            await SaveAndSortAsync(rootSongs); // ライブラリ直下のタグのある曲を「親ジャンル\サブジャンル\アーティスト\アルバム」へ
            if (Settings.LastJournal != prev) sortJournal = Settings.LastJournal; // 種類別にまとめた分と一緒に元に戻せるように
        }
        if (plans.Count == 0) return;

        using var hold = HoldPlayer(); // 再生中の曲を移すことがあるので、いったん手放す
        int done = 0, failed = 0, removedDirs = 0; var errors = new List<string>(); string? journal = sortJournal;
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await RunBusyAsync($"「{Organizer.UnsortedFolder}」へ種類別にまとめています", async (ct, progress) =>
        {
            foreach (var p in plans)
            {
                var o = new OrganizeOptions { DestinationRoot = p.Root, SourceRoot = p.Root, Mode = OrganizeMode.Move, RemoveEmptyFolders = true };
                var prog = new Progress<(int Done, int Total, string Current)>(x => progress.Report((x.Done, x.Total, $"移動中 {x.Done} / {x.Total}  {Path.GetFileName(x.Current)}")));
                var (res, removed) = await Task.Run(() => (Organizer.Execute(p.Items, o, AppSettings.JournalDir, prog, ct), Organizer.RemoveEmptyFolders(p.Root)));
                done += res.Done; failed += res.Failed; errors.AddRange(res.Errors); removedDirs += removed;
                foreach (var it in p.Items.Where(i => i.Done)) moved[it.Source] = it.Target;
                journal = Organizer.CombineJournals(journal, res.JournalPath);
            }
        });
        foreach (var row in _rows) if (moved.TryGetValue(row.File.Path, out var np)) row.Moved(np); // タグの無い曲の場所を更新
        if (journal != null) { Settings.LastJournal = journal; Settings.Save(); }
        _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
        RebuildTree();
        var songs = moved.Keys.Count(TagIO.IsAudio);
        SetStatus((sortRoot ? $"ライブラリ直下の曲 {rootSongs.Count} 曲を親ジャンルへ仕訳し、" : "") +
                  $"ファイル {done} 個を「{Organizer.UnsortedFolder}」の種類別のフォルダへまとめました" +
                  (folderCount > 0 ? $" (整理したフォルダ {folderCount} 件" + (songs > 0 ? $"、タグの無い曲 {songs} 曲" : "") + ")" : songs > 0 ? $" (タグの無い曲 {songs} 曲)" : "") +
                  (removedDirs > 0 ? $"、空のフォルダ {removedDirs} 件を削除" : "") + (failed > 0 ? $"、失敗 {failed}" : "") +
                  " — 「整頓」→「前回の整頓を元に戻す」で取り消せます");
        if (failed > 0) MessageBox.Show(this, string.Join("\n", errors.Take(20)), "残ったファイルを種類別にまとめる — 移動できなかったファイル", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    internal async void OpenGenreMap(bool lookupNow = false)
    {
        var w = new GenreMapWindow(_rows.Select(r => r.Genre).ToList(), Settings) { Owner = this };
        if (lookupNow) w.Loaded += (_, _) => w.LookupButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await OpenToolAsync(w);
        RebuildTree();
    }

    private void RemoveLibraryFolder(string folder)
    {
        var inFolder = _rows.Where(r => AppSettings.IsUnder(r.File.Path, folder)).ToList();
        if (inFolder.Any(r => r.IsDirty) &&
            MessageBox.Show(this, "このフォルダの曲に未保存の変更があります。登録を解除して一覧から外しますか？ (変更は失われます)", "ライブラリ", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        Settings.LibraryFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        Settings.Save();
        foreach (var r in inFolder) _rows.Remove(r);
        if (inFolder.Count > 0) _undo.Clear();
        if (_root != null && AppSettings.IsUnder(_root, folder)) _root = Settings.LibraryFolders.FirstOrDefault();
        Title = _root != null ? $"{AppTitle} — {_root}" : AppTitle;
        RebuildTree(); UpdateCounts(); UpdateLibraryText();
        SetStatus($"登録を解除しました: {folder} ({inFolder.Count} 曲を一覧から外しました。ファイルは削除していません)");
    }

    /// <param name="register">開いたフォルダをライブラリに登録する (次回起動時も表示)。</param>
    /// <param name="rescan">キャッシュを使わずにすべてのファイルを読み直す。</param>
    internal async Task LoadAsync(IEnumerable<string> paths, bool append, bool register = true, bool rescan = false)
    {
        var list = paths.ToList();
        if (list.Count == 0) return;
        if (!append && !await ConfirmDiscardAsync()) return;

        var folders = list.Where(Directory.Exists).Select(f => Path.GetFullPath(f)).ToList();
        if (folders.Count > 0)
        {
            if (register)
            {
                // 「フォルダを開く」はライブラリを入れ替え、「追加」は登録を増やす
                if (!append) Settings.LibraryFolders.Clear();
                foreach (var f in folders) Settings.AddLibraryFolder(f);
                foreach (var f in folders) Settings.AddRecent(f);
                Settings.Save();
            }
            if (!append || _root == null) _root = folders[0];
        }
        else _root ??= Path.GetDirectoryName(list[0]);

        var existing = append ? new HashSet<string>(_rows.Select(r => r.File.Path), StringComparer.OrdinalIgnoreCase) : [];
        var results = new ConcurrentBag<TrackFile>();
        var cached = 0;
        var ok = await RunBusyAsync("読み込み中", async (ct, progress) =>
        {
            var files = await Task.Run(() =>
            {
                var l = new List<string>();
                foreach (var p in list)
                {
                    if (Directory.Exists(p))
                    {
                        var found = TagIO.EnumerateAudio(p).ToList();
                        LibraryCache.PruneUnder(p, new HashSet<string>(found, StringComparer.OrdinalIgnoreCase)); // 消えたファイルの記録を掃除
                        l.AddRange(found);
                    }
                    else if (File.Exists(p) && TagIO.IsAudio(p)) l.Add(p);
                }
                return l.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !existing.Contains(f)).ToList();
            }, ct);
            var done = 0;
            await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, (f, _) =>
            {
                // サイズと更新日時が前回と同じならキャッシュから (タグを読み直さない)
                TrackFile? tf = null;
                if (!rescan)
                {
                    try { var fi = new FileInfo(f); tf = LibraryCache.TryGet(f, fi.Length, fi.LastWriteTimeUtc); } catch { }
                }
                if (tf != null) Interlocked.Increment(ref cached);
                else { tf = TagIO.Read(f); LibraryCache.Put(tf); }
                results.Add(tf);
                var n = Interlocked.Increment(ref done);
                if (n % 50 == 0 || n == files.Count) progress.Report((n, files.Count, $"読み込み中 {n} / {files.Count}  {Path.GetFileName(f)}"));
                return ValueTask.CompletedTask;
            });
        });
        _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
        UpdateLibraryText();

        var newRows = results.OrderBy(r => r.Path, NaturalComparer.Instance).Select(f => new TrackRow(f)).ToList();
        var all = append ? _rows.Concat(newRows).ToList() : newRows;
        SetRows(all);
        if (!append) _undo.Clear();
        foreach (var g in newRows.Select(r => r.Genre).Where(g => g != "" && !GenreSuggestions.Contains(g)).Distinct()) GenreSuggestions.Add(g);

        var errors = newRows.Count(r => r.ReadError != null);
        var repaired = newRows.Count(r => r.EncodingRepaired);
        SetStatus((ok ? "" : "中止しました。") + $"{newRows.Count} 曲を読み込みました" +
                  (cached > 0 ? $" (うち {cached} 曲は前回の記録から、{newRows.Count - cached} 曲をファイルから読み込み)" : "") + (errors > 0 ? $" (読めないファイル {errors} 件 — 「要確認の項目」で確認できます)" : "") +
                  (repaired > 0 ? $" / 文字化けしていた {repaired} 曲のタグを直しました (青いセル) — 「保存」でファイルに書き込みます" : ""));
        if (repaired > 0) AfterBulkChange();
        Title = _root != null ? $"{AppTitle} — {_root}" : AppTitle;
    }

    // ================= 別ウィンドウ (開いたままメイン画面を操作できる) =================

    private readonly Dictionary<Type, ToolWindow> _openTools = new();
    /// <summary>一覧を読み直した回数 (別ウィンドウを開いているあいだに読み直したら、古い一覧への反映をやめる)。</summary>
    private int _rowsGen;

    /// <summary>
    /// 編集用のウィンドウを、メイン画面を操作できるまま開き、閉じるまで待つ。OK で閉じたら true。
    /// 同じ種類のウィンドウがすでに開いていれば、それを前に出して false。
    /// </summary>
    internal async Task<bool> OpenToolAsync(ToolWindow w)
    {
        var type = w.GetType();
        if (_openTools.TryGetValue(type, out var open) && open.IsVisible)
        {
            open.Activate();
            SetStatus($"「{open.Title}」はすでに開いています");
            return false;
        }
        _openTools[type] = w;
        try { return await w.ShowModelessAsync(); }
        finally { if (_openTools.GetValueOrDefault(type) == w) _openTools.Remove(type); }
    }

    /// <summary>別ウィンドウを開いているあいだに一覧を読み直していたら true (古い一覧の曲には反映しない)。</summary>
    private bool RowsReloadedSince(int gen)
    {
        if (gen == _rowsGen) return false;
        SetStatus("ウィンドウを開いているあいだに一覧を読み直したため、反映しませんでした。もう一度やり直してください");
        return true;
    }

    private void SetRows(List<TrackRow> rows)
    {
        _rowsGen++;
        _rows = new ObservableCollection<TrackRow>(rows);
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = FilterRow;
        using (_view.DeferRefresh())
        {
            _view.SortDescriptions.Clear();
            _view.SortDescriptions.Add(new SortDescription(nameof(TrackRow.Folder), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription(nameof(TrackRow.DiscNo), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription(nameof(TrackRow.TrackNo), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription(nameof(TrackRow.FileName), ListSortDirection.Ascending));
        }
        TrackGrid.ItemsSource = _view;
        foreach (var c in TrackGrid.Columns) c.SortDirection = null;
        RebindPlaying();
        RebuildTree();
        UpdateCounts();
        WarmSearchKeys(rows, 0);
    }

    /// <summary>読み込み後、手が空いているときに検索用の文字列を少しずつ作っておく (最初の検索も待たせないため)。</summary>
    private void WarmSearchKeys(List<TrackRow> rows, int from)
    {
        if (from >= rows.Count || !ReferenceEquals(rows.Count > 0 ? rows[0] : null, _rows.Count > 0 ? _rows[0] : null)) return;
        Dispatcher.BeginInvoke(() =>
        {
            var end = Math.Min(rows.Count, from + 3000);
            for (var i = from; i < end; i++) _ = rows[i].SearchKey;
            WarmSearchKeys(rows, end);
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        CommitEdit();
        var dirty = _rows.Count(r => r.IsDirty);
        if (dirty == 0) return true;
        var r = MessageBox.Show(this, $"{dirty} 曲に未保存の変更があります。保存しますか？\n\n「いいえ」を選ぶと変更は破棄されます。", "TuneShelf", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return await SaveAsync();
        return true;
    }

    // ================= 保存 =================

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        await SaveAsync();
    }

    internal async Task<bool> SaveAsync()
    {
        var dirty = _rows.Where(r => r.IsDirty).ToList();
        if (dirty.Count == 0) { SetStatus("保存する変更はありません"); return true; }
        using var hold = HoldPlayer(_playing != null && dirty.Contains(_playing)); // 再生中の曲に書き込むあいだはファイルを手放す
        var opt = Settings.WriteOptions;
        var errors = new ConcurrentBag<string>();
        var reloaded = new ConcurrentDictionary<TrackRow, TrackFile>();
        var jobs = dirty.Select(r => (Row: r, Path: r.File.Path, Tags: r.TagsDirty ? r.Tags.Clone() : null, Art: r.PendingArtwork)).ToList();
        await RunBusyAsync("保存中", async (ct, progress) =>
        {
            var done = 0;
            await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, (j, _) =>
            {
                try
                {
                    TagIO.Write(j.Path, j.Tags, j.Art, opt);
                    reloaded[j.Row] = TagIO.Read(j.Path);
                }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(j.Path)}: {ex.Message}"); }
                var n = Interlocked.Increment(ref done);
                progress.Report((n, jobs.Count, $"保存中 {n} / {jobs.Count}  {Path.GetFileName(j.Path)}"));
                return ValueTask.CompletedTask;
            });
        });
        foreach (var (row, file) in reloaded) row.Reload(file);
        RebuildTree();
        UpdateCounts();
        UpdateSelectionPanel();
        if (!errors.IsEmpty)
        {
            MessageBox.Show(this, $"{errors.Count} 件のファイルに書き込めませんでした (他のアプリで開いていないか確認してください)。\n\n" + string.Join("\n", errors.Take(20)),
                "保存エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        SetStatus($"{reloaded.Count} 曲を保存しました" + (errors.IsEmpty ? "" : $"、失敗 {errors.Count} 件"));
        return errors.IsEmpty;
    }

    // ================= 元に戻す =================

    private void Undo_Click(object sender, RoutedEventArgs e) { CommitEdit(); var n = _undo.UndoName; if (_undo.Undo().Any()) { SetStatus($"元に戻しました: {n}"); AfterBulkChange(); } }
    private void Redo_Click(object sender, RoutedEventArgs e) { CommitEdit(); var n = _undo.RedoName; if (_undo.Redo().Any()) { SetStatus($"やり直しました: {n}"); AfterBulkChange(); } }

    private void AfterBulkChange()
    {
        UpdateCounts();
        UpdateSelectionPanel();
    }

    // ================= ツリーと絞り込み =================

    private bool FilterRow(object o)
    {
        if (o is not TrackRow r) return false;
        // 検索語 (曲ごとに変換済みの文字列との単純比較で速い) を先に、ツリーの絞り込みを後に
        if (_searchTerms.Length > 0 && !SearchText.Matches(r.SearchKey, _searchTerms)) return false;
        return _nodeFilter(r);
    }

    private string[] _searchTerms = [];
    private System.Windows.Threading.DispatcherTimer? _searchTimer;

    /// <summary>入力のたびには絞り込まず、打つ手が止まってから (0.12 秒) 絞り込む。Enter ですぐ、Esc で消去。</summary>
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_searchTimer == null)
        {
            _searchTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(120) };
            _searchTimer.Tick += (_, _) => ApplySearch();
            SearchBox.PreviewKeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter) { ApplySearch(); ke.Handled = true; }
                else if (ke.Key == Key.Escape && SearchBox.Text != "") { SearchBox.Text = ""; ApplySearch(); ke.Handled = true; }
            };
        }
        _searchTimer.Stop();
        if (SearchBox.Text.Trim() == "") ApplySearch(); // 消したときはすぐ全曲に戻す
        else _searchTimer.Start();
    }

    private void ApplySearch()
    {
        _searchTimer?.Stop();
        var q = SearchBox.Text.Trim();
        if (q == _search) return;
        _search = q;
        _searchTerms = SearchText.Terms(q);
        RefreshView();
    }

    private void TreeMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TreeModeBox.SelectedIndex < 0) return;
        Settings.TreeMode = LibraryTree.Modes[TreeModeBox.SelectedIndex].Key;
        _nodeKey = "*";
        RebuildTree();
    }

    internal void RebuildTree() => RebuildTree(null);

    /// <param name="follow">名前を変えた曲。今の選択に含まれなくなったら、その曲をすべて含む項目を選び直す。</param>
    private void RebuildTree(IReadOnlyCollection<TrackRow>? follow)
    {
        CommitEdit();
        var nodes = LibraryTree.Build(_rows, Settings.TreeMode);
        LibTree.ItemsSource = nodes;
        var depth = Math.Max(1, Depth(_multiKeys.FirstOrDefault() ?? _nodeKey)); // 選び直すときは、今と同じ階層 (ジャンルならジャンル) まで
        var multi = _multiKeys.Select(k => LibraryTree.Find(nodes, k)).OfType<LibNode>().ToList();
        _multiKeys = [];
        if (multi.Count == 0 && LibraryTree.Find(nodes, _nodeKey) is { } cur) multi = [cur];
        if (follow is { Count: > 0 } && Settings.TreeMode is "Genre" or "Artist" or "Album" && !follow.All(r => multi.Any(n => n.Filter(r))))
            multi = [Deepest(nodes, follow, depth)];
        if (multi.Count > 1) { SelectTreeKeys(multi.Select(n => n.Key).ToList(), quiet: true); return; }
        var sel = multi.FirstOrDefault() ?? nodes[0];
        sel.IsSelected = true;
        _nodeKey = sel.Key;
        _nodeFilter = sel.Filter;
        RefreshView();
    }

    private void LibTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not LibNode n) return;
        if (_multiKeys.Count > 0) ClearMulti();
        ApplyNode(n);
    }

    private void RefreshView()
    {
        CommitEdit();
        _view.Refresh();
        UpdateCounts();
    }

    private void CommitEdit()
    {
        if (TrackGrid.IsKeyboardFocusWithin || IsEditing())
        {
            TrackGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            TrackGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }
    }

    private bool IsEditing() =>
        TrackGrid.CurrentCell.Column is { } c && TrackGrid.CurrentCell.Item is { } item &&
        c.GetCellContent(item)?.Parent is DataGridCell { IsEditing: true };

    // ================= 状態表示 =================

    internal void SetStatus(string s) => StatusText.Text = s;

    private void UpdateCounts()
    {
        var dirty = _rows.Count(r => r.IsDirty);
        CountText.Text = _rows.Count == 0 ? "" : $"全 {_rows.Count} 曲  表示 {_view.Count} 曲" + (dirty > 0 ? $"  未保存 {dirty} 曲" : "");
        SaveText.Text = dirty > 0 ? $"保存 ({dirty})" : "保存";
        SaveButton.IsEnabled = dirty > 0;
        UndoButton.IsEnabled = _undo.CanUndo;
        RedoButton.IsEnabled = _undo.CanRedo;
        UndoButton.ToolTip = _undo.CanUndo ? $"元に戻す: {_undo.UndoName} (Ctrl+Z)" : "元に戻す (Ctrl+Z)";
        RedoButton.ToolTip = _undo.CanRedo ? $"やり直す: {_undo.RedoName} (Ctrl+Y)" : "やり直す (Ctrl+Y)";
        EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Grid_SelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e) => UpdateSelectionPanel();

    internal void UpdateSelectionPanel()
    {
        var rows = SelectedRows();
        if (rows.Count == 0)
        {
            SelCount.Text = ""; SelDetail.Text = _rows.Count == 0 ? "" : "曲 (セル) を選択すると詳細が表示されます"; SelIssues.Text = "";
            ArtImage.Source = null; ArtPlaceholder.Visibility = Visibility.Visible; ArtInfo.Text = ""; ArtIssues.Text = "";
            return;
        }
        SelCount.Text = $"{rows.Count} 曲";
        if (rows.Count == 1)
        {
            var f = rows[0].File;
            SelDetail.Text = $"{f.Path}\n\n{f.Codec}\n{(f.Bitrate > 0 ? f.Bitrate + " kbps  " : "")}{(f.SampleRate > 0 ? f.SampleRate / 1000.0 + " kHz  " : "")}{rows[0].Duration}  {TextUtil.FormatSize(f.Size)}\nタグ: {f.TagFormats}";
        }
        else
        {
            var albums = rows.Select(r => r.Album).Distinct().Count();
            var total = TimeSpan.FromSeconds(rows.Sum(r => r.File.Duration.TotalSeconds));
            SelDetail.Text = $"アルバム {albums} 枚 / 合計 {TextUtil.FormatDuration(total)} / {TextUtil.FormatSize(rows.Sum(r => r.File.Size))}";
        }
        var issues = rows.Where(r => r.HasIssues).Select(r => r.Issues).GroupBy(s => s).OrderByDescending(g => g.Count()).Take(3).Select(g => rows.Count > 1 ? $"{g.Key} ({g.Count()} 曲)" : g.Key);
        SelIssues.Text = string.Join("\n", issues);

        var arts = rows.Select(r => r.CurrentArtwork).ToList();
        var first = arts.FirstOrDefault(a => a != null);
        var kinds = arts.Select(a => a?.Hash ?? "").Distinct().Count();
        if (first == null)
        {
            ArtImage.Source = null; ArtPlaceholder.Visibility = Visibility.Visible;
            ArtInfo.Text = "アートワークなし"; ArtIssues.Text = "";
        }
        else
        {
            ArtImage.Source = Artwork.Thumbnail(first.Data, 480);
            ArtPlaceholder.Visibility = Visibility.Collapsed;
            ArtInfo.Text = first.Summary + (kinds > 1 ? $"\n※ 選択中の曲で {kinds} 種類 (なしを含む) の画像があります" : "") + (rows.Any(r => r.ArtworkDirty) ? "\n(未保存)" : "");
            var row = rows.First(r => r.CurrentArtwork == first);
            var iss = Artwork.IPhoneIssues(first, row.CurrentPictureCount, Settings.ArtworkPolicy);
            ArtIssues.Text = iss.Count == 0 ? "" : "iPhone で表示されない/崩れる可能性: " + string.Join("、", iss) + "\n→「iPhone 向けに最適化」で解決できます";
        }
    }

    // ================= 処理中表示 =================

    /// <summary>キャンセル可能な処理を実行。完了まで走れば true。</summary>
    internal async Task<bool> RunBusyAsync(string label, Func<CancellationToken, IProgress<(int Done, int Total, string Text)>, Task> work)
    {
        if (_busyCts != null) { SetStatus("別の処理を実行中です"); return false; }
        _busyCts = new CancellationTokenSource();
        BusyPanel.Visibility = Visibility.Visible;
        BusyBar.IsIndeterminate = true;
        Taskbar.ProgressState = TaskbarItemProgressState.Indeterminate;
        SetStatus(label + "...");
        var progress = new Progress<(int Done, int Total, string Text)>(p =>
        {
            if (p.Total > 0)
            {
                BusyBar.IsIndeterminate = false; BusyBar.Maximum = p.Total; BusyBar.Value = p.Done;
                Taskbar.ProgressState = TaskbarItemProgressState.Normal; Taskbar.ProgressValue = (double)p.Done / p.Total;
            }
            SetStatus(p.Text);
        });
        try
        {
            await work(_busyCts.Token, progress);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "TuneShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            _busyCts.Dispose(); _busyCts = null;
            BusyPanel.Visibility = Visibility.Collapsed;
            Taskbar.ProgressState = TaskbarItemProgressState.None;
        }
    }

    private void CancelBusy_Click(object sender, RoutedEventArgs e) => _busyCts?.Cancel();

    // ================= 設定・終了 =================

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var w = new SettingsWindow(Settings) { Owner = this };
        if (await OpenToolAsync(w))
        {
            Settings.Save();
            ApplySettingsToCore();
            foreach (var r in _rows) r.SetArtwork(r.PendingArtwork, record: false); // 判定基準の変更を反映
            UpdateSelectionPanel();
            RebuildTree();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_openTools.Values.FirstOrDefault(t => t.IsVisible && t.IsBusy) is { } busy)
        {
            busy.Activate();
            MessageBox.Show(this, $"「{busy.Title}」が処理中です。終わってから閉じてください。", "TuneShelf");
            e.Cancel = true; return;
        }
        CommitEdit();
        var dirty = _rows.Count(r => r.IsDirty);
        if (dirty > 0)
        {
            var r = MessageBox.Show(this, $"{dirty} 曲に未保存の変更があります。保存せずに終了しますか？", "TuneShelf", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
        }
        _audio.Dispose();
        Settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { Settings.WindowWidth = Width; Settings.WindowHeight = Height; }
        Settings.HiddenColumns = TrackGrid.Columns.Where(c => c.Visibility != Visibility.Visible).Select(ColumnKey).ToList();
        Settings.Save();
        LibraryCache.Save(AppSettings.CachePath);
    }
}

/// <summary>キーバインド用の簡易コマンド。</summary>
public sealed class Cmd(Action a) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? p) => true;
    public void Execute(object? p) => a();
}
