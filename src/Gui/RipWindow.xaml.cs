using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

/// <summary>
/// 音楽 CD の取り込み: CD の目次から DB (MusicBrainz・gnudb) で曲名などを引き、確認読みつきで取り込んで、
/// ライブラリの「親ジャンル\サブジャンル\アーティスト\アルバム」へタグ・アートワーク付きで保存する。
/// </summary>
public partial class RipWindow : ToolWindow
{
    public sealed class RipRow : INotifyPropertyChanged
    {
        private bool _include = true;
        private string _title = "", _artist = "", _status = "", _detail = "";
        private Brush _brush = Brushes.Gray;
        public required CdTrack Track { get; init; }
        public int Number => Track.Number;
        public string LengthText => $"{(int)Track.Length.TotalMinutes}:{Track.Length.Seconds:00}";
        public bool Include { get => _include; set { _include = value; Raise(); } }
        public string Title { get => _title; set { _title = value; Raise(); } }
        public string Artist { get => _artist; set { _artist = value; Raise(); } }
        public string Status { get => _status; set { _status = value; Raise(); } }
        public string Detail { get => _detail; set { _detail = value; Raise(); } }
        public Brush StatusBrush { get => _brush; set { _brush = value; Raise(); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private static readonly Brush Ok = new SolidColorBrush(Color.FromRgb(0x22, 0xA3, 0x55));
    private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x00));
    private static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xD0, 0x50, 0x50));
    private static readonly Brush Busy = new SolidColorBrush(Color.FromRgb(0x3B, 0x8E, 0xEA));

    private readonly AppSettings _settings;
    private readonly IReadOnlyDictionary<string, string> _spellings;
    private readonly ObservableCollection<RipRow> _rows = [];
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private List<CdTrack> _tracks = [];
    private int _audioEnd;
    private string? _loadedDrive;
    private string _model = "";
    private AccurateRip.DiscIds? _arIds;
    private ArData? _ar;
    private string _arStatus = "";
    private string _offsetSource = "";
    private bool _mediaPresent, _loading, _ripping, _detecting, _artManual, _settingOffset;
    private byte[]? _art;
    private CancellationTokenSource? _lookupCts, _ripCts;
    private ReleaseCandidate? _current;

    /// <summary>1 枚取り込み終えたとき (保存したファイル, 保存先の登録フォルダ)。</summary>
    public event Action<List<string>, string>? Ripped;

    public override bool IsBusy => _ripping;
    /// <summary>最後に取り込んだファイル (検証用)。</summary>
    internal List<string> LastRipped { get; } = [];
    /// <summary>検証用: 取り込む秒数を先頭からこの長さに縮める。</summary>
    internal int TestSecondsPerTrack { get; set; }

    public RipWindow(AppSettings settings, IReadOnlyDictionary<string, string> spellings, string? root)
    {
        InitializeComponent();
        _settings = settings; _spellings = spellings;
        TrackGrid.ItemsSource = _rows;
        DriveBox.ItemsSource = CdDrive.Drives().ToList();
        FormatBox.ItemsSource = RipFormats.All.Select(RipFormats.Display).ToList();
        FormatBox.SelectedIndex = Math.Max(0, Array.IndexOf(RipFormats.All, settings.RipFormat));
        CkVerify.IsChecked = settings.RipVerify;
        CkEject.IsChecked = settings.RipEject;
        CkLog.IsChecked = settings.RipLog;
        GenreBox.ItemsSource = MainWindow.GenreSuggestions;
        var libs = settings.LibraryFolders.ToList();
        LibraryBox.ItemsSource = libs;
        LibraryBox.Text = settings.RipLibrary is { Length: > 0 } l ? l : libs.FirstOrDefault() ?? root ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

        _poll.Tick += (_, _) => CheckMedia();
        Loaded += (_, _) =>
        {
            if (DriveBox.Items.Count > 0) DriveBox.SelectedIndex = 0; // → LoadDiscAsync
            _poll.Start();
        };
        Closing += (_, e) =>
        {
            if (!_ripping) return;
            if (MessageBox.Show(this, "取り込み中です。中止して閉じますか？", "CD 取り込み", MessageBoxButton.OKCancel) != MessageBoxResult.OK) { e.Cancel = true; return; }
            _ripCts?.Cancel();
            e.Cancel = true; // 中止が終わってから閉じる
            Dispatcher.BeginInvoke(async () => { while (_ripping) await Task.Delay(100); Close(); });
        };
        Closed += (_, _) => { _poll.Stop(); _lookupCts?.Cancel(); SaveOptions(); };
        UpdateUi();
    }

    private string? Drive => DriveBox.SelectedItem as string;
    private RipFormat Format => RipFormats.All[Math.Max(0, FormatBox.SelectedIndex)];
    private string Library => LibraryBox.Text.Trim();

    private void SaveOptions()
    {
        _settings.RipFormat = Format;
        _settings.RipVerify = CkVerify.IsChecked == true;
        _settings.RipEject = CkEject.IsChecked == true;
        _settings.RipLog = CkLog.IsChecked == true;
        if (Library != "") _settings.RipLibrary = Library;
        _settings.Save();
    }

    // ================= ディスクの読み込み =================

    private void DriveBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadDiscAsync(); }
    private void Reload_Click(object sender, RoutedEventArgs e) => _ = LoadDiscAsync();

    /// <summary>ディスクの出し入れを見張る (入れたら自動で読み込む)。</summary>
    private void CheckMedia()
    {
        if (_ripping || _loading || Drive is not { } d) return;
        bool present;
        try { present = new DriveInfo(d).IsReady; } catch { present = false; }
        if (present == _mediaPresent && d == _loadedDrive) return;
        if (present) _ = LoadDiscAsync();
        else { _mediaPresent = false; ClearDisc("ディスクが入っていません。音楽 CD を入れると自動で読み込みます。"); }
    }

    private void ClearDisc(string message)
    {
        _lookupCts?.Cancel();
        _tracks = []; _rows.Clear(); _current = null; _ar = null; _arIds = null; _arStatus = "";
        CandBox.ItemsSource = null;
        DiscText.Text = message;
        LookupText.Text = "";
        UpdateUi();
    }

    internal async Task LoadDiscAsync()
    {
        if (_ripping || Drive is not { } drive) return;
        _loading = true;
        try
        {
            ClearDisc("読み込み中...");
            _loadedDrive = drive;
            List<CdTrack> tracks; CdText? text; string model;
            try
            {
                (tracks, text, model) = await Task.Run(() =>
                {
                    using var d = CdDrive.Open(drive);
                    var m = "";
                    try { m = d.Model(); } catch { }
                    var t = d.ReadTracks();
                    CdText? x = null;
                    try { x = d.ReadCdText(); } catch { }
                    return (t, x, m);
                });
            }
            catch (Exception ex)
            {
                _mediaPresent = SafeReady(drive);
                ClearDisc(_mediaPresent ? "読み込めませんでした: " + ex.Message : "ディスクが入っていません。音楽 CD を入れると自動で読み込みます。");
                return;
            }
            _mediaPresent = true;
            _tracks = tracks;
            var audio = tracks.Where(t => t.IsAudio).ToList();
            _audioEnd = audio[^1].EndLba;
            _model = model;
            ShowOffset();
            var toc = CdDrive.TocOf(tracks);
            var total = TimeSpan.FromSeconds(audio.Sum(t => t.Sectors) / 75.0);
            DiscText.Text = $"{audio.Count} 曲 · {(int)total.TotalMinutes}:{total.Seconds:00} · ディスク ID {toc.CddbId}" +
                            (tracks.Count > audio.Count ? " · データトラックあり (取り込みません)" : "") +
                            (audio.Any(t => t.PreEmphasis) ? " · プリエンファシスあり" : "") +
                            (text != null ? " · CD-Text あり" : "");
            foreach (var t in audio)
                _rows.Add(new RipRow
                {
                    Track = t,
                    Title = text?.Titles.GetValueOrDefault(t.Number) ?? $"Track {t.Number:00}",
                    Artist = text?.Artists.GetValueOrDefault(t.Number) ?? "",
                    Status = "",
                });
            _artManual = false; SetArt(null);
            AlbumBox.Text = text?.Album ?? ""; AlbumArtistBox.Text = text?.AlbumArtist ?? "";
            GenreBox.Text = ""; YearBox.Text = ""; DiscBox.Text = "1"; DiscCountBox.Text = "1"; CkCompilation.IsChecked = false;
            UpdateUi();
            _arIds = AccurateRip.Ids(audio, Convert.ToUInt32(toc.CddbId, 16));
            var arTask = LoadAccurateRipAsync(_arIds);
            await LookupTocAsync(toc);
            await arTask;
        }
        finally { _loading = false; UpdateUi(); }
    }

    private static bool SafeReady(string d) { try { return new DriveInfo(d).IsReady; } catch { return false; } }

    // ================= 読み取りオフセットと AccurateRip =================

    private int? SavedOffset => _model != "" && _settings.RipOffsets.TryGetValue(_model, out var o) ? o : null;
    /// <summary>取り込みで使うオフセット (未設定なら 0)。</summary>
    private int CurrentOffset => int.TryParse(OffsetBox.Text.Trim().TrimStart('+'), out var v) ? Math.Clamp(v, -5000, 5000) : 0;
    private bool OffsetKnown => int.TryParse(OffsetBox.Text.Trim().TrimStart('+'), out _);

    private void ShowOffset()
    {
        _settingOffset = true;
        OffsetBox.Text = SavedOffset is { } o ? o.ToString("+0;-0;0") : "";
        _settingOffset = false;
        if (_offsetSource == "" && SavedOffset != null) _offsetSource = "保存済み";
        UpdateOffsetHint();
    }

    private void UpdateOffsetHint()
    {
        var drive = _model != "" ? _model : "このドライブ";
        OffsetHint.Text = (OffsetKnown ? $"{drive}" + (_offsetSource != "" ? $" ({_offsetSource})" : "") : $"{drive}: 未設定 (0 として読みます)") +
                          (_arStatus != "" ? " · " + _arStatus : "");
    }

    private void Offset_Changed(object sender, TextChangedEventArgs e)
    {
        if (_settingOffset || !IsLoaded) return;
        if (_model != "" && int.TryParse(OffsetBox.Text.Trim().TrimStart('+'), out var v)) { _settings.RipOffsets[_model] = Math.Clamp(v, -5000, 5000); _offsetSource = "手入力"; }
        UpdateOffsetHint();
    }

    private async Task LoadAccurateRipAsync(AccurateRip.DiscIds ids)
    {
        _arStatus = "AccurateRip を確認中...";
        UpdateOffsetHint();
        try { _ar = await AccurateRip.FetchAsync(ids, _lookupCts?.Token ?? default); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { _arStatus = "AccurateRip に接続できません: " + ex.Message; UpdateOffsetHint(); return; }
        if (_arIds != ids) return; // そのあいだにディスクが替わった
        _arStatus = _ar == null ? "AccurateRip: この CD は未登録 (照合できません)" : $"AccurateRip: 登録あり ({_ar.Pressings.Count} 種類のプレス)";
        UpdateOffsetHint();
        // オフセットがまだ分からないドライブなら、この CD で自動検出しておく
        if (_ar != null && SavedOffset == null) await DetectOffsetAsync(auto: true);
    }

    private async void Detect_Click(object sender, RoutedEventArgs e) => await DetectOffsetAsync(auto: false);

    internal async Task DetectOffsetAsync(bool auto)
    {
        if (_detecting || _ripping || Drive is not { } drive) return;
        if (_ar == null)
        {
            if (!auto) MessageBox.Show(this, "この CD は AccurateRip に登録されていないため、オフセットを検出できません。\n" +
                "多くの人が持っている CD (ヒット作など) で試すか、ドライブの値が分かっていれば直接入力してください。", "読み取りオフセット");
            return;
        }
        var ar = _ar;
        var audio = _tracks.Where(t => t.IsAudio).ToList();
        // 端を省かない中間の曲のうち、短いものから 2 曲で調べる
        var candidates = Enumerable.Range(1, Math.Max(0, audio.Count - 2)).Where(i => ar.CrcsOf(i).Any()).OrderBy(i => audio[i].Sectors).Take(2).ToList();
        if (candidates.Count == 0) { if (!auto) MessageBox.Show(this, "この CD では検出できません (3 曲以上の CD が必要です)。", "読み取りオフセット"); return; }
        _detecting = true; UpdateUi();
        var oldStatus = StatusText.Text;
        StatusText.Text = "このドライブの読み取りオフセットを AccurateRip で検出中... (10 秒ほど)";
        try
        {
            const int margin = 3000;
            var votes = new Dictionary<int, int>();
            var audioEnd = _audioEnd;
            foreach (var i in candidates)
            {
                var t = audio[i];
                var hits = await Task.Run(() =>
                {
                    using var d = CdDrive.Open(drive);
                    var ext = CdRipper.ReadAround(d, t, margin, audioEnd, CancellationToken.None);
                    return AccurateRip.FindOffsets(ext, margin, t.Sectors * AccurateRip.SamplesPerSector, ar.CrcsOf(i));
                });
                foreach (var h in hits) votes[h.Offset] = votes.GetValueOrDefault(h.Offset) + 1;
            }
            if (votes.Count == 0)
            {
                StatusText.Text = "オフセットを検出できませんでした (この CD の登録データが新しい形式だけの場合など)。別の CD で試すか、直接入力してください。";
                return;
            }
            var best = votes.OrderByDescending(v => v.Value).ThenBy(v => Math.Abs(v.Key)).First();
            if (_model != "") _settings.RipOffsets[_model] = best.Key;
            _settings.Save();
            _offsetSource = $"AccurateRip で自動検出・{best.Value} 曲で一致";
            ShowOffset();
            StatusText.Text = $"読み取りオフセットを検出しました: {best.Key:+0;-0;0} サンプル。このドライブでは次回からこの値を使います。";
        }
        catch (Exception ex) { StatusText.Text = "オフセットを検出できませんでした: " + ex.Message; if (auto) StatusText.Text += " " + oldStatus; }
        finally { _detecting = false; UpdateUi(); }
    }

    // ================= DB から曲名などを引く =================

    private async Task LookupTocAsync(DiscToc toc)
    {
        _lookupCts?.Cancel();
        _lookupCts = new CancellationTokenSource();
        var ct = _lookupCts.Token;
        LookupText.Text = "MusicBrainz・gnudb で CD を検索中...";
        var list = new List<ReleaseCandidate>();
        var notes = new List<string>();
        try { list.AddRange(await MusicBrainz.LookupTocAsync(toc, ct)); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { notes.Add("MusicBrainz: " + ex.Message); }
        try { list.AddRange(await Gnudb.QueryAsync(toc, ct)); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { notes.Add("gnudb: " + ex.Message); }
        if (ct.IsCancellationRequested) return;
        ShowCandidates(list, list.Count == 0
            ? "DB にこの CD は見つかりませんでした。アーティスト名・アルバム名を入れて「文字で検索」するか、そのまま入力して取り込んでください。"
            : $"{list.Count} 件見つかりました。違うときは「候補」から選び直すか、「文字で検索」してください。", notes);
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        var artist = AlbumArtistBox.Text.Trim(); var album = AlbumBox.Text.Trim();
        if (artist == "" && album == "") { LookupText.Text = "アーティスト名かアルバム名を入れてから検索してください。"; return; }
        _lookupCts?.Cancel();
        _lookupCts = new CancellationTokenSource();
        var ct = _lookupCts.Token;
        SearchButton.IsEnabled = false;
        LookupText.Text = "iTunes・MusicBrainz を検索中...";
        var list = new List<ReleaseCandidate>(); var notes = new List<string>();
        try
        {
            try { list.AddRange(await ITunes.SearchAsync(artist, album, _settings.ITunesCountry, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { notes.Add("iTunes: " + ex.Message); }
            try { list.AddRange(await MusicBrainz.SearchAsync(artist, album, _rows.Count, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { notes.Add("MusicBrainz: " + ex.Message); }
        }
        catch (OperationCanceledException) { return; }
        finally { SearchButton.IsEnabled = true; }
        // 曲数が CD と同じものを先に
        list = list.OrderBy(c => c.TrackCount == _rows.Count ? 0 : 1).ToList();
        ShowCandidates(list, list.Count == 0 ? "見つかりませんでした。表記を変えて検索するか、そのまま入力してください。" : $"{list.Count} 件見つかりました。「候補」から選んでください (曲数が同じものを先に表示)。", notes);
    }

    private void ShowCandidates(List<ReleaseCandidate> list, string message, List<string> notes)
    {
        CandBox.ItemsSource = list;
        LookupText.Text = message + (notes.Count > 0 ? "  (" + string.Join(" / ", notes) + ")" : "");
        if (list.Count > 0) CandBox.SelectedIndex = 0;
    }

    private async void CandBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandBox.SelectedItem is not ReleaseCandidate c) return;
        _current = c;
        var ct = _lookupCts?.Token ?? default;
        if (!c.Detailed)
        {
            LookupText.Text = $"「{c.Title}」の曲目を取得中...";
            try
            {
                switch (c.Source)
                {
                    case "iTunes": await ITunes.FillDetailsAsync(c, _settings.ITunesCountry, ct, AlbumArtistBox.Text.Trim()); break;
                    case "MusicBrainz": await MusicBrainz.FillDetailsAsync(c, ct); break;
                    case "gnudb": await Gnudb.FillDetailsAsync(c, ct); break;
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { if (_current == c) LookupText.Text = "曲目を取得できませんでした: " + ex.Message; return; }
        }
        if (_current != c) return;
        ApplyCandidate(c);
    }

    private void ApplyCandidate(ReleaseCandidate c)
    {
        // 複数枚組なら、曲数と長さが一番近いディスクを選ぶ
        var discs = c.Tracks.GroupBy(t => t.Disc).Select(g => g.OrderBy(t => t.Number).ToList()).ToList();
        var disc = discs.OrderBy(g => Math.Abs(g.Count - _rows.Count) * 1000 +
                                      g.Zip(_rows).Sum(p => p.First.Length > TimeSpan.Zero ? Math.Abs((p.First.Length - p.Second.Track.Length).TotalSeconds) : 5))
                        .FirstOrDefault() ?? [];
        var rel = c;
        var albumArtist = rel.IsCompilation && rel.Artist.Equals("Various Artists", StringComparison.OrdinalIgnoreCase) ? _settings.VariousArtistsName : rel.Artist;
        var tags = Matcher.Apply(new TrackTags(), rel, disc.FirstOrDefault(), ApplyParts.Genre | ApplyParts.Year | ApplyParts.Album | ApplyParts.Compilation);
        AlbumBox.Text = tags[TagField.Album];
        AlbumArtistBox.Text = albumArtist;
        YearBox.Text = tags[TagField.Year];
        if (tags[TagField.Genre] != "") GenreBox.Text = tags[TagField.Genre];
        CkCompilation.IsChecked = rel.IsCompilation;
        DiscBox.Text = (disc.FirstOrDefault()?.Disc ?? 1).ToString();
        DiscCountBox.Text = Math.Max(1, c.DiscCount).ToString();
        for (var i = 0; i < _rows.Count; i++)
        {
            var t = i < disc.Count ? disc[i] : null;
            if (t == null) continue;
            if (t.Title != "") _rows[i].Title = t.Title;
            _rows[i].Artist = t.Artist != "" && !t.Artist.Equals(rel.Artist, StringComparison.OrdinalIgnoreCase) ? t.Artist : "";
        }
        var info = new List<string> { c.Source };
        if (c.Year != "") info.Add(c.Year);
        if (c.Country != "") info.Add(c.Country);
        if (c.Label != "") info.Add(c.Label);
        if (disc.Count != _rows.Count && disc.Count > 0) info.Add($"※ 曲数が違います (DB {disc.Count} 曲 / CD {_rows.Count} 曲)。曲名を確認してください");
        LookupText.Text = "「" + c.Display + "」を反映しました — " + string.Join(" · ", info) + "。曲名などは表で直接直せます (アーティストが空の曲はアルバムアーティストになります)。";
        if (!_artManual) _ = LoadArtAsync(c);
        UpdateUi();
    }

    // ================= アートワーク =================

    private async Task LoadArtAsync(ReleaseCandidate c)
    {
        SetArt(null, "アートワークを取得中...");
        byte[]? data = null;
        foreach (var url in new[] { c.ArtworkUrl, c.ArtworkThumbUrl?.Replace("-250", "-500"), c.ArtworkThumbUrl }.Where(u => u != null).Distinct())
        {
            try { data = await Http.GetBytesAsync(url!, _lookupCts?.Token ?? default); break; } catch { }
        }
        if (data == null)
        {
            // DB に画像が無ければ、アーティスト名・アルバム名で iTunes などから探す
            try
            {
                var found = await CoverArt.SearchAsync(AlbumArtistBox.Text.Trim(), AlbumBox.Text.Trim(), _settings.ITunesCountry, _lookupCts?.Token ?? default);
                if (found.FirstOrDefault() is { } f) data = await Http.GetBytesAsync(f.Url, _lookupCts?.Token ?? default);
            }
            catch { }
        }
        if (_current != c || _artManual) return;
        SetArt(data, data == null ? "アートワークなし (「ネットで探す」「画像を選ぶ」で設定できます)" : null);
    }

    private void SetArt(byte[]? data, string? hint = null)
    {
        _art = data;
        ArtImage.Source = data == null ? null : Artwork.Thumbnail(data, 336);
        ArtHint.Text = data == null ? hint ?? "アートワークなし" : "";
        ArtHint.Visibility = data == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PickArt_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "画像|*.jpg;*.jpeg;*.png;*.bmp;*.webp|すべて|*.*", Title = "アートワークにする画像" };
        if (dlg.ShowDialog(this) != true) return;
        try { var d = File.ReadAllBytes(dlg.FileName); _artManual = true; SetArt(d); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "アートワーク"); }
    }

    private void ArtSearch_Click(object sender, RoutedEventArgs e)
    {
        var w = new ArtworkSearchWindow(AlbumArtistBox.Text.Trim(), AlbumBox.Text.Trim(), _settings) { Owner = this };
        if (w.ShowDialog() == true && w.Result != null) { _artManual = true; SetArt(w.Result); }
    }

    // ================= 保存先 =================

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "取り込んだ曲を保存するフォルダ (ライブラリ)" };
        if (Directory.Exists(Library)) dlg.InitialDirectory = Library;
        if (dlg.ShowDialog(this) == true) LibraryBox.Text = dlg.FolderName;
    }

    private void Field_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) UpdateUi(); }

    private OrganizeOptions PathOptions(string library) => new()
    {
        DestinationRoot = library,
        Template = OrganizeTemplates.GenreTree, // ライブラリの仕訳と同じ: 親ジャンル\サブジャンル\アーティスト\アルバム
        VariousArtistsName = _settings.VariousArtistsName,
        FolderMainArtist = true,
        GenreSpellings = _spellings,
    };

    private TrackTags TagsFor(RipRow r)
    {
        var t = new TrackTags();
        var albumArtist = AlbumArtistBox.Text.Trim();
        t[TagField.Title] = r.Title.Trim();
        t[TagField.Artist] = r.Artist.Trim() is { Length: > 0 } a ? a : albumArtist;
        t[TagField.AlbumArtist] = albumArtist;
        t[TagField.Album] = AlbumBox.Text.Trim();
        t[TagField.Genre] = GenreBox.Text.Trim();
        t[TagField.Year] = YearBox.Text.Trim();
        t[TagField.Track] = r.Number.ToString();
        t[TagField.TrackCount] = _rows.Count.ToString();
        t[TagField.Disc] = DiscBox.Text.Trim();
        t[TagField.DiscCount] = DiscCountBox.Text.Trim();
        t[TagField.Compilation] = CkCompilation.IsChecked == true ? "1" : "";
        return t;
    }

    private string TargetPath(RipRow r, string library) =>
        Path.Combine(library, Organizer.Render(OrganizeTemplates.GenreTree, TagsFor(r), RipFormats.Extension(Format), PathOptions(library)));

    private void UpdateUi()
    {
        var ready = _rows.Count > 0 && !_loading && !_detecting;
        RipButton.IsEnabled = _ripping || ready;
        RipButton.Content = _ripping ? "中止" : "取り込む";
        DriveBox.IsEnabled = ReloadButton.IsEnabled = EjectButton.IsEnabled = !_ripping && !_detecting;
        FormatBox.IsEnabled = LibraryBox.IsEnabled = CkVerify.IsEnabled = OffsetBox.IsEnabled = !_ripping;
        DetectButton.IsEnabled = !_ripping && !_detecting && _rows.Count > 0;
        TrackGrid.IsReadOnly = _ripping;
        if (_rows.Count > 0 && Library != "" && Path.IsPathRooted(Library))
        {
            try { SampleText.Text = "保存先の例: " + TargetPath(_rows[0], Library); } catch (Exception ex) { SampleText.Text = ex.Message; }
        }
        else SampleText.Text = "「親ジャンル\\サブジャンル\\アーティスト\\アルバム\\01 曲名」の形で保存し、ライブラリに追加します。";
    }

    private async void Eject_Click(object sender, RoutedEventArgs e)
    {
        if (Drive is not { } d) return;
        var ok = await Task.Run(() => { try { using var cd = CdDrive.Open(d); return cd.Eject(); } catch { return false; } });
        if (!ok) StatusText.Text = "取り出せませんでした。";
    }

    // ================= 取り込み =================

    private void Rip_Click(object sender, RoutedEventArgs e)
    {
        if (_ripping) { _ripCts?.Cancel(); StatusText.Text = "中止しています..."; return; }
        _ = RipAsync();
    }

    internal async Task RipAsync(bool confirm = true)
    {
        TrackGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var targets = _rows.Where(r => r.Include).ToList();
        if (targets.Count == 0 || Drive is not { } drive) { StatusText.Text = "取り込む曲にチェックを入れてください。"; return; }
        var library = Library;
        if (library == "" || !Path.IsPathRooted(library)) { MessageBox.Show(this, "保存先のフォルダを指定してください。", "CD 取り込み"); return; }
        var format = Format;
        var ffmpeg = RipFormats.NeedsFfmpeg(format) ? Ffmpeg.Find() : null;
        if (RipFormats.NeedsFfmpeg(format) && ffmpeg == null)
        {
            MessageBox.Show(this, "FLAC などに変換する ffmpeg.exe が見つかりません。設定で ffmpeg.exe の場所を指定するか、形式を WAV にしてください。", "CD 取り込み");
            return;
        }
        if (confirm && (AlbumBox.Text.Trim() == "" || AlbumArtistBox.Text.Trim() == "") &&
            MessageBox.Show(this, "アルバム名かアルバムアーティストが空です。このまま取り込みますか？\n(後から表で編集して「保存して仕訳」でも直せます)", "CD 取り込み",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        SaveOptions();

        // アートワークは iPhone 向けにそろえてから埋め込む
        byte[]? art = _art;
        if (art != null && _settings.AutoOptimizeArtwork) { try { art = Artwork.OptimizeForIPhone(art, _settings.ArtworkPolicy); } catch { } }
        var verify = CkVerify.IsChecked == true;
        var jobs = targets.Select(r =>
        {
            var path = TargetPath(r, library);
            for (var k = 2; File.Exists(path); k++) path = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(TargetPath(r, library)) + $" ({k})" + Path.GetExtension(path));
            return (Row: r, Tags: TagsFor(r), Path: path);
        }).ToList();
        foreach (var j in jobs) { j.Row.Status = "待機中"; j.Row.StatusBrush = Brushes.Gray; j.Row.Detail = j.Path; }

        _ripping = true; _poll.Stop();
        _ripCts = new CancellationTokenSource();
        var ct = _ripCts.Token;
        UpdateUi();
        Progress.Visibility = Visibility.Visible; Progress.Value = 0;
        var done = new List<string>();
        var log = new List<LogEntry>();
        int warn = 0, failed = 0, arOk = 0;
        var offset = CurrentOffset;
        var offsetKnown = OffsetKnown;
        var ar = _ar;
        var audioEnd = _audioEnd;
        var totalSectors = (double)jobs.Sum(j => j.Row.Track.Sectors);
        var doneSectors = 0.0;
        var started = DateTime.Now;
        try
        {
            using var cd = await Task.Run(() => CdDrive.Open(drive), ct);
            foreach (var (row, tags, path) in jobs)
            {
                ct.ThrowIfCancellationRequested();
                TrackGrid.ScrollIntoView(row);
                row.Status = "読み取り中..."; row.StatusBrush = Busy;
                var track = row.Track;
                if (TestSecondsPerTrack > 0)
                    track = new CdTrack { Number = track.Number, StartLba = track.StartLba, EndLba = Math.Min(track.EndLba, track.StartLba + TestSecondsPerTrack * 75), IsAudio = true };
                var baseDone = doneSectors;
                var progress = new Progress<double>(p =>
                {
                    row.Status = (verify ? (p < 0.5 ? "読み取り中 " : "確認読み中 ") : "読み取り中 ") + $"{p * 100:F0}%";
                    Progress.Value = (baseDone + p * row.Track.Sectors) / totalSectors;
                    var el = (DateTime.Now - started).TotalSeconds;
                    var frac = Progress.Value;
                    StatusText.Text = $"{jobs.IndexOf(jobs.First(j => j.Row == row)) + 1} / {jobs.Count} 曲目を取り込み中" +
                                      (frac > 0.02 ? $" — 残り約 {TimeSpan.FromSeconds(el / frac - el):m\\:ss}" : "");
                });
                try
                {
                    var res = await Task.Run(() => CdRipper.ReadTrack(cd, track, audioEnd, verify, progress, ct, offset), ct);
                    row.Status = "保存中...";
                    // AccurateRip の照合 (曲の全体を取り込んだときだけ)
                    var idx = _rows.IndexOf(row);
                    (int Matched, int Total)? arMatch = null; uint arV1 = 0, arV2 = 0;
                    if (ar != null && TestSecondsPerTrack == 0 && idx >= 0)
                    {
                        (arV1, arV2) = AccurateRip.Checksums(res.Pcm, idx == 0, idx == _rows.Count - 1);
                        arMatch = ar.Match(idx, arV1, arV2);
                    }
                    await Task.Run(() =>
                    {
                        CdRipper.Save(res.Pcm, format, path, ffmpeg, ct);
                        TagIO.Write(path, tags, art != null ? new ArtworkChange(art) : null, _settings.WriteOptions);
                    }, ct);
                    done.Add(path);
                    var speed = res.Elapsed.TotalSeconds > 0 ? track.Length.TotalSeconds * (verify ? 2 : 1) / res.Elapsed.TotalSeconds : 0;
                    var arText = arMatch is { Matched: > 0 } m ? $"AccurateRip 一致 (信頼度 {m.Matched}/{m.Total})"
                               : arMatch is { } m2 ? $"AccurateRip 不一致 (DB {m2.Total} 件)" : ar == null ? "AccurateRip 未登録" : "AccurateRip 照合なし";
                    row.Detail = $"{path}\nコピー CRC {res.CopyCrc:X8}" + (res.TestCrc is { } tc ? $" / 確認 CRC {tc:X8}" : "") +
                                 (arMatch != null ? $"\nAccurateRip v1 {arV1:X8} / v2 {arV2:X8} → {arText}" : "") + $"\n読み取り速度 約 {speed:F1} 倍速";
                    if (res.ReadErrors > 0) { row.Status = $"✗ 読めない部分あり ({res.ReadErrors} セクターを無音に)"; row.StatusBrush = Bad; warn++; }
                    else if (res.Suspicious > 0) { row.Status = $"⚠ 一致しない部分 {res.Suspicious} か所 (音飛びの可能性)"; row.StatusBrush = Warn; warn++; }
                    else if (arMatch is { Matched: > 0 }) { row.Status = $"✓ {arText}"; row.StatusBrush = Ok; arOk++; }
                    else
                    {
                        var copy = verify ? (res.Fixed > 0 ? $"確認読み一致 (読み直して {res.Fixed} か所を修正)" : "確認読み一致") : "完了 (確認読みなし)";
                        row.Status = $"✓ {copy} CRC {res.CopyCrc:X8}" + (arMatch != null ? " · " + arText : "");
                        row.StatusBrush = arMatch != null ? Warn : Ok; // DB と違う: 別のプレスか、読み取りの誤り
                    }
                    log.Add(new LogEntry(row, path, track, res, arMatch, arV1, arV2, speed));
                    row.Include = false; // 取り込み済み (もう一度取り込むならチェックし直す)
                }
                catch (OperationCanceledException) { row.Status = "中止"; row.StatusBrush = Brushes.Gray; throw; }
                catch (Exception ex) { row.Status = "✗ " + ex.Message; row.StatusBrush = Bad; row.Detail = ex.ToString(); failed++; }
                doneSectors += row.Track.Sectors;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText.Text = "取り込めませんでした: " + ex.Message; failed++; }
        finally
        {
            _ripping = false;
            Progress.Visibility = Visibility.Collapsed;
            _poll.Start();
            UpdateUi();
        }
        LastRipped.Clear(); LastRipped.AddRange(done);
        var cancelled = ct.IsCancellationRequested;
        var took = DateTime.Now - started;
        StatusText.Text = (cancelled ? "中止しました。" : "取り込みました。") + $" {done.Count} 曲 ({took:m\\:ss})" +
                          (ar != null && log.Count > 0 && TestSecondsPerTrack == 0 ? $"、AccurateRip 一致 {arOk} 曲" : "") +
                          (warn > 0 ? $"、要確認 {warn} 曲" : "") + (failed > 0 ? $"、失敗 {failed} 曲" : "") +
                          (done.Count > 0 ? " — ライブラリに追加しました" : "");
        LastLog = null;
        if (CkLog.IsChecked == true && log.Count > 0)
        {
            try { LastLog = WriteLog(log, format, verify, offset, offsetKnown, ar, arOk, warn, failed, cancelled, took); }
            catch (Exception ex) { StatusText.Text += $" (ログを保存できませんでした: {ex.Message})"; }
        }
        if (done.Count > 0) Ripped?.Invoke(done, library);
        if (!cancelled && failed == 0 && warn == 0 && CkEject.IsChecked == true) Eject_Click(this, new());
    }

    // ================= 取り込みログ =================

    private sealed record LogEntry(RipRow Row, string Path, CdTrack Track, RipTrackResult Result, (int Matched, int Total)? Ar, uint ArV1, uint ArV2, double Speed);

    /// <summary>最後に保存したログのパス (検証用)。</summary>
    internal string? LastLog { get; private set; }

    /// <summary>アルバムのフォルダに「アルバム名.log」を保存する (整頓・仕訳ではアルバムと一緒に移動します)。</summary>
    private string WriteLog(List<LogEntry> log, RipFormat format, bool verify, int offset, bool offsetKnown, ArData? ar, int arOk, int warn, int failed, bool cancelled, TimeSpan took)
    {
        var folder = Path.GetDirectoryName(log[0].Path)!;
        var album = AlbumBox.Text.Trim();
        var name = Organizer.Sanitize(album == "" ? "取り込みログ" : album);
        var file = Path.Combine(folder, name + ".log");
        for (var k = 2; File.Exists(file); k++) file = Path.Combine(folder, $"{name} ({k}).log");
        static string Time(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 10:00}";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"TuneShelf {Http.AppVersion} — CD 取り込みログ");
        sb.AppendLine($"日時: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine($"アルバム: {album}");
        sb.AppendLine($"アーティスト: {AlbumArtistBox.Text.Trim()}");
        sb.AppendLine($"年 / ジャンル: {YearBox.Text.Trim()} / {GenreBox.Text.Trim()}   ディスク {DiscBox.Text.Trim()}/{DiscCountBox.Text.Trim()}");
        if (_current != null) sb.AppendLine($"曲情報の取得元: {_current.Source} ({_current.Id})");
        sb.AppendLine();
        sb.AppendLine($"ドライブ: {Drive} {_model}");
        sb.AppendLine($"読み取りオフセット: {offset:+0;-0;0} サンプル" + (offsetKnown ? (_offsetSource != "" ? $" ({_offsetSource})" : "") : " (未設定)"));
        sb.AppendLine($"確認読み: {(verify ? "あり (2 回読んで比較、違う部分は一致するまで読み直し)" : "なし")}");
        sb.AppendLine($"形式: {RipFormats.Display(format)}");
        if (_arIds != null) sb.AppendLine($"ディスク ID: freedb {_arIds.Cddb:x8} / AccurateRip {_arIds.Id1:x8}-{_arIds.Id2:x8}" + (ar != null ? $" (登録あり: {ar.Pressings.Count} 種類のプレス)" : " (未登録)"));
        sb.AppendLine($"目次: " + string.Join(" ", _tracks.Select(t => $"{t.Number}:{t.StartLba}{(t.IsAudio ? "" : "(data)")}")) + $" 終わり:{_audioEnd}");
        sb.AppendLine();
        foreach (var e in log)
        {
            var r = e.Result;
            sb.AppendLine($"トラック {e.Row.Number:00}  {e.Row.Title}" + (e.Row.Artist != "" ? $" / {e.Row.Artist}" : ""));
            sb.AppendLine($"  ファイル: {e.Path}");
            sb.AppendLine($"  長さ: {Time(e.Track.Length)}   読み取り速度: 約 {e.Speed:F1} 倍速");
            sb.AppendLine($"  コピー CRC: {r.CopyCrc:X8}" + (r.TestCrc is { } tc ? $"   確認 CRC: {tc:X8}" + (tc == r.CopyCrc ? "" : " (違い → 読み直して修正)") : ""));
            if (r.Fixed > 0 || r.Suspicious > 0 || r.ReadErrors > 0)
                sb.AppendLine($"  読み直して修正: {r.Fixed} か所   一致しなかった部分: {r.Suspicious} か所   読めなかったセクター: {r.ReadErrors}");
            if (e.Ar is { } m)
                sb.AppendLine($"  AccurateRip: v1 {e.ArV1:X8} / v2 {e.ArV2:X8} → " + (m.Matched > 0 ? $"一致 (信頼度 {m.Matched} / DB {m.Total})" : $"不一致 (DB {m.Total})"));
            sb.AppendLine();
        }
        sb.AppendLine((cancelled ? "途中で中止しました。" : "") + $"{log.Count} 曲を取り込みました ({Time(took)})" +
                      (ar != null ? $"。AccurateRip 一致 {arOk} / {log.Count} 曲" : "。AccurateRip 未登録のため照合なし") +
                      (warn > 0 ? $"。要確認 {warn} 曲" : "") + (failed > 0 ? $"。失敗 {failed} 曲" : "") + "。");
        if (warn == 0 && failed == 0 && !cancelled) sb.AppendLine("エラーはありませんでした。");
        File.WriteAllText(file, sb.ToString(), new System.Text.UTF8Encoding(true));
        return file;
    }
}
