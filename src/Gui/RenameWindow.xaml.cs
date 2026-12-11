using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>
/// ファイル名の復旧: 同じ名前・番号付き (「(2)」) ・「track01」などになってしまったファイルを、タグ (曲名・番号・アーティスト) から付け直す。
/// フォルダは動かさない。同じ名前になる曲には番号を付ける。
/// </summary>
public partial class RenameWindow : ToolWindow
{
    private readonly List<(string Path, TrackTags Tags)> _tracks;
    private readonly AppSettings _settings;
    private List<Row> _rows = [];
    private bool _loading = true;

    /// <summary>変更する項目 (「ファイル名を変更」で確定)。</summary>
    public List<PlanItem>? Result { get; private set; }

    public RenameWindow(List<(string Path, TrackTags Tags)> tracks, AppSettings settings)
    {
        InitializeComponent();
        _tracks = tracks;
        _settings = settings;
        IntroText.Text = $"{tracks.Count} 曲のファイル名を、タグ (曲名・トラック番号・アーティスト) から付け直します。フォルダはそのままです。" +
                         "同じ名前になる曲には (2) などの番号を付けます。曲名の無い曲は変えません。「整頓」→「前回の整頓を元に戻す」で元の名前に戻せます。";
        PresetBox.ItemsSource = Organizer.RenamePresets.Select(p => new { p.Name, p.Template }).ToList();
        var tpl = string.IsNullOrWhiteSpace(settings.RenameTemplate) ? Organizer.RenamePresets[0].Template : settings.RenameTemplate!;
        TemplateBox.Text = tpl;
        PresetBox.SelectedIndex = Array.FindIndex(Organizer.RenamePresets, p => p.Template == tpl);
        _loading = false;
        Refresh();
    }

    private void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PresetBox.SelectedIndex < 0) return;
        TemplateBox.Text = Organizer.RenamePresets[PresetBox.SelectedIndex].Template;
    }

    private void Template_Changed(object sender, TextChangedEventArgs e) { if (!_loading) Refresh(); }
    private void Filter_Click(object sender, RoutedEventArgs e) => ApplyFilter();

    private void Refresh()
    {
        var tpl = TemplateBox.Text.Trim();
        if (tpl == "" || tpl.Contains('\\')) { StatusText.Text = "ファイル名の形を入れてください (フォルダの区切り \\ は使えません)"; OkButton.IsEnabled = false; return; }
        List<PlanItem> plan;
        try { plan = Organizer.PlanRename(_tracks, tpl); }
        catch (Exception ex) { StatusText.Text = ex.Message; OkButton.IsEnabled = false; return; }
        _rows = plan.Select(p => new Row(p)).OrderBy(r => r.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.From, Core.Online.NaturalComparer.Instance).ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        ResultGrid.ItemsSource = CkChangedOnly.IsChecked == true ? _rows.Where(r => r.Changes).ToList() : _rows;
        int change = _rows.Count(r => r.Changes), numbered = _rows.Count(r => r.Item.Status == PlanStatus.Renamed), same = _rows.Count(r => r.Item.Status == PlanStatus.Unchanged),
            skip = _rows.Count(r => r.Item.Status is PlanStatus.Conflict or PlanStatus.Error);
        StatusText.Text = $"変わる曲 {change} 曲" + (numbered > 0 ? $" (うち同じ名前になるため番号付き {numbered} 曲)" : "") + $" / 今のまま {same} 曲" + (skip > 0 ? $" / 変えない曲 {skip} 曲 (曲名なし など)" : "");
        OkButton.IsEnabled = _rows.Any(r => r.Changes && r.Include);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        _settings.RenameTemplate = TemplateBox.Text.Trim();
        _settings.Save();
        Result = _rows.Where(r => r.Changes && r.Include).Select(r => r.Item).ToList();
        DialogResult = true;
    }

    private sealed class Row(PlanItem item) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public PlanItem Item { get; } = item;
        public bool Changes => Item.Status is PlanStatus.Move or PlanStatus.Renamed;
        private bool _include = item.Status is PlanStatus.Move or PlanStatus.Renamed;
        public bool Include { get => _include; set { _include = value; PropertyChanged?.Invoke(this, new(nameof(Include))); } }
        public string From => Path.GetFileName(Item.Source);
        public string To => Changes ? Path.GetFileName(Item.Target) : "";
        public string Folder => Path.GetDirectoryName(Item.Source) ?? "";
        public string Status => Item.Status switch
        {
            PlanStatus.Move => Item.Note is { Length: > 0 } n ? n : "変更",
            PlanStatus.Renamed => "同じ名前の曲があるため番号付き",
            PlanStatus.Unchanged => Item.Note is { Length: > 0 } n2 ? n2 : "今のまま",
            _ => Item.Note ?? "",
        };
    }
}
