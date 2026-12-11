using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TuneShelf.Core;

namespace TuneShelf.Gui;

public partial class FileNameWindow : ToolWindow
{
    private readonly List<TrackRow> _rows;
    public List<(TrackRow Row, Dictionary<TagField, string> Values)>? Result { get; private set; }

    public FileNameWindow(List<TrackRow> rows)
    {
        InitializeComponent();
        _rows = rows;
        PatternBox.ItemsSource = TagTools.FileNamePatterns;
        // 最初にいちばん多くのファイルに合うパターンを選ぶ
        PatternBox.Text = TagTools.FileNamePatterns
            .OrderByDescending(p => rows.Count(r => TagTools.ParseFileName(p, Path.GetFileNameWithoutExtension(r.FileName)) != null))
            .First();
        PatternBox.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdatePreview()));
        PatternBox.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(UpdatePreview);
        UpdatePreview();
    }

    private List<(TrackRow, Dictionary<TagField, string>)> Parse() =>
        _rows.Select(r => (r, TagTools.ParseFileName(PatternBox.Text, Path.GetFileNameWithoutExtension(r.FileName))))
             .Where(x => x.Item2 != null).Select(x => (x.r, x.Item2!)).ToList();

    private void UpdatePreview()
    {
        var parsed = Parse();
        var fields = parsed.SelectMany(p => p.Item2.Keys).Distinct().OrderBy(f => f).ToList();
        var dt = new DataTable();
        dt.Columns.Add("ファイル名");
        foreach (var f in fields) dt.Columns.Add(TrackTags.DisplayName(f));
        var map = parsed.ToDictionary(p => p.Item1, p => p.Item2);
        foreach (var r in _rows)
        {
            var row = dt.NewRow();
            row[0] = r.FileName;
            if (map.TryGetValue(r, out var v)) for (var i = 0; i < fields.Count; i++) row[i + 1] = v.TryGetValue(fields[i], out var s) ? s : "";
            else if (fields.Count > 0) row[1] = "(パターンに合いません)";
            dt.Rows.Add(row);
        }
        Preview.ItemsSource = dt.DefaultView;
        StatusText.Text = $"{parsed.Count} / {_rows.Count} 曲がパターンに一致";
        OkButton.IsEnabled = parsed.Count > 0;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result = Parse();
        DialogResult = true;
    }
}
