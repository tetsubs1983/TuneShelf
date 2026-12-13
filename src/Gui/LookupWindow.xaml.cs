using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

public partial class LookupWindow : ToolWindow
{
    private readonly List<TrackRow> _rows;
    private readonly List<LocalTrack> _local;
    private readonly AppSettings _settings;
    private CancellationTokenSource? _cts;
    private ReleaseCandidate? _current;
    private int[] _map = [];
    private readonly Dictionary<string, byte[]> _artCache = new();

    /// <summary>反映後のタグ (行ごと)。</summary>
    public List<(TrackRow Row, TrackTags Tags)>? Result { get; private set; }
    public byte[]? ArtworkResult { get; private set; }

    public sealed record MapRow(string FileName, string NewNo, string NewTitle, string NewArtist, string LengthDiff);

    /// <summary>「反映したら仕訳する」を表示する (メイン画面から開いたときだけ。一括取得の「選び直す」では出さない)。</summary>
    public bool OfferOrganize
    {
        get => CkOrganize.Visibility == Visibility.Visible;
        set => CkOrganize.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
    public bool OrganizeChecked => OfferOrganize && CkOrganize.IsChecked == true;

    public LookupWindow(List<TrackRow> rows, AppSettings settings)
    {
        InitializeComponent();
        _rows = rows; _settings = settings;
        CkOrganize.IsChecked = settings.OrganizeAfterLookup;
        _local = rows.Select(r => new LocalTrack(r.Tags.Clone(), r.File.Duration, System.IO.Path.GetFileNameWithoutExtension(r.FileName))).ToList();

        var artist = rows.Select(LibraryTree.ArtistOf).GroupBy(a => a).OrderByDescending(g => g.Count()).First().Key;
        if (artist.StartsWith('(')) artist = "";
        var album = rows.Select(r => r.Album).GroupBy(a => a).OrderByDescending(g => g.Count()).First().Key;
        if (album == "") album = System.IO.Path.GetFileName(rows[0].Folder); // アルバム名が無ければフォルダ名で
        ArtistBox.Text = artist; AlbumBox.Text = album;

        CountryBox.Text = settings.ITunesCountry;
        CountryBox.SelectedIndex = Math.Max(0, new[] { "JP", "US", "GB", "KR" }.ToList().IndexOf(settings.ITunesCountry));
        var src = SourceBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == settings.LookupSource);
        SourceBox.SelectedItem = src ?? SourceBox.Items[0];
        Title = $"DB から曲情報を取得 — {rows.Count} 曲";
        Closed += (_, _) => _cts?.Cancel();
        Loaded += (_, _) => { if (SourceKey is "iTunes" or "MusicBrainz" && (artist != "" || album != "")) Search_Click(this, new()); };
    }

