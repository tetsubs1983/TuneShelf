using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

/// <summary>ジャンル (サブ) → 親ジャンルの対応を確認・修正する画面。</summary>
public partial class GenreMapWindow : ToolWindow
{
    public sealed class GenreItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public required string Genre { get; init; }
        public required string Key { get; init; }
        public int Count { get; init; }
        private static readonly List<string> _choices = GenreTaxonomy.Parents.ToList();
        public List<string> Choices => _choices;
        internal AppSettings Settings = null!;

        public string Parent
        {
            get => GenreTaxonomy.ParentOf(Genre);
            set
            {
                var v = (value ?? "").Trim();
                // 自動の判定と同じなら手動指定は不要。空なら手動指定を解除
                Settings.GenreOverrides.Remove(Key);
                if (v != "" && v != GenreTaxonomy.ParentOf(Genre)) Settings.GenreOverrides[Key] = v;
                Settings.Save();
                Refresh();
            }
        }

        public string SourceText => GenreTaxonomy.Explain(Genre).Source switch
        {
            GenreTaxonomy.Source.Manual => "手動",
            GenreTaxonomy.Source.Web => "ネット",
            GenreTaxonomy.Source.Table => "内蔵の対応表",
            GenreTaxonomy.Source.Keyword => "名前から推定",
            _ => "不明 → Other",
        };

        public string Path => GenreWeb.Get(Genre) is { } r
            ? (r.Weak && GenreTaxonomy.Explain(Genre).Source != GenreTaxonomy.Source.Web ? r.Path + " (広すぎるため内蔵の判定を優先)" : r.Path)
            : "(ネットのジャンル情報がありません)";

        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
    }

    private readonly AppSettings _settings;
    private readonly List<GenreItem> _items;
    private readonly ICollectionView _view;
    private CancellationTokenSource? _cts;

    /// <summary>手動の指定やネットの結果が変わった (ツリーの作り直しが必要)。</summary>
    public bool Changed { get; private set; }

    public GenreMapWindow(IEnumerable<string> genres, AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        var spellings = GenreTaxonomy.BuildSpellings(genres);
        _items = genres.Where(g => g != "").GroupBy(g => GenreTaxonomy.SpellingKey(GenreTaxonomy.Canonical(g, spellings)))
            .Select(g => new GenreItem { Genre = GenreTaxonomy.Canonical(g.First(), spellings), Key = g.Key, Count = g.Count(), Settings = settings })
            .OrderBy(i => i.Parent, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Genre, StringComparer.OrdinalIgnoreCase).ToList();
        _view = CollectionViewSource.GetDefaultView(_items);
        GenreGrid.ItemsSource = _view;
        CkWeb.IsChecked = settings.GenreFromWeb;
        Closing += (_, _) => _cts?.Cancel();
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var bySource = _items.GroupBy(i => i.SourceText).ToDictionary(g => g.Key, g => g.Count());
        var parents = _items.Select(i => i.Parent).Distinct().Count();
        SummaryText.Text = $"ジャンル {_items.Count} 種類 → 親ジャンル {parents} 種類　(" +
            string.Join(" / ", bySource.Select(kv => $"{kv.Key} {kv.Value}")) + ")" +
            (GenreWeb.GenreCount > 0 ? $"　ネットのジャンル情報: Wikidata {GenreWeb.GenreCount:N0} ジャンル ({GenreWeb.Fetched.ToLocalTime():yyyy/MM/dd} 取得)" : "");
    }

    private void CkWeb_Click(object sender, RoutedEventArgs e) { _settings.GenreFromWeb = CkWeb.IsChecked == true; _settings.Save(); }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var f = FilterBox.Text.Trim();
        _view.Filter = f == "" ? null : o => o is GenreItem i && (i.Genre.Contains(f, StringComparison.OrdinalIgnoreCase) || i.Parent.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    private async void Lookup_Click(object sender, RoutedEventArgs e)
    {
        _cts = new CancellationTokenSource();
        LookupButton.IsEnabled = ResetButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible; Progress.IsIndeterminate = true;
        try { await GenreWeb.UpdateAsync(new Progress<string>(s => SummaryText.Text = s), _cts.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MessageBox.Show(this, "ネットから取得できませんでした: " + ex.Message, "ジャンルの分類"); }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            LookupButton.IsEnabled = ResetButton.IsEnabled = true;
            foreach (var i in _items) i.Refresh();
            Changed = true;
            UpdateSummary();
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in GenreGrid.SelectedItems.Cast<GenreItem>()) { _settings.GenreOverrides.Remove(i.Key); i.Refresh(); }
        _settings.Save(); Changed = true; UpdateSummary();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        Changed = true; // 手動の変更はその場で保存済み。ツリーを作り直してもらう
        base.OnClosed(e);
    }
}
