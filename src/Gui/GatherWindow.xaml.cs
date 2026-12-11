using System.IO;
using System.Windows;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>
/// 仕訳しきれずに残ったファイル (音源以外だけが残ったフォルダの中身・タグの無い曲) を、
/// 登録フォルダの「_未整理」の中に種類別のフォルダ (Zip・Jpg・Mp3 …) を作ってまとめる前の確認画面。
/// </summary>
public partial class GatherWindow : ToolWindow
{
    private readonly List<string> _roots;
    private readonly HashSet<string> _untagged;
    private int _version;

    /// <summary>「まとめる」で確定した計画 (登録フォルダごと)。</summary>
    public List<(string Root, List<PlanItem> Items)>? Result { get; private set; }
    /// <summary>まとめる元のフォルダ数 (状態表示用)。</summary>
    public int FolderCount { get; private set; }

    /// <summary>ライブラリ直下にある、タグのある曲の数 (親ジャンルへ仕訳する)。</summary>
    private readonly int _rootTagged;

    /// <summary>ライブラリ直下のタグのある曲を親ジャンルへ仕訳する。</summary>
    public bool SortRootSongs => CkRoot.IsChecked == true && _rootTagged > 0;

    public GatherWindow(List<string> roots, HashSet<string> untagged, int rootTagged = 0)
    {
        InitializeComponent();
        _roots = roots;
        _untagged = untagged;
        _rootTagged = rootTagged;
        IntroText.Text = $"仕訳しきれずに残ったファイルを、{string.Join("、", roots.Select(r => Path.Combine(r, Organizer.UnsortedFolder)))} の中に種類別のフォルダ (例: Zip・Jpg・Mp3) を作ってまとめます。";
        CkFolders.Click += (_, _) => _ = RefreshAsync();
        CkUntagged.Click += (_, _) => _ = RefreshAsync();
        CkRoot.Click += (_, _) => _ = RefreshAsync();
        Loaded += (_, _) => _ = RefreshAsync();
    }

    private sealed record FileRow(string From, string To);

    private async Task RefreshAsync()
    {
        var v = ++_version;
        OkButton.IsEnabled = false;
        StatusText.Text = "対象を探しています...";
        bool folders = CkFolders.IsChecked == true, untagged = CkUntagged.IsChecked == true, root = CkRoot.IsChecked == true;
        List<(string Root, Organizer.GatherPlan Plan)> plans;
        try
        {
            plans = await Task.Run(() => _roots.Select(r => (r, folders || untagged || root
                ? Organizer.PlanGatherByType(r, untagged ? _untagged : null, folders, root)
                : new Organizer.GatherPlan([], [], 0))).ToList());
        }
        catch (Exception ex) { if (v == _version) StatusText.Text = "対象を調べられませんでした: " + ex.Message; return; }
        if (v != _version) return; // チェックが変わった後の古い結果

        var items = plans.SelectMany(p => p.Plan.Items).ToList();
        TypeGrid.ItemsSource = items.GroupBy(i => Path.GetFileName(Path.GetDirectoryName(i.Target)!))
            .Select(g => new { Folder = g.Key, Count = g.Count() }).OrderByDescending(x => x.Count).ThenBy(x => x.Folder).ToList();
        FileGrid.ItemsSource = plans.SelectMany(p => p.Plan.Items.Select(i => new FileRow(
            Path.GetRelativePath(p.Root, i.Source), Path.GetRelativePath(p.Root, i.Target)))).ToList();
        FolderCount = plans.Sum(p => p.Plan.Folders.Count);
        var songs = plans.Sum(p => p.Plan.UntaggedAudio);
        var rootSongs = SortRootSongs ? $" / ライブラリ直下のタグのある曲 {_rootTagged} 曲は親ジャンルへ仕訳" : "";
        StatusText.Text = items.Count == 0 && rootSongs == ""
            ? "まとめるファイルはありません。"
            : $"ファイル {items.Count} 個 → 種類別のフォルダ {TypeGrid.Items.Count} 個" +
              (FolderCount > 0 ? $" / 整理するフォルダ {FolderCount} 件" : "") + (songs > 0 ? $" / うちタグの無い曲 {songs} 曲" : "") + rootSongs;
        Result = plans.Where(p => p.Plan.Items.Count > 0).Select(p => (p.Root, p.Plan.Items)).ToList();
        OkButton.IsEnabled = items.Count > 0 || SortRootSongs;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
