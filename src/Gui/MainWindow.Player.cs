using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>内蔵プレイヤー: タグを直しながら音を確かめられるように、下のバーで再生・一時停止・前後の曲・シーク・音量。</summary>
public partial class MainWindow
{
    private readonly AudioEngine _audio = new();
    private TrackRow? _playing;
    private DispatcherTimer? _playerTimer;
    private bool _seeking;

    private void InitPlayer()
    {
        AudioEngine.FfmpegOverride = Settings.FfmpegPath;
        VolumeSlider.Value = Math.Clamp(Settings.PlayerVolume, 0, 100);
        _audio.Volume = (float)(VolumeSlider.Value / 100.0);
        AutoNextToggle.IsChecked = Settings.PlayerAutoNext;
        AutoNextToggle.Click += (_, _) => { Settings.PlayerAutoNext = AutoNextToggle.IsChecked == true; Settings.Save(); };
        _audio.Ended += () => Dispatcher.BeginInvoke(() =>
        {
            if (AutoNextToggle.IsChecked == true && NextRow(_playing, +1) is { } next) PlayRow(next);
            else { _audio.Stop(); UpdatePlayerUi(); }
        });
        _audio.Failed += ex => Dispatcher.BeginInvoke(() =>
        {
            SetStatus($"再生中にエラーが起きました: {_playing?.FileName} — {ex.Message}");
            _audio.Stop(); UpdatePlayerUi();
        });
        _playerTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _playerTimer.Tick += (_, _) => UpdatePlayerPosition();
    }

