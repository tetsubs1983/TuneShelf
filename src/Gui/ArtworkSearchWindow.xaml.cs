using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

/// <summary>
/// 1 枚のアルバムのアートワークをネットで探す (iTunes・Deezer・Cover Art Archive・Wikipedia・VGMdb・本の表紙)。
/// 候補は一致度の高い順に並べ、画像が取れたものだけを表示する。情報源で絞り込める。
/// </summary>
public partial class ArtworkSearchWindow : ToolWindow
{
    public sealed class Item : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public required ArtworkCandidate Candidate { get; init; }
        public required int Rank { get; init; }
        public string Caption => Candidate.Caption;
        public string Source => $"{Candidate.Source}" + (Candidate.Size > 0 ? $" · {Candidate.Size}px" : "") + $" · 一致 {Candidate.Score * 100:0}%";
        private BitmapSource? _image;
        public BitmapSource? Image { get => _image; set { _image = value; PropertyChanged?.Invoke(this, new(nameof(Image))); } }
    }

    private readonly AppSettings _settings;
    private CancellationTokenSource? _cts;
    private readonly List<Item> _all = [];
    private readonly ObservableCollection<Item> _items = [];
    public byte[]? Result { get; private set; }

    public ArtworkSearchWindow(string artist, string album, AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        ArtistBox.Text = artist.StartsWith('(') ? "" : artist;
        AlbumBox.Text = album;
        Results.ItemsSource = _items;
        SourceBox.Items.Add("すべての情報源");
        foreach (var s in CoverArt.AllSources) SourceBox.Items.Add(s);
        SourceBox.SelectedIndex = 0;
        Closed += (_, _) => _cts?.Cancel();
        Loaded += (_, _) => Search_Click(this, new());
    }

    private string? SourceFilter => SourceBox.SelectedIndex > 0 ? SourceBox.SelectedItem as string : null;

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _all.Clear(); _items.Clear(); OkButton.IsEnabled = false;
        Hint.Text = "検索中... (iTunes・Deezer・Cover Art Archive・Wikipedia・VGMdb・本の表紙)"; SearchButton.IsEnabled = false;
        try
        {
            var list = await CoverArt.SearchAsync(ArtistBox.Text.Trim(), AlbumBox.Text.Trim(), _settings.ITunesCountry, ct);
            Hint.Text = list.Count == 0 ? "見つかりませんでした" : "画像を読み込み中...";
            var tasks = new List<Task>();
            using var gate = new SemaphoreSlim(6);
            for (var i = 0; i < list.Count; i++) tasks.Add(LoadThumb(new Item { Candidate = list[i], Rank = i }, gate, ct));
            await Task.WhenAll(tasks);
            Hint.Text = _all.Count == 0 && list.Count > 0 ? "画像が登録されている候補がありませんでした" : _items.Count == 0 && _all.Count > 0 ? "この情報源の候補はありません" : "";
            StatusText.Text = _all.Count == 0 ? StatusText.Text
                : $"{_all.Count} 件 (" + string.Join("・", _all.GroupBy(i => i.Candidate.Source).Select(g => $"{g.Key} {g.Count()}")) + ")。一致度の高い順です。ダブルクリックで決定";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Hint.Text = "検索できませんでした: " + ex.Message; }
        finally { SearchButton.IsEnabled = true; }
    }

    private async Task LoadThumb(Item item, SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var bytes = await Http.GetBytesAsync(item.Candidate.ThumbUrl, ct);
            var img = Artwork.Thumbnail(bytes, 300);
            if (img == null || ct.IsCancellationRequested) return;
            item.Image = img;
            // 画像が取れたものだけ、一致度の順を保って表示 (Cover Art Archive は未登録が多い)
            var at = _all.FindIndex(x => x.Rank > item.Rank);
            _all.Insert(at < 0 ? _all.Count : at, item);
            if (SourceFilter == null || SourceFilter == item.Candidate.Source)
            {
                var vi = _items.TakeWhile(x => x.Rank < item.Rank).Count();
                _items.Insert(vi, item);
                if (Hint.Text.StartsWith("画像を読み込み中")) Hint.Text = "";
            }
        }
        catch { }
        finally { gate.Release(); }
    }

    private void SourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _items.Clear();
        foreach (var i in _all.Where(i => SourceFilter == null || i.Candidate.Source == SourceFilter)) _items.Add(i);
        Hint.Text = _items.Count == 0 && _all.Count > 0 ? "この情報源の候補はありません" : Hint.Text == "この情報源の候補はありません" ? "" : Hint.Text;
    }

    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e) => OkButton.IsEnabled = Results.SelectedItem != null;

    private void Results_MouseDoubleClick(object sender, MouseButtonEventArgs e) { if (Results.SelectedItem != null) Ok_Click(sender, e); }

    private async void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not Item it) return;
        OkButton.IsEnabled = false;
        StatusText.Text = "高解像度の画像をダウンロード中...";
        Result = await DownloadAsync(it.Candidate, _cts?.Token ?? default);
        if (Result == null) { StatusText.Text = "ダウンロードできませんでした"; OkButton.IsEnabled = true; return; }
        DialogResult = true;
    }

    /// <summary>大きい画像を取る (取れなければ小さい画像)。</summary>
    internal static async Task<byte[]?> DownloadAsync(ArtworkCandidate c, CancellationToken ct)
    {
        foreach (var url in new[] { c.Url, c.ThumbUrl.Replace("-250", "-500"), c.ThumbUrl }.Distinct())
        {
            try
            {
                var b = await Http.GetBytesAsync(url, ct);
                if (Artwork.Inspect(b).Decodable) return b;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }
        return null;
    }
}
