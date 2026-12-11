using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>
/// まとめて編集: 選択した曲 (またはツリーで選んだジャンル・アーティスト・アルバムの曲) のアーティスト・アルバム・ジャンルなどを一度に変える。
/// ツリーでアーティストを選んだときは、その名前の部分だけを置き換える「名前の変更・まとめ」もできる。
/// 変更内容は一覧で確認してから反映する (反映後は未保存の変更として青く表示され、Ctrl+Z で戻せる)。
/// </summary>
public partial class BulkEditWindow : ToolWindow
{
    public enum AfterAction { None, Save, SaveAndSort }

    private static readonly TagField[] Fields =
        [TagField.Artist, TagField.AlbumArtist, TagField.Album, TagField.Genre, TagField.Year, TagField.Composer, TagField.Comment];

    private sealed record FieldUi(TagField Field, CheckBox Check, ComboBox Box);
    private sealed record PreviewRow(string Song, string Field, string Old, string New);

    private readonly List<TrackRow> _rows;
    private readonly List<TrackTags> _tags;
    private readonly AppSettings _settings;
    private readonly List<FieldUi> _fields = [];
    private readonly IReadOnlyCollection<string>? _artistNames;
    private bool _loading = true, _pending;

    /// <summary>反映する変更 (曲, 項目, 新しい値)。</summary>
    public List<(TrackRow Row, TagField Field, string Value)> Changes { get; } = [];
    public bool Accepted { get; private set; }
    public AfterAction After => (AfterAction)Math.Max(0, AfterBox.SelectedIndex);