    private string SourceKey => (SourceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "iTunes";
    private string Country => (CountryBox.SelectedItem as ComboBoxItem)?.Content as string ?? "JP";

    private void SourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded && SourceBox.SelectedItem == null) return;
        var key = SourceKey;
        var text = key is "iTunes" or "MusicBrainz";
        ArtistBox.Visibility = AlbumBox.Visibility = ArtistLabel.Visibility = AlbumLabel.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        DriveBox.Visibility = key == "Drive" ? Visibility.Visible : Visibility.Collapsed;
        CountryBox.IsEnabled = key == "iTunes";
        if (key == "Drive")
        {
            DriveBox.ItemsSource = DiscToc.CdDrives().ToList();
            DriveBox.SelectedIndex = 0;
        }
        SourceHint.Text = key switch
        {
            "iTunes" => "iPhone で表示される表記に合わせたいときにおすすめ。ジャンルは Apple の分類 (J-Pop、アニメ など) になります。",
            "MusicBrainz" => "MusicBrainz にはジャンル情報が少ないアルバムもあります。アートワークは Cover Art Archive から取得します。",
            "MBToc" or "Gnudb" => $"選択中の {_rows.Count} 曲の長さから CD の目次 (TOC) を推定して検索します。CD の全曲が選択されていて、曲順 (トラック番号またはファイル名順) が正しい必要があります。FLAC/WAV/ALAC が最も正確です。",
            "Drive" => DiscToc.CdDrives().Any() ? "取り込み元の CD をドライブに入れてから検索してください。" : "CD ドライブが見つかりません。",
            _ => "",
        };
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _settings.LookupSource = SourceKey;
        if (SourceKey == "iTunes") _settings.ITunesCountry = Country;
        SearchButton.IsEnabled = false;
        ResultGrid.ItemsSource = null; ClearDetail();
        ResultHint.Text = "検索中..."; ResultHint.Visibility = Visibility.Visible;
        StatusText.Text = "";
        try
        {
            var artist = ArtistBox.Text.Trim(); var album = AlbumBox.Text.Trim();
            List<ReleaseCandidate> list;
            switch (SourceKey)
            {
                case "iTunes": list = await ITunes.SearchAsync(artist, album, Country, ct); break;
                case "MusicBrainz": list = await MusicBrainz.SearchAsync(artist, album, _rows.Count, ct); break;
                case "MBToc": list = await MusicBrainz.LookupTocAsync(EstimatedToc(), ct); break;
                case "Gnudb": list = await Gnudb.QueryAsync(EstimatedToc(), ct); break;
                case "Drive":
                    var drive = DriveBox.SelectedItem as string ?? throw new InvalidOperationException("CD ドライブが見つかりません");
                    var toc = await Task.Run(() => DiscToc.ReadFromDrive(drive), ct);
                    StatusText.Text = $"CD: {toc.Count} トラック、ディスク ID {toc.CddbId}";
                    list = await MusicBrainz.LookupTocAsync(toc, ct);
                    try { list.AddRange(await Gnudb.QueryAsync(toc, ct)); } catch (Exception ex) when (ex is not OperationCanceledException) { StatusText.Text += $"  (CDDB: {ex.Message})"; }
                    break;
                default: list = []; break;
            }
            foreach (var c in list) c.Score = Matcher.Score(_local, c, artist, album);
            list = list.OrderByDescending(c => c.Score).ToList();
            ResultGrid.ItemsSource = list;
            ResultHint.Text = list.Count == 0 ? NoResultHint() : "";
            ResultHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (list.Count > 0) ResultGrid.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ResultHint.Text = "検索できませんでした:\n" + ex.Message;
            ResultHint.Visibility = Visibility.Visible;
        }
        finally { SearchButton.IsEnabled = true; }
    }

    private string NoResultHint() => SourceKey switch
    {
        "MBToc" or "Gnudb" => "一致する CD が見つかりませんでした。\n曲がそろっているか、別の検索先 (iTunes / MusicBrainz の文字検索) を試してください。",
        _ => "見つかりませんでした。\nアルバム名を短くする、英語/日本語表記を変えるなどして再検索してください。",
    };

    /// <summary>選択曲の長さから TOC を推定 (ディスク → トラック番号 → ファイル名の順に並べる)。</summary>
    private DiscToc EstimatedToc()
    {
        var ordered = _rows.OrderBy(r => r.DiscNo).ThenBy(r => r.TrackNo == 0 ? int.MaxValue : r.TrackNo).ThenBy(r => r.FileName, NaturalComparer.Instance).ToList();
        if (ordered.Select(r => r.DiscNo).Distinct().Count() > 1)
            throw new InvalidOperationException("複数のディスクが含まれています。1 枚ずつ選択して検索してください。");
        if (ordered.Any(r => r.File.Duration <= TimeSpan.Zero)) throw new InvalidOperationException("長さを取得できない曲があります");
        return DiscToc.FromDurations(ordered.Select(r => r.File.Duration));
    }

    private async void ResultGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultGrid.SelectedItem is not ReleaseCandidate c) { ClearDetail(); return; }
        _current = c;
        ShowDetail(c);
        if (c.Detailed) return;
        DetailInfo.Text = "曲目を取得中...";
        ApplyButton.IsEnabled = false;
        try
        {
            var ct = _cts?.Token ?? CancellationToken.None;
            switch (c.Source)
            {
                case "iTunes": await ITunes.FillDetailsAsync(c, Country, ct, ArtistBox.Text.Trim()); break;
                case "MusicBrainz": await MusicBrainz.FillDetailsAsync(c, ct); break;
                case "gnudb": await Gnudb.FillDetailsAsync(c, ct); break;
            }
            c.Score = Matcher.Score(_local, c, ArtistBox.Text.Trim(), AlbumBox.Text.Trim());
            ResultGrid.Items.Refresh();
            if (_current == c) ShowDetail(c);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (_current == c) DetailInfo.Text = "曲目を取得できませんでした: " + ex.Message; }
    }

    private void ClearDetail()
    {
        _current = null;
        DetailTitle.Text = ""; DetailInfo.Text = ""; DetailArt.Source = null; DetailArtHint.Text = "";
        MapGrid.ItemsSource = null; ApplyButton.IsEnabled = false;
    }

    private void ShowDetail(ReleaseCandidate c)
    {
        DetailTitle.Text = $"{c.Title}\n{c.Artist}";
        var info = new List<string>();
        if (c.Year != "") info.Add(c.Year);
        if (c.Genre != "") info.Add("ジャンル: " + c.Genre);
        if (c.TrackCount > 0) info.Add($"{c.TrackCount} 曲" + (c.DiscCount > 1 ? $" / {c.DiscCount} 枚組" : ""));
        if (c.Country != "") info.Add(c.Country);
        if (c.Label != "") info.Add(c.Label);
        if (c.IsCompilation) info.Add("コンピレーション");
        info.Add(c.Source);
        DetailInfo.Text = string.Join("  ·  ", info);
        if (c.Tracks.Count > 0 && c.Tracks.Count != _rows.Count)
            DetailInfo.Text += $"\n※ 曲数が違います (DB {c.Tracks.Count} 曲 / 選択 {_rows.Count} 曲)。対応を確認してください。";
        LoadArt(c);
        UpdateMap();
    }

    private async void LoadArt(ReleaseCandidate c)
    {
        DetailArt.Source = null;
        var url = c.ArtworkThumbUrl ?? c.ArtworkUrl;
        if (url == null) { DetailArtHint.Text = c.Detailed ? "画像なし" : ""; return; }
        DetailArtHint.Text = "読み込み中";
        try
        {
            if (!_artCache.TryGetValue(url, out var bytes)) _artCache[url] = bytes = await Http.GetBytesAsync(url, _cts?.Token ?? default);
            if (_current != c) return;
            DetailArt.Source = Artwork.Thumbnail(bytes, 240);
            DetailArtHint.Text = "";
        }
        catch { if (_current == c) DetailArtHint.Text = "画像なし"; }
    }

    private void Map_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) UpdateMap(); }

    private void UpdateMap()
    {
        var c = _current;
        if (c == null || c.Tracks.Count == 0) { MapGrid.ItemsSource = null; ApplyButton.IsEnabled = c is { Detailed: true }; return; }
        if (MapOrder.IsChecked == true)
        {
            var order = Enumerable.Range(0, _local.Count).OrderBy(i => _local[i].FileName, NaturalComparer.Instance).ToList();
            _map = Enumerable.Repeat(-1, _local.Count).ToArray();
            for (var k = 0; k < order.Count && k < c.Tracks.Count; k++) _map[order[k]] = k;
        }
        else _map = Matcher.Map(_local, c);

        var rows = Enumerable.Range(0, _local.Count).Select(i =>
        {
            var t = _map[i] >= 0 ? c.Tracks[_map[i]] : null;
            var diff = t != null && t.Length > TimeSpan.Zero && _local[i].Duration > TimeSpan.Zero ? (t.Length - _local[i].Duration).TotalSeconds : double.NaN;
            return (Order: t == null ? int.MaxValue : t.Disc * 1000 + t.Number, Row: new MapRow(
                _local[i].FileName,
                t == null ? "—" : c.DiscCount > 1 ? $"{t.Disc}-{t.Number}" : t.Number.ToString(),
                t?.Title ?? "(対応なし: 変更しません)",
                t?.Artist ?? "",
                double.IsNaN(diff) ? "" : Math.Abs(diff) < 1 ? "一致" : $"{diff:+0;-0}秒"));
        }).OrderBy(x => x.Order).Select(x => x.Row).ToList();
        MapGrid.ItemsSource = rows;
        ApplyButton.IsEnabled = c.Detailed;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var c = _current;
        if (c == null) return;
        var parts = ApplyParts.None;
        if (CkTitle.IsChecked == true) parts |= ApplyParts.Titles;
        if (CkArtist.IsChecked == true) parts |= ApplyParts.Artists;
        if (CkAlbum.IsChecked == true) parts |= ApplyParts.Album;
        if (CkAlbumArtist.IsChecked == true) parts |= ApplyParts.AlbumArtist;
        if (CkYear.IsChecked == true) parts |= ApplyParts.Year;
        if (CkGenre.IsChecked == true) parts |= ApplyParts.Genre;
        if (CkNumbers.IsChecked == true) parts |= ApplyParts.Numbers;
        if (CkCompilation.IsChecked == true) parts |= ApplyParts.Compilation;

        var rel = c;
        if (rel.IsCompilation && rel.Artist.Equals("Various Artists", StringComparison.OrdinalIgnoreCase)) rel.Artist = _settings.VariousArtistsName;

        Result = _rows.Select((r, i) => (r, Matcher.Apply(r.Tags, rel, i < _map.Length && _map[i] >= 0 ? rel.Tracks[_map[i]] : null, parts))).ToList();

        if (CkArtwork.IsChecked == true && rel.ArtworkUrl != null)
        {
            ApplyButton.IsEnabled = false;
            StatusText.Text = "アートワークをダウンロード中...";
            try { ArtworkResult = await Http.GetBytesAsync(rel.ArtworkUrl, _cts?.Token ?? default); }
            catch (Exception ex)
            {
                // 大きいサイズが無い場合は縮小版で再挑戦
                try { if (rel.ArtworkThumbUrl != null) ArtworkResult = await Http.GetBytesAsync(rel.ArtworkThumbUrl.Replace("-250", "-500"), default); }
                catch { }
                if (ArtworkResult == null && MessageBox.Show(this, "アートワークを取得できませんでした (" + ex.Message + ")。\nタグだけ反映しますか？", "TuneShelf", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                { ApplyButton.IsEnabled = true; StatusText.Text = ""; return; }
            }
        }
        if (OfferOrganize) _settings.OrganizeAfterLookup = CkOrganize.IsChecked == true;
        DialogResult = true;
    }
}
