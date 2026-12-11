using System.IO;
using System.Windows;
using TuneShelf.Core;

namespace TuneShelf.Gui;

public partial class MainWindow
{
    // ================= CD 取り込み =================

    private async void Rip_Click(object sender, RoutedEventArgs e) => await RipCdAsync();

    /// <param name="drive">検証用: 開いたウィンドウを操作する。</param>
    internal async Task RipCdAsync(Func<RipWindow, Task>? drive = null)
    {
        if (!CdDrive.Drives().Any()) { MessageBox.Show(this, "CD ドライブが見つかりません。", "CD 取り込み"); return; }
        await EnsureGenreDataAsync(); // 保存先の「親ジャンル」を決めるのに使う
        var spellings = GenreTaxonomy.BuildSpellings(_rows.Select(r => r.Genre));
        var w = new RipWindow(Settings, spellings, _root) { Owner = this };
        // 1 枚取り込むたびに、ライブラリの一覧へ追加する (ウィンドウは開いたまま、次の CD を入れて続けられる)
        w.Ripped += async (paths, library) =>
        {
            if (Settings.LibraryRootOf(Path.Combine(library, "x")) == null && Settings.AddLibraryFolder(library)) { Settings.Save(); UpdateLibraryText(); }
            await LoadAsync(paths, append: true, register: false);
            _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
            SetStatus($"CD から {paths.Count} 曲を取り込み、ライブラリに追加しました");
        };
        var shown = OpenToolAsync(w);
        if (drive != null) { await drive(w); if (w.IsVisible) w.Close(); }
        await shown;
        Settings.Save();
    }
}
