using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

/// <summary>選択した曲をアルバムごとに分けて、DB から一括で取得する。</summary>
public partial class BatchLookupWindow : ToolWindow
{
    public sealed class AlbumItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));

        public required List<TrackRow> Rows { get; init; }
        public required List<LocalTrack> Local { get; init; }
        public required string ArtistHint { get; init; }
        public required string AlbumHint { get; init; }
        public required string LocalAlbum { get; init; }
        public required string LocalSub { get; init; }

        private ReleaseCandidate? _cand;
        public ReleaseCandidate? Candidate { get => _cand; set { _cand = value; Raise(); Raise(nameof(FoundAlbum)); Raise(nameof(FoundSub)); Raise(nameof(FoundGenre)); Raise(nameof(Score)); Raise(nameof(ScoreText)); Raise(nameof(CanInclude)); } }
        public string FoundAlbum => Manual != null ? "(手動で選択した内容)" : _cand?.Title ?? "";
        public string FoundSub => _cand == null ? "" : $"{_cand.Artist}  ·  {_cand.Year}  ·  {_cand.Tracks.Count} 曲  ·  {_cand.Source}";
        public string FoundGenre => _cand?.Genre ?? "";
        public int Score => Manual != null ? 100 : _cand?.Score ?? -1;
        public string ScoreText => Manual != null ? "手動" : _cand == null ? "" : $"{_cand.Score}%";

        private bool _include;
        public bool Include { get => _include; set { _include = value; Raise(); } }
        public bool CanInclude => _cand != null || Manual != null;

        private string _status = "待機中";
        public string Status { get => _status; set { _status = value; Raise(); } }
        private Brush _statusBrush = Brushes.Gray;
        public Brush StatusBrush { get => _statusBrush; set { _statusBrush = value; Raise(); } }
        private bool _done;
        public bool Done { get => _done; set { _done = value; Raise(); } }

        public byte[]? ArtworkBytes { get; set; }
        private BitmapSource? _thumb;
        public BitmapSource? Thumb { get => _thumb; set { _thumb = value; Raise(); } }

        /// <summary>「選び直す」で手動選択した結果。</summary>
        public List<(TrackRow Row, TrackTags Tags)>? Manual { get; set; }
        public byte[]? ManualArtwork { get; set; }
        public void RaiseAll() => Raise("");
    }

    private static readonly Brush Ok = new SolidColorBrush(Color.FromRgb(0x22, 0xA3, 0x55));
    private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x00));
    private static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xD0, 0x50, 0x50));

    private readonly AppSettings _settings;
    private readonly List<AlbumItem> _items;
    private CancellationTokenSource? _cts;
    private bool _running;

    public List<(TrackRow Row, TrackTags Tags)>? Result { get; private set; }
    public List<(List<TrackRow> Rows, byte[] Image)> ArtworkResult { get; } = [];

    public BatchLookupWindow(IEnumerable<IGrouping<string, TrackRow>> albums, AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _items = albums.Select(g =>
        {
            var rows = g.OrderBy(r => r.DiscNo).ThenBy(r => r.TrackNo).ThenBy(r => r.FileName, NaturalComparer.Instance).ToList();
            var artist = rows.Select(LibraryTree.ArtistOf).GroupBy(a => a).OrderByDescending(x => x.Count()).First().Key;
            if (artist.StartsWith('(')) artist = "";
            var album = rows.Select(r => r.Album).GroupBy(a => a).OrderByDescending(x => x.Count()).First().Key;
            var folder = Path.GetFileName(rows[0].Folder);
            return new AlbumItem
            {
                Rows = rows,
                Local = rows.Select(r => new LocalTrack(r.Tags.Clone(), r.File.Duration, Path.GetFileNameWithoutExtension(r.FileName))).ToList(),
                ArtistHint = artist,
                AlbumHint = album != "" ? album : "",
                LocalAlbum = album != "" ? album : $"(アルバム名なし: フォルダ「{folder}」)",
                LocalSub = $"{(artist != "" ? artist : "アーティスト不明")}  ·  {rows.Count} 曲  ·  {rows.Select(r => r.Genre).FirstOrDefault(x => x != "") ?? "ジャンルなし"}",
            };
        }).OrderBy(i => i.ArtistHint == "").ThenBy(i => i.ArtistHint, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.LocalAlbum, StringComparer.CurrentCultureIgnoreCase).ToList();
        AlbumGrid.ItemsSource = _items;

        SourceBox.SelectedIndex = settings.LookupSource switch { "MusicBrainz" => 2, "iTunes" => 0, _ => 0 };
        CountryBox.SelectedIndex = Math.Max(0, new[] { "JP", "US", "GB", "KR" }.ToList().IndexOf(settings.ITunesCountry));
        ThresholdBox.SelectedIndex = 1;
        CkOrganize.IsChecked = settings.OrganizeAfterLookup;
        CkSortAll.IsChecked = settings.SortUnmatchedAfterLookup;
        Title = $"DB から一括取得 — アルバム {_items.Count} 枚 / {_items.Sum(i => i.Rows.Count)} 曲";
        var est = TimeSpan.FromSeconds(_items.Count * 4); // 実測 3.5～4 秒/枚 (MusicBrainz で探すアルバムが多いほど遅い)
        SummaryText.Text = $"アルバム {_items.Count} 枚をアルバムごとに検索し、一致度の高い候補を自動で選びます (目安 {Math.Max(1, (int)est.TotalMinutes)} 分程度。DB のアクセス制限のため 1 枚ずつ間隔を空けます)。";
        Closing += (_, e) =>
        {
            if (_running && MessageBox.Show(this, "検索中です。中止して閉じますか？", "一括取得", MessageBoxButton.OKCancel) != MessageBoxResult.OK) e.Cancel = true;
            else _cts?.Cancel();
        };
    }

    private string Country => (CountryBox.SelectedItem as ComboBoxItem)?.Content as string ?? "JP";
    private int Threshold => int.TryParse((ThresholdBox.SelectedItem as ComboBoxItem)?.Content as string, out var t) ? t : 70;
    private AutoSource Source => SourceBox.SelectedIndex switch { 1 => AutoSource.ITunes, 2 => AutoSource.MusicBrainz, _ => AutoSource.Auto };

    private ApplyParts Parts()
    {
        var p = ApplyParts.None;
        if (CkTitle.IsChecked == true) p |= ApplyParts.Titles;
        if (CkArtist.IsChecked == true) p |= ApplyParts.Artists;
        if (CkAlbum.IsChecked == true) p |= ApplyParts.Album;
        if (CkAlbumArtist.IsChecked == true) p |= ApplyParts.AlbumArtist;
        if (CkYear.IsChecked == true) p |= ApplyParts.Year;
        if (CkGenre.IsChecked == true) p |= ApplyParts.Genre;
        if (CkNumbers.IsChecked == true) p |= ApplyParts.Numbers;
        if (CkCompilation.IsChecked == true) p |= ApplyParts.Compilation;
        return p;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_running) { _cts?.Cancel(); return; }
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _running = true;
        StartButton.Content = "中止";
        ApplyButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible; Progress.Maximum = _items.Count; Progress.Value = 0;
        _settings.ITunesCountry = Country;
        var source = Source; var country = Country; var threshold = Threshold; var toc = CkToc.IsChecked == true; var wantArt = CkArtwork.IsChecked == true;
        AutoMatch.Quick = CkThorough.IsChecked != true;

        var todo = _items.Where(i => !i.Done).ToList();
        var done = _items.Count - todo.Count;
        try
        {
            // 6 枚を同時に進める。アクセスの間隔は DB ごとに守ったまま、iTunes の曲目の取得は同時に進むアルバムの分をまとめて 1 回で取り、
            // MusicBrainz を使うアルバムは iTunes の順番待ちと重ねて進められる
            await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (item, token) =>
            {
                await Dispatcher.InvokeAsync(() => { item.Status = "検索中..."; item.StatusBrush = Brushes.Gray; AlbumGrid.ScrollIntoView(item); });
                var log = new Progress<string>(s => item.Status = s + "...");
                ReleaseCandidate? best = null;
                string? error = null;
                var query = new AlbumQuery(item.Local, item.ArtistHint, item.AlbumHint);
                // 同じアルバムを前に一括取得していれば、ネットに問い合わせずにその結果を使う
                var key = LookupCache.Key(query, source, country, toc);
                if (!LookupCache.TryGet(key, threshold, out best))
                {
                    try
                    {
                        best = await AutoMatch.FindBestAsync(query, source, country, threshold, toc, log, token);
                        LookupCache.Put(key, threshold, best);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { error = ex.Message; }
                }

                byte[]? art = null;
                if (best != null && best.Score >= threshold && wantArt && best.ArtworkUrl != null)
                {
                    try { art = await Http.GetBytesAsync(best.ArtworkUrl, token); }
                    catch (OperationCanceledException) { throw; }
                    catch { try { if (best.ArtworkThumbUrl != null) art = await Http.GetBytesAsync(best.ArtworkThumbUrl, token); } catch { } }
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    item.Candidate = best;
                    item.ArtworkBytes = art;
                    if (art != null) item.Thumb = Artwork.Thumbnail(art, 96);
                    if (best == null) { item.Status = error ?? "見つかりませんでした (「選び直す」で検索語を変えて探せます)"; item.StatusBrush = Bad; item.Include = false; }
                    else if (best.Score >= threshold) { item.Status = "自動で採用"; item.StatusBrush = Ok; item.Include = true; }
                    else
                    {
                        item.Status = best.Tracks.Count != item.Rows.Count ? $"要確認: 曲数が違います (DB {best.Tracks.Count} 曲)" : "要確認: 一致度が低い";
                        item.StatusBrush = Warn; item.Include = false;
                    }
                    item.Done = true;
                    Progress.Value = ++done;
                    UpdateSummary();
                });
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            _ = Task.Run(LookupCache.Save);
            _running = false;
            StartButton.Content = _items.Any(i => !i.Done) ? "続きを検索" : "検索開始";
            StartButton.IsEnabled = _items.Any(i => !i.Done);
            Progress.Visibility = Visibility.Collapsed;
            foreach (var i in _items.Where(i => !i.Done && i.Status != "待機中")) i.Status = "中止";
            UpdateSummary();
        }
    }

    private void UpdateSummary()
    {
        int auto = _items.Count(i => i.Done && i.Status == "自動で採用"), manual = _items.Count(i => i.Manual != null),
            review = _items.Count(i => i.Done && i.Candidate != null && i.Status.StartsWith("要確認")), none = _items.Count(i => i.Done && i.Candidate == null && i.Manual == null),
            rest = _items.Count(i => !i.Done);
        var inc = _items.Where(i => i.Include).ToList();
        SummaryText.Text = $"自動で採用 {auto} 枚 / 要確認 {review} 枚 / 見つからず {none} 枚" + (manual > 0 ? $" / 手動 {manual} 枚" : "") + (rest > 0 ? $" / 未検索 {rest} 枚" : "") +
            $"　→ 反映対象 {inc.Count} 枚 ({inc.Sum(i => i.Rows.Count)} 曲)。要確認は内容を見てチェックを入れるか「選び直す」で選んでください。";
        ApplyButton.IsEnabled = !_running && inc.Count > 0;
    }

    private void AlbumGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (AlbumGrid.SelectedItem is AlbumItem { Done: true } it && e.OriginalSource is not CheckBox) Choose(it);
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AlbumItem it) Choose(it);
    }

    private void Choose(AlbumItem it)
    {
        if (_running) return;
        var w = new LookupWindow(it.Rows, _settings) { Owner = this };
        if (w.ShowDialog() != true || w.Result == null) return;
        it.Manual = w.Result;
        it.ManualArtwork = w.ArtworkResult;
        if (w.ArtworkResult != null) it.Thumb = Artwork.Thumbnail(w.ArtworkResult, 96);
        it.Include = true;
        it.Status = "手動で選択"; it.StatusBrush = Ok;
        it.RaiseAll();
        UpdateSummary();
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var parts = Parts();
        var wantArt = CkArtwork.IsChecked == true;
        var keepGenre = CkKeepGenre.IsChecked == true;
        var targets = _items.Where(i => i.Include && (i.Manual != null || i.Candidate != null)).ToList();
        var result = new List<(TrackRow, TrackTags)>();
        ApplyButton.IsEnabled = StartButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible; Progress.Maximum = targets.Count; Progress.Value = 0;
        foreach (var it in targets)
        {
            if (it.Manual != null)
            {
                result.AddRange(it.Manual);
                if (it.ManualArtwork != null) ArtworkResult.Add((it.Rows, it.ManualArtwork));
            }
            else
            {
                var rel = it.Candidate!;
                if (rel.IsCompilation && rel.Artist.Equals("Various Artists", StringComparison.OrdinalIgnoreCase)) rel.Artist = _settings.VariousArtistsName;
                var map = Matcher.Map(it.Local, rel);
                for (var i = 0; i < it.Rows.Count; i++)
                {
                    var tags = Matcher.Apply(it.Rows[i].Tags, rel, map[i] >= 0 ? rel.Tracks[map[i]] : null, parts);
                    // 既存のジャンルを残す場合も、日本語なら英語表記にそろえる
                    if (keepGenre && it.Rows[i].Genre != "") tags[TagField.Genre] = GenreNames.ToEnglish(it.Rows[i].Genre);
                    result.Add((it.Rows[i], tags));
                }
                if (wantArt)
                {
                    // 要確認から手動でチェックしたものは、まだ画像を取得していない
                    if (it.ArtworkBytes == null && rel.ArtworkUrl != null)
                    {
                        SummaryText.Text = $"アートワークを取得中: {rel.Title}";
                        try { it.ArtworkBytes = await Http.GetBytesAsync(rel.ArtworkUrl, default); } catch { }
                    }
                    if (it.ArtworkBytes != null) ArtworkResult.Add((it.Rows, it.ArtworkBytes));
                }
            }
            Progress.Value++;
        }
        Result = result;
        _settings.OrganizeAfterLookup = CkOrganize.IsChecked == true;
        _settings.SortUnmatchedAfterLookup = CkSortAll.IsChecked == true;
        DialogResult = true;
    }
}