    /// <summary>行の曲を再生する。</summary>
    /// <param name="quiet">状態表示を変えない (保存・移動の後に続きから再生するとき)。</param>
    private bool PlayRow(TrackRow row, TimeSpan? start = null, bool play = true, bool quiet = false)
    {
        if (_playing != null) _playing.IsPlaying = false;
        _playing = null;
        while (true)
        {
            try
            {
                _audio.Open(row.File.Path, row.File.Duration);
                break;
            }
            catch (NotSupportedException ex) when (AudioEngine.FindFfmpeg() == null)
            {
                // APE・WavPack・DSF などは ffmpeg が必要。場所を指定してもらう
                var r = MessageBox.Show(this, ex.Message + "\n\nffmpeg.exe の場所を指定しますか？\n(MediaGrab をお使いなら %LOCALAPPDATA%\\MediaGrab\\tools にあるものが自動で使われます)",
                    "再生", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (r != MessageBoxResult.Yes) { UpdatePlayerUi(); return false; }
                var dlg = new OpenFileDialog { Title = "ffmpeg.exe を選択", Filter = "ffmpeg.exe|ffmpeg.exe|実行ファイル (*.exe)|*.exe", FileName = "ffmpeg.exe" };
                if (dlg.ShowDialog(this) != true) { UpdatePlayerUi(); return false; }
                Settings.FfmpegPath = AudioEngine.FfmpegOverride = dlg.FileName;
                Settings.Save();
            }
            catch (Exception ex)
            {
                if (!quiet) SetStatus($"再生できません: {row.FileName} — {ex.Message.Split('\n')[0]}");
                UpdatePlayerUi();
                return false;
            }
        }
        _playing = row;
        row.IsPlaying = true;
        if (start is { } s && s > TimeSpan.Zero) _audio.Position = s;
        if (play) _audio.Play();
        _playerTimer?.Start();
        PlayerArt.Source = row.Thumbnail;
        UpdatePlayerUi();
        if (!quiet) SetStatus($"再生中: {(row.Title != "" ? row.Title : row.FileName)} ({row.Format} / {_audio.Decoder})");
        return true;
    }

    private void UpdatePlayerUi()
    {
        var playing = _audio.IsPlaying;
        PlayGlyph.Text = playing ? "" : "";
        if (_playing == null || !_audio.IsOpen)
        {
            PlayerTitle.Text = "再生していません";
            PlayerSub.Text = "曲を選んで ▶ (Ctrl+Space)、または行の左端をダブルクリック";
            PlayerArt.Source = null;
            SeekSlider.Value = 0; SeekSlider.IsEnabled = false;
            PlayerPos.Text = "0:00"; PlayerLen.Text = "0:00";
            _playerTimer?.Stop();
            return;
        }
        PlayerTitle.Text = _playing.Title != "" ? _playing.Title : _playing.FileName;
        var artist = _playing.Artist != "" ? _playing.Artist : _playing.AlbumArtist;
        PlayerSub.Text = string.Join(" — ", new[] { artist, _playing.Album }.Where(s => s != "")) is { Length: > 0 } sub ? sub : _playing.Folder;
        PlayerSub.ToolTip = $"{_playing.File.Path}\n{_playing.Format} / {_audio.Decoder}";
        SeekSlider.IsEnabled = _audio.CanSeek;
        SeekSlider.Maximum = Math.Max(1, _audio.Duration.TotalSeconds);
        PlayerLen.Text = TextUtil.FormatDuration(_audio.Duration);
        UpdatePlayerPosition();
    }

    private void UpdatePlayerPosition()
    {
        if (!_audio.IsOpen) return;
        var pos = _audio.Position;
        PlayerPos.Text = TextUtil.FormatDuration(pos);
        if (!_seeking) SeekSlider.Value = Math.Min(SeekSlider.Maximum, pos.TotalSeconds);
        var playing = _audio.IsPlaying;
        var glyph = playing ? "" : "";
        if (PlayGlyph.Text != glyph) PlayGlyph.Text = glyph;
    }

    /// <summary>一覧 (今の並び順・絞り込み) で前後の曲。</summary>
    private TrackRow? NextRow(TrackRow? from, int step)
    {
        var list = TrackGrid.Items.Cast<object>().OfType<TrackRow>().Where(r => r.ReadError == null).ToList(); // 表に見えている並び順
        if (list.Count == 0) return null;
        if (from == null) return list[0];
        var i = list.IndexOf(from);
        if (i < 0) return list[0];
        var j = i + step;
        return j >= 0 && j < list.Count ? list[j] : null;
    }

    private void TogglePause()
    {
        if (!_audio.IsOpen) return;
        if (_audio.IsPlaying) _audio.Pause(); else _audio.Play();
        _playerTimer?.Start();
        UpdatePlayerUi();
    }

    // ---------- 操作 ----------

    /// <summary>右クリックメニュー「再生」・Space: 選択した曲を再生 (再生中の曲なら一時停止・再開)。</summary>
    private void Play_Click(object sender, RoutedEventArgs e)
    {
        var r = SelectedRows().FirstOrDefault();
        if (r == null) { TogglePause(); return; }
        if (r == _playing && _audio.IsOpen) TogglePause();
        else PlayRow(r);
    }

    private void PlayerPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_audio.IsOpen && _playing != null) { TogglePause(); return; }
        var r = SelectedRows().FirstOrDefault() ?? NextRow(null, 1);
        if (r != null) PlayRow(r);
    }

    private void PlayerStop_Click(object sender, RoutedEventArgs e)
    {
        _audio.Stop();
        UpdatePlayerUi();
        UpdatePlayerPosition();
    }

    private void PlayerPrev_Click(object sender, RoutedEventArgs e)
    {
        // 再生から 3 秒以上たっていれば曲の頭へ、そうでなければ前の曲へ
        if (_audio.IsOpen && _audio.Position > TimeSpan.FromSeconds(3)) { _audio.Position = TimeSpan.Zero; UpdatePlayerPosition(); return; }
        if (NextRow(_playing, -1) is { } r) PlayRow(r);
    }

    private void PlayerNext_Click(object sender, RoutedEventArgs e)
    {
        if (NextRow(_playing, +1) is { } r) PlayRow(r);
    }

    private void PlayerTitle_Click(object sender, MouseButtonEventArgs e)
    {
        if (_playing == null) return;
        if (!_view.Contains(_playing)) { SetStatus("再生中の曲は今の絞り込みでは表示されていません"); return; }
        TrackGrid.ScrollIntoView(_playing);
        TrackGrid.SelectedCells.Clear();
        foreach (var c in TrackGrid.Columns) TrackGrid.SelectedCells.Add(new DataGridCellInfo(_playing, c));
    }

    private void Seek_DragStarted(object sender, DragStartedEventArgs e) => _seeking = true;

    private void Seek_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _seeking = false;
        _audio.Position = TimeSpan.FromSeconds(SeekSlider.Value);
        UpdatePlayerPosition();
    }

    private void Seek_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_seeking || !_audio.IsOpen) return;
        // クリックした位置へ (IsMoveToPointEnabled で値はすでに動いている)
        Dispatcher.BeginInvoke(() => { _audio.Position = TimeSpan.FromSeconds(SeekSlider.Value); UpdatePlayerPosition(); }, DispatcherPriority.Input);
    }

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _audio.Volume = (float)(e.NewValue / 100.0);
        if (Settings != null) Settings.PlayerVolume = (int)Math.Round(e.NewValue);
    }

    /// <summary>行の左端・番号・画像など編集しない列のダブルクリックで再生。</summary>
    private void Grid_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? d = e.OriginalSource as DependencyObject;
        while (d != null && d is not DataGridCell && d is not DataGridRowHeader && d is not DataGridRow)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        TrackRow? row = null;
        if (d is DataGridCell cell && cell.Column != null && (FieldOf(cell.Column) == null || cell.Column.IsReadOnly)) row = cell.DataContext as TrackRow;
        else if (d is DataGridRowHeader rh) row = rh.DataContext as TrackRow;
        if (row == null || row.ReadError != null) return;
        PlayRow(row);
        e.Handled = true;
    }

    // ---------- 保存・移動のあいだファイルを手放す ----------

    /// <summary>
    /// 再生中のファイルを書き換え・移動する前に閉じ、終わったら同じ位置から再開する (using で囲む)。
    /// 曲の場所が変わっていれば新しい場所で開き直す。
    /// </summary>
    private IDisposable HoldPlayer(bool needed = true)
    {
        if (!needed || _playing == null || !_audio.IsOpen) return new Hold(null);
        var row = _playing;
        var pos = _audio.Position;
        var wasPlaying = _audio.IsPlaying;
        _audio.Close();
        return new Hold(() =>
        {
            // 一覧を読み直して行が置き換わっていても、同じファイルならその行で続ける
            if (!_rows.Contains(row) && _rows.FirstOrDefault(r => string.Equals(r.File.Path, row.File.Path, StringComparison.OrdinalIgnoreCase)) is { } same) row = same;
            if (!File.Exists(row.File.Path)) { row.IsPlaying = false; _playing = null; UpdatePlayerUi(); return; }
            ResumeAsync(row, pos, wasPlaying);
        });
    }

    /// <summary>書き込み直後はほかのプログラム (ウイルス対策など) がファイルを少しのあいだ開いていることがあるので、開けなければ少し待って再開する。</summary>
    private async void ResumeAsync(TrackRow row, TimeSpan pos, bool play)
    {
        for (var i = 0; i < 6; i++)
        {
            if (PlayRow(row, pos, play, quiet: true)) return;
            if (_playing != null && _playing != row) return; // そのあいだに別の曲を再生した
            await Task.Delay(250);
        }
        SetStatus($"再生を再開できませんでした: {row.FileName}");
    }

    /// <summary>一覧を読み直した (行が新しくなった) とき、再生中の曲を新しい行に引き継ぐ。</summary>
    private void RebindPlaying()
    {
        if (_playing == null || _rows.Contains(_playing)) return;
        var path = _playing.File.Path;
        _playing.IsPlaying = false;
        _playing = _rows.FirstOrDefault(r => string.Equals(r.File.Path, path, StringComparison.OrdinalIgnoreCase)) ?? _playing; // 一覧から外れても再生は続ける
        _playing.IsPlaying = true;
    }

    private sealed class Hold(Action? resume) : IDisposable
    {
        private Action? _resume = resume;
        public void Dispose() { var r = _resume; _resume = null; r?.Invoke(); }
    }
}
