using System.Windows;
using System.Windows.Controls;

namespace TuneShelf.Gui;

public partial class SettingsWindow : ToolWindow
{
    private readonly AppSettings _s;

    public SettingsWindow(AppSettings s)
    {
        InitializeComponent();
        _s = s;
        Id3Box.SelectedIndex = s.Id3Version == 4 ? 1 : 0;
        CkRemoveV1.IsChecked = s.RemoveId3v1;
        CkTimestamp.IsChecked = s.PreserveTimestamp;
        CkAutoOpt.IsChecked = s.AutoOptimizeArtwork;
        MaxPxBox.Text = s.ArtworkMaxPixels.ToString();
        QualityBox.Text = s.ArtworkJpegQuality.ToString();
        CkFolderImage.IsChecked = s.UseFolderImage;
        CountryBox.SelectedIndex = Math.Max(0, new[] { "JP", "US", "GB", "KR" }.ToList().IndexOf(s.ITunesCountry));
        GnudbBox.Text = s.GnudbUser;
        CkOriginalNames.IsChecked = s.PreferOriginalNames;
        VariousBox.Text = s.VariousArtistsName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MaxPxBox.Text, out var px) || px < 300 || px > 3000) { MessageBox.Show(this, "最大サイズは 300〜3000 で指定してください。", "設定"); return; }
        if (!int.TryParse(QualityBox.Text, out var q) || q < 50 || q > 100) { MessageBox.Show(this, "JPEG 品質は 50〜100 で指定してください。", "設定"); return; }
        _s.Id3Version = Id3Box.SelectedIndex == 1 ? 4 : 3;
        _s.RemoveId3v1 = CkRemoveV1.IsChecked == true;
        _s.PreserveTimestamp = CkTimestamp.IsChecked == true;
        _s.AutoOptimizeArtwork = CkAutoOpt.IsChecked == true;
        _s.ArtworkMaxPixels = px;
        _s.ArtworkJpegQuality = q;
        _s.UseFolderImage = CkFolderImage.IsChecked == true;
        _s.ITunesCountry = (CountryBox.SelectedItem as ComboBoxItem)?.Content as string ?? "JP";
        _s.GnudbUser = GnudbBox.Text.Trim();
        _s.PreferOriginalNames = CkOriginalNames.IsChecked == true;
        _s.VariousArtistsName = VariousBox.Text.Trim() is { Length: > 0 } v ? v : "Various Artists";
        DialogResult = true;
    }
}