    /// <param name="what">対象の説明 (「選択した曲」「「Rock」」など)。</param>
    /// <param name="focus">最初に入力する項目 (ツリーでジャンル・アルバムを選んだとき)。</param>
    /// <param name="artistNames">ツリーで選んだアーティスト名 (名前の変更・まとめを出す)。</param>
    public BulkEditWindow(List<TrackRow> rows, AppSettings settings, string what, TagField? focus = null, IReadOnlyCollection<string>? artistNames = null)
    {
        InitializeComponent();
        _rows = rows;
        _settings = settings;
        _artistNames = artistNames is { Count: > 0 } ? artistNames : null;
        _tags = rows.Select(r => { var t = new TrackTags(); foreach (var f in TrackTags.AllFields) t[f] = r.Get(f); return t; }).ToList();
        var albums = rows.Select(r => r.Album).Distinct().Count();
        Title = $"まとめて編集 — {what}";
        IntroText.Text = $"{what} の {rows.Count} 曲 (アルバム {albums} 枚) をまとめて編集します。下の一覧で変更内容を確認してから「反映」してください。" +
                         "反映した変更は青いセルで表示され、Ctrl+Z で取り消せます。";
        AfterBox.SelectedIndex = Math.Clamp(settings.BulkEditAfter, 0, 2);

        // 項目ごとの行
        for (var i = 0; i < Fields.Length; i++)
        {
            var f = Fields[i];
            var groups = rows.GroupBy(r => r.Get(f)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
            var items = groups.Where(g => g.Key != "").Select(g => g.Key).ToList();
            if (f == TagField.Genre) items.AddRange(MainWindow.GenreSuggestions.Where(g => !items.Contains(g, StringComparer.CurrentCultureIgnoreCase)));
            var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 4, 3) };
            var label = new TextBlock { Text = TrackTags.DisplayName(f), VerticalAlignment = VerticalAlignment.Center };
            var box = new ComboBox
            {
                IsEditable = true, IsTextSearchEnabled = false, ItemsSource = items, Margin = new Thickness(0, 3, 10, 3),
                Text = groups.Count == 1 ? groups[0].Key : "",
            };
            var info = new TextBlock
            {
                Style = (Style)FindResource("Caption"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Text = groups.Count == 1 ? (groups[0].Key == "" ? "(すべて空)" : "すべて同じ") :
                       $"{groups.Count} 種類の値" + (groups.Any(g => g.Key == "") ? " (空を含む)" : "") + " — ▼ から選べます",
                ToolTip = string.Join("\n", groups.Take(30).Select(g => $"{(g.Key == "" ? "(空)" : g.Key)}  … {g.Count()} 曲")),
            };
            FieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var (el, col) in new (UIElement, int)[] { (check, 0), (label, 1), (box, 2), (info, 3) })
            {
                Grid.SetRow(el, i); Grid.SetColumn(el, col);
                FieldsGrid.Children.Add(el);
            }
            var ui = new FieldUi(f, check, box);
            _fields.Add(ui);
            check.Click += AnyChanged;
            box.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_loading) { check.IsChecked = true; Schedule(); } }));
            box.SelectionChanged += (_, _) => { if (!_loading) { check.IsChecked = true; Schedule(); } };
        }

        // アーティスト名の変更・まとめ
        if (_artistNames != null)
        {
            ArtistPanel.Visibility = Visibility.Visible;
            ArtistFromText.Text = string.Join("、", _artistNames.Select(n => $"「{n}」"));
            ArtistFromText.ToolTip = ArtistFromText.Text;
            var counts = _artistNames.ToDictionary(n => n, n => rows.Count(r => string.Equals(TagTools.MainArtist(LibraryTree.ArtistOf(r)), n, StringComparison.CurrentCultureIgnoreCase)));
            var names = _artistNames.OrderByDescending(n => counts[n]).ToList();
            ArtistBox.ItemsSource = names;
            ArtistBox.Text = names[0];
            CkKeepFeat.IsChecked = true;
            ArtistBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_loading) { CkArtistRename.IsChecked = true; Schedule(); } }));
            ArtistBox.SelectionChanged += (_, _) => { if (!_loading) { CkArtistRename.IsChecked = true; Schedule(); } };
        }

        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _loading = false;
            Control? first = _artistNames != null ? ArtistBox : _fields.FirstOrDefault(x => x.Field == focus)?.Box;
            if (first is ComboBox cb)
            {
                cb.Focus();
                if (cb.Template.FindName("PART_EditableTextBox", cb) is TextBox tb) tb.SelectAll();
            }
            UpdatePreview();
        }, DispatcherPriority.Background);
    }

    private void AnyChanged(object sender, RoutedEventArgs e) => Schedule();

    /// <summary>入力のたびに一覧を作り直さないよう、少しまとめてから更新する。</summary>
    private void Schedule()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.BeginInvoke(() => { _pending = false; UpdatePreview(); }, DispatcherPriority.Background);
    }

    private BulkEditSpec Spec()
    {
        var spec = new BulkEditSpec { KeepFeat = CkKeepFeat.IsChecked == true, ClearSort = CkClearSort.IsChecked == true };
        foreach (var f in _fields.Where(f => f.Check.IsChecked == true)) spec.Set[f.Field] = f.Box.Text.Trim();
        if (_artistNames != null && CkArtistRename.IsChecked == true && ArtistBox.Text.Trim() != "")
        {
            spec.RenameArtistTo = ArtistBox.Text.Trim();
            spec.ArtistNames = _artistNames;
        }
        return spec;
    }

    private List<(int Index, TagField Field, string Old, string New)> Compute() => BulkEdit.Compute(_tags, Spec());

    private void UpdatePreview()
    {
        var changes = Compute();
        const int max = 3000;
        PreviewGrid.ItemsSource = changes.Take(max).Select(c =>
        {
            var r = _rows[c.Index];
            var song = (r.Title != "" ? r.Title : r.FileName) + (r.Artist != "" ? " — " + r.Artist : "");
            return new PreviewRow(song, TrackTags.DisplayName(c.Field), c.Old == "" ? "(空)" : c.Old, c.New == "" ? "(空)" : c.New);
        }).ToList();
        var songs = changes.Select(c => c.Index).Distinct().Count();
        PreviewTitle.Text = changes.Count == 0 ? "変更内容" : $"変更内容 — {songs} 曲 / {changes.Count} 箇所" + (changes.Count > max ? $" (先頭 {max} 箇所を表示)" : "");
        StatusText.Text = changes.Count == 0
            ? (_fields.Any(f => f.Check.IsChecked == true) || CkArtistRename.IsChecked == true ? "今の値と同じなので、変わる曲はありません。" : "変えたい項目に入力するか、▼ から値を選んでください。")
            : $"{songs} 曲のタグが変わります。";
        OkButton.IsEnabled = changes.Count > 0;
    }

    // ---- 検証用 (画面を操作せずに値を入れる) ----
    internal void SetField(TagField f, string value) { var ui = _fields.First(x => x.Field == f); ui.Box.Text = value; ui.Check.IsChecked = true; UpdatePreview(); }
    internal void SetArtistRename(string value) { ArtistBox.Text = value; CkArtistRename.IsChecked = true; UpdatePreview(); }
    internal void Accept() => Ok_Click(this, new RoutedEventArgs());

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var changes = Compute();
        if (changes.Count == 0) return;
        Changes.Clear();
        Changes.AddRange(changes.Select(c => (_rows[c.Index], c.Field, c.New)));
        _settings.BulkEditAfter = AfterBox.SelectedIndex;
        _settings.Save();
        Accepted = true;
        DialogResult = true;
    }
}
