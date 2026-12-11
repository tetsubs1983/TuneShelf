using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TuneShelf.Core;

namespace TuneShelf.Gui;

public partial class OrganizeWindow : ToolWindow
{
    private readonly List<TrackRow> _all, _selected;
    private readonly AppSettings _settings;
    private readonly string? _sourceRoot;
    private List<PlanItem>? _plan;
    private bool _busy;
    public override bool IsBusy => _busy;
    /// <summary>検証用: 確認のメッセージを出さずに実行する。</summary>
    internal bool SkipConfirm { get; set; }

    /// <summary>移動した曲: 旧パス → 新パス。</summary>
    public Dictionary<string, string> Moved { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? NewRoot { get; private set; }

    /// <summary>移動・元に戻すをするたびに呼ばれる (今回動かした曲: 旧パス → 新パス)。</summary>
    public event Action<Dictionary<string, string>>? FilesMoved;
    /// <summary>これから動かすファイルを渡すと、その間だけ再生中のファイルを手放す (Dispose で再開)。</summary>
    public Func<IReadOnlyCollection<string>, IDisposable>? HoldPlayer { get; init; }

    private IDisposable Hold(IEnumerable<string> paths) =>
        HoldPlayer?.Invoke(paths.ToHashSet(StringComparer.OrdinalIgnoreCase)) ?? new NoHold();
    private sealed class NoHold : IDisposable { public void Dispose() { } }

    public sealed record PlanView(string State, string From, string To, string Note);

    public OrganizeWindow(List<TrackRow> all, List<TrackRow> selected, string? root, AppSettings settings)
    {
        InitializeComponent();
        _all = all; _selected = selected; _settings = settings; _sourceRoot = root;
        ScopeAll.Content = $"読み込んだ全曲 ({all.Count} 曲)";
        ScopeSel.Content = $"選択した曲だけ ({selected.Count} 曲)";
        ScopeSel.IsEnabled = selected.Count > 0;
        DestBox.Text = root ?? "";
        PresetBox.ItemsSource = OrganizeTemplates.Presets.Select(p => p.Name).Append("(カスタム)").ToList();
        TemplateBox.Text = settings.OrganizeTemplate;
        var idx = Array.FindIndex(OrganizeTemplates.Presets, p => p.Template == settings.OrganizeTemplate);
        PresetBox.SelectedIndex = idx >= 0 ? idx : OrganizeTemplates.Presets.Length;
        TemplateHelp.Text = OrganizeTemplates.Help;
        CkCompanion.IsChecked = settings.OrganizeCompanions;
        CkRemoveEmpty.IsChecked = settings.OrganizeRemoveEmpty;
        UndoButton.IsEnabled = settings.LastJournal != null && File.Exists(settings.LastJournal);
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        UpdateSample();
    }

    private List<TrackRow> Targets => ScopeSel.IsChecked == true ? _selected : _all;

    private OrganizeOptions Options() => new()
    {
        DestinationRoot = DestBox.Text.Trim(),
        Template = TemplateBox.Text.Trim(),
        Mode = ModeCopy.IsChecked == true ? OrganizeMode.Copy : OrganizeMode.Move,
        MoveCompanionFiles = CkCompanion.IsChecked == true,
        RemoveEmptyFolders = CkRemoveEmpty.IsChecked == true,
        VariousArtistsName = _settings.VariousArtistsName,
        SourceRoot = _sourceRoot,
    };

    private void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PresetBox.SelectedIndex >= 0 && PresetBox.SelectedIndex < OrganizeTemplates.Presets.Length)
            TemplateBox.Text = OrganizeTemplates.Presets[PresetBox.SelectedIndex].Template;
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _plan = null; RunButton.IsEnabled = false;
        PlanGrid.ItemsSource = null; PlanHint.Visibility = Visibility.Visible; SummaryText.Text = "";
        var idx = Array.FindIndex(OrganizeTemplates.Presets, p => p.Template == TemplateBox.Text.Trim());
        if (idx != PresetBox.SelectedIndex && sender == TemplateBox) PresetBox.SelectedIndex = idx >= 0 ? idx : OrganizeTemplates.Presets.Length;
        UpdateSample();
    }

    private void UpdateSample()
    {
        var r = Targets.FirstOrDefault();
        if (r == null || TemplateBox.Text.Trim() == "" || DestBox.Text.Trim() == "") { SampleText.Text = ""; return; }
        try { SampleText.Text = "例: " + Organizer.Render(TemplateBox.Text.Trim(), r.Tags, Path.GetExtension(r.File.Path), Options()); }
        catch (Exception ex) { SampleText.Text = "書式エラー: " + ex.Message; }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "整頓先のフォルダ" };
        if (Directory.Exists(DestBox.Text)) dlg.InitialDirectory = DestBox.Text;
        if (dlg.ShowDialog(this) == true) DestBox.Text = dlg.FolderName;
    }

    private string Rel(string p, string root)
    {
        try { var r = Path.GetRelativePath(root, p); return r.StartsWith("..") ? p : r; } catch { return p; }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        var o = Options();
        if (o.DestinationRoot == "" || !Path.IsPathRooted(o.DestinationRoot)) { MessageBox.Show(this, "整頓先のフォルダを指定してください。", "整頓"); return; }
        if (o.Template == "") { MessageBox.Show(this, "書式を入力してください。", "整頓"); return; }
        var input = Targets.Select(r => (r.File.Path, r.Tags.Clone())).ToList();
        PreviewButton.IsEnabled = false;
        try
        {
            _plan = await Task.Run(() => Organizer.Plan(input, o));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "整頓"); return; }
        finally { PreviewButton.IsEnabled = true; }
        ShowPlan(o);
    }

    private void ShowPlan(OrganizeOptions o)
    {
        if (_plan == null) return;
        var root = o.DestinationRoot;
        string State(PlanItem p) => p.Done ? "完了" : p.Status switch
        {
            PlanStatus.Move => o.Mode == OrganizeMode.Copy ? "コピー" : "移動",
            PlanStatus.Unchanged => "そのまま",
            PlanStatus.Renamed => "番号付き",
            PlanStatus.Conflict => "スキップ",
            _ => "エラー",
        };
        PlanGrid.ItemsSource = _plan
            .OrderBy(p => p.Status == PlanStatus.Unchanged).ThenBy(p => p.Target, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new PlanView(State(p), Rel(p.Source, _sourceRoot ?? root), Rel(p.Target, root), p.Note)).ToList();
        PlanHint.Visibility = Visibility.Collapsed;
        int move = _plan.Count(p => p.Status is PlanStatus.Move && !p.IsCompanion), comp = _plan.Count(p => p.Status == PlanStatus.Move && p.IsCompanion),
            same = _plan.Count(p => p.Status == PlanStatus.Unchanged), ren = _plan.Count(p => p.Status == PlanStatus.Renamed),
            err = _plan.Count(p => p.Status is PlanStatus.Error or PlanStatus.Conflict);
        var verb = o.Mode == OrganizeMode.Copy ? "コピー" : "移動";
        SummaryText.Text = $"{verb}: 曲 {move + ren} (うち同名回避 {ren}) / 付属ファイル {comp}　そのまま: {same}" + (err > 0 ? $"　スキップ・エラー: {err}" : "");
        RunButton.IsEnabled = move + ren + comp > 0;
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_plan == null) return;
        var o = Options();
        var n = _plan.Count(p => p.Status is PlanStatus.Move or PlanStatus.Renamed);
        var verb = o.Mode == OrganizeMode.Copy ? "コピー" : "移動";
        if (!SkipConfirm && MessageBox.Show(this, $"{n} 個のファイルを{verb}します。よろしいですか？\n\n(移動は「前回の整頓を元に戻す」で取り消せます)", "整頓の実行",
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        _settings.OrganizeTemplate = o.Template;
        _settings.OrganizeCompanions = o.MoveCompanionFiles;
        _settings.OrganizeRemoveEmpty = o.RemoveEmptyFolders;

        _busy = true; RunButton.IsEnabled = PreviewButton.IsEnabled = UndoButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible; Progress.Maximum = n; Progress.Value = 0;
        var plan = _plan;
        var progress = new Progress<(int Done, int Total, string Current)>(p => { Progress.Value = p.Done; SummaryText.Text = $"{verb}中 {p.Done} / {p.Total}  {Path.GetFileName(p.Current)}"; });
        Organizer.ExecuteResult res;
        // 再生中の曲を移すときだけ、移しているあいだファイルを手放す (移し終えたら新しい場所から続きを再生)
        using (var hold = Hold(o.Mode == OrganizeMode.Move ? plan.Select(p => p.Source) : []))
        {
            try { res = await Task.Run(() => Organizer.Execute(plan, o, AppSettings.JournalDir, progress, CancellationToken.None)); }
            finally { _busy = false; Progress.Visibility = Visibility.Collapsed; PreviewButton.IsEnabled = true; }

            if (o.Mode == OrganizeMode.Move)
            {
                var now = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in plan.Where(p => p.Done && !p.IsCompanion)) Moved[p.Source] = now[p.Source] = p.Target;
                if (res.JournalPath != null) _settings.LastJournal = res.JournalPath;
                NewRoot = o.DestinationRoot;
                if (now.Count > 0) FilesMoved?.Invoke(now); // 再生を再開する前に一覧の場所を新しくする
            }
            else if (res.JournalPath != null) _settings.LastJournal = res.JournalPath;
        }
        UndoButton.IsEnabled = _settings.LastJournal != null;
        ShowPlan(o);
        RunButton.IsEnabled = false;
        SummaryText.Text = $"{verb}しました: {res.Done} 件" + (res.Failed > 0 ? $"、失敗 {res.Failed} 件" : "");
        if (res.Failed > 0) MessageBox.Show(this, string.Join("\n", res.Errors.Take(20)), "整頓 — 失敗したファイル", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        var j = _settings.LastJournal;
        if (j == null || !File.Exists(j)) { UndoButton.IsEnabled = false; return; }
        if (!SkipConfirm && MessageBox.Show(this, "前回の整頓を元に戻します (移動したファイルを元の場所へ、コピーしたファイルは削除)。よろしいですか？", "元に戻す",
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _busy = true;
        Organizer.ExecuteResult res;
        Organizer.Journal? journal;
        try { journal = System.Text.Json.JsonSerializer.Deserialize<Organizer.Journal>(File.ReadAllText(j)); }
        catch (Exception ex) { _busy = false; MessageBox.Show(this, ex.Message, "元に戻す"); return; }
        using (var hold = Hold(journal?.Mode == OrganizeMode.Move ? journal.Entries.Select(en => en.To) : []))
        {
            try { res = await Task.Run(() => Organizer.Undo(j)); }
            catch (Exception ex) { _busy = false; MessageBox.Show(this, ex.Message, "元に戻す"); return; }
            _busy = false;
            if (journal?.Mode == OrganizeMode.Move)
            {
                var now = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var en in journal.Entries.Where(en => TagIO.IsAudio(en.From) && File.Exists(en.From) && !File.Exists(en.To)))
                {
                    now[en.To] = en.From;
                    // このウィンドウで移動した直後に戻した場合は、移動の記録を打ち消す
                    var k = Moved.FirstOrDefault(kv => string.Equals(kv.Value, en.To, StringComparison.OrdinalIgnoreCase)).Key;
                    if (k != null) { if (string.Equals(k, en.From, StringComparison.OrdinalIgnoreCase)) Moved.Remove(k); else Moved[k] = en.From; }
                    else Moved[en.To] = en.From;
                }
                if (now.Count > 0) FilesMoved?.Invoke(now);
            }
        }
        if (res.Failed == 0) { _settings.LastJournal = null; UndoButton.IsEnabled = false; }
        _plan = null; PlanGrid.ItemsSource = null; PlanHint.Visibility = Visibility.Visible; RunButton.IsEnabled = false;
        SummaryText.Text = $"元に戻しました: {res.Done} 件" + (res.Failed > 0 ? $"、失敗 {res.Failed} 件" : "");
        if (res.Failed > 0) MessageBox.Show(this, string.Join("\n", res.Errors.Take(20)), "元に戻せなかったファイル", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
