using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

/// <summary>
/// タグの復旧: 重複 (同じ音声) の検出と、音声指紋 (AcoustID) / 曲の長さ (MusicBrainz・iTunes) による本当のタグの特定。
/// 結果を表で確認し、チェックした曲だけ反映する (反映後も保存するまではファイルは変わらない)。
/// </summary>
public partial class RecoverWindow : ToolWindow
{
    private static readonly Brush Ok = new SolidColorBrush(Color.FromRgb(0x22, 0xA3, 0x55));
    private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(0xD0, 0x80, 0x00));
    private static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xD0, 0x40, 0x40));
    private static readonly Brush Dup = new SolidColorBrush(Color.FromRgb(0x60, 0x90, 0xD0));

    private readonly List<RecoveryItem> _items;
    private readonly AppSettings _settings;
    private readonly List<Row> _rows;
    private CancellationTokenSource? _cts;

    /// <summary>反映する曲 (タグ・アートワーク)。</summary>
    public List<(RecoveryItem Item, byte[]? Art)>? ApplyResult { get; private set; }
    /// <summary>「_未整理\重複」へ移す重複。</summary>
    public List<RecoveryItem> MoveDuplicates { get; } = [];
    public bool SortAfter => CkSort.IsChecked == true;
    /// <summary>仕訳しないときに、保存してファイル名をタグから付け直す (仕訳する場合は仕訳でファイル名も付け直される)。</summary>
    public bool RenameAfter => CkSort.IsChecked != true && CkRename.IsChecked == true;

    public RecoverWindow(List<RecoveryItem> items, AppSettings settings)
    {
        InitializeComponent();
        _items = items;
        _settings = settings;
        _rows = items.Select(i => new Row(i)).ToList();
        ResultGrid.ItemsSource = _rows;
        KeyBox.Text = settings.AcoustIdKey ?? "";
        var ff = Ffmpeg.Find();
        FfmpegText.Text = ff != null ? "音声指紋の計算: ffmpeg あり" : "音声指紋の計算には ffmpeg が必要です (見つかりません)";
        FfmpegText.Foreground = ff != null ? Ok : Bad;
        IntroText.Text = $"{items.Count} 曲について、同じ音声のファイル (重複) を見つけ、音声指紋と曲の長さから本当の曲名・アーティスト・アルバム・番号を調べます。" +
                         "ファイルの今のタグやファイル名が間違っていても特定できます。結果を確認して、チェックした曲だけ反映します。";
        StatusText.Text = "「調べる」で開始します。";
        void SyncRename() => CkRename.IsEnabled = CkSort.IsChecked != true;
        CkSort.Click += (_, _) => SyncRename();
        SyncRename();
        Closing += (_, e) =>
        {
            if (_cts != null && MessageBox.Show(this, "調べている途中です。中止して閉じますか？", "タグの復旧", MessageBoxButton.OKCancel) != MessageBoxResult.OK) e.Cancel = true;
            else _cts?.Cancel();
        };
    }

    private void GetKey_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(AcoustId.RegisterUrl) { UseShellExecute = true }); } catch { }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { _cts.Cancel(); return; }
        var key = KeyBox.Text.Trim();
        _settings.AcoustIdKey = key == "" ? null : key;
        _settings.Save();
        if (key == "" && CkDuration.IsChecked != true && CkDup.IsChecked != true) { StatusText.Text = "調べる方法がありません。API キーを入れるか、チェックを入れてください。"; return; }

        var o = new RecoveryOptions
        {
            FindDuplicates = CkDup.IsChecked == true,
            AcoustIdKey = key == "" ? null : key,
            DurationFallback = CkDuration.IsChecked == true,
            Country = _settings.ITunesCountry,
        };
        foreach (var it in _items) { it.DuplicateOf = null; it.Matches = []; it.Chosen = null; it.Proposed = null; it.Release = null; it.Method = ""; it.Error = null; it.Confidence = 0; }
        _cts = new CancellationTokenSource();
        StartButton.Content = "中止";
        ApplyButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible; Progress.IsIndeterminate = true;
        var progress = new Progress<(int Done, int Total, string Text)>(p =>
        {
            StatusText.Text = p.Text;
            if (p.Total > 0) { Progress.IsIndeterminate = false; Progress.Maximum = p.Total; Progress.Value = p.Done; }
            else Progress.IsIndeterminate = true;
        });
        string? error = null;
        try { await TagRecovery.RunAsync(_items, o, progress, _cts.Token); }
        catch (OperationCanceledException) { error = "中止しました (途中までの結果を表示しています)"; }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            _cts = null;
            StartButton.Content = "調べ直す";
            Progress.Visibility = Visibility.Collapsed;
        }
        foreach (var r in _rows) r.Refresh(o.FindDuplicates && CkMoveDup.IsChecked == true);
        ResultGrid.Items.Refresh();
        int dups = _items.Count(i => i.DuplicateOf != null), found = _items.Count(i => i.Proposed != null), changed = _rows.Count(r => r.Changed);
        StatusText.Text = (error != null ? error + " — " : "") +
            $"重複 {dups} 曲 / 特定できた曲 {found} 曲 (うちタグが変わる曲 {changed} 曲) / 見つからない曲 {_items.Count(i => i.DuplicateOf == null && i.Proposed == null)} 曲。" +
            "確からしさの低い曲はチェックが外れています。内容を見てチェックを入れてください。";
        ApplyButton.IsEnabled = _rows.Any(r => r.Include);
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var take = _rows.Where(r => r.Include).ToList();
        MoveDuplicates.Clear();
        MoveDuplicates.AddRange(take.Where(r => r.Item.DuplicateOf != null).Select(r => r.Item));
        var tags = take.Where(r => r.Item.DuplicateOf == null && r.Item.Proposed != null).ToList();
        var result = new List<(RecoveryItem, byte[]?)>();
        var arts = new Dictionary<string, byte[]?>();
        if (CkArtwork.IsChecked == true)
        {
            ApplyButton.IsEnabled = false;
            StatusText.Text = "アートワークを取得しています...";
            foreach (var rel in tags.Select(r => r.Item.Release).Where(x => x?.ArtworkUrl != null).DistinctBy(x => x!.ArtworkUrl))
            {
                byte[]? img = null;
                try { img = await Http.GetBytesAsync(rel!.ArtworkUrl!, default); }
                catch { try { if (rel!.ArtworkThumbUrl != null) img = await Http.GetBytesAsync(rel.ArtworkThumbUrl, default); } catch { } }
                arts[rel!.ArtworkUrl!] = img;
            }
        }
        foreach (var r in tags)
            result.Add((r.Item, r.Item.Release?.ArtworkUrl is { } u && arts.TryGetValue(u, out var a) ? a : null));
        ApplyResult = result;
        DialogResult = true;
    }

    /// <summary>表の 1 行。</summary>
    private sealed class Row(RecoveryItem item) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public RecoveryItem Item { get; } = item;
        public string Path => Item.Path;
        public string FileName => System.IO.Path.GetFileName(Item.Path);
        public string Folder => System.IO.Path.GetDirectoryName(Item.Path) ?? "";

        private bool _include;
        public bool Include { get => _include; set { _include = value; PropertyChanged?.Invoke(this, new(nameof(Include))); } }

        public string CurrentLine1 => Line1(Item.Current);
        public string CurrentLine2 => Line2(Item.Current);
        public string NewLine1 => Item.DuplicateOf != null ? "(重複)" : Item.Proposed != null ? Line1(Item.Proposed) : "";
        public string NewLine2 => Item.DuplicateOf != null ? "残すファイル: " + System.IO.Path.GetFileName(Item.DuplicateOf.Path) : Item.Proposed != null ? Line2(Item.Proposed) : "";
        public int Confidence => Item.Confidence;
        public string ConfidenceText => Item.DuplicateOf != null ? "同じ音声" : Item.Proposed != null ? $"{Item.Confidence}%" : "";
        public string Status { get; private set; } = "";
        public Brush StatusBrush { get; private set; } = Brushes.Gray;
        /// <summary>タグが今と変わる。</summary>
        public bool Changed => Item.Proposed != null && !Item.Proposed.SameAs(Item.Current);

        public void Refresh(bool moveDuplicates)
        {
            if (Item.DuplicateOf != null && TagRecovery.IsInDuplicateFolder(Item.Path))
            {
                Status = "重複 (すでに「_未整理\\重複」にあります)";
                StatusBrush = Brushes.Gray; Include = false;
            }
            else if (Item.DuplicateOf != null)
            {
                Status = "重複 — " + (moveDuplicates ? "「_未整理\\重複」へ移します" : "チェックを入れると「_未整理\\重複」へ移します");
                StatusBrush = Dup; Include = moveDuplicates;
            }
            else if (Item.Proposed != null)
            {
                var ok = Item.Confidence >= (Item.Method.StartsWith("音声指紋") ? 60 : 70);
                Status = Item.Method + (Changed ? "" : " (今のタグのまま)") + (ok ? "" : " — 確からしさが低いので確認してください");
                StatusBrush = ok ? Ok : Warn; Include = ok && Changed;
            }
            else
            {
                Status = Item.Method == "" ? "見つかりません" : Item.Method;
                StatusBrush = Bad; Include = false;
            }
            foreach (var p in new[] { nameof(Status), nameof(StatusBrush), nameof(NewLine1), nameof(NewLine2), nameof(ConfidenceText) })
                PropertyChanged?.Invoke(this, new(p));
        }

        private static string Line1(TrackTags t)
        {
            var no = t[TagField.Track] != "" ? (t[TagField.Disc] is { Length: > 0 } d && d != "1" ? d + "-" : "") + t[TagField.Track].PadLeft(2, '0') + " " : "";
            return no + (t[TagField.Title] == "" ? "(曲名なし)" : t[TagField.Title]) + (t[TagField.Artist] != "" ? " — " + t[TagField.Artist] : "");
        }

        private static string Line2(TrackTags t) =>
            string.Join(" / ", new[] { t[TagField.Album], t[TagField.AlbumArtist], t[TagField.Year], t[TagField.Genre] }.Where(s => s != "")) is { Length: > 0 } s ? s : "(アルバムなし)";
    }
}
