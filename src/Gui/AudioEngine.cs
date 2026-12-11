using System.Diagnostics;
using System.IO;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>
/// 内蔵プレイヤーの再生部分。形式ごとにいちばん確実な方法で読む:
///   ・MP3 / AAC (M4A) / ALAC / FLAC / WAV / WMA / MP2 など: Windows の Media Foundation
///   ・AIFF: NAudio の AIFF 読み込み、Ogg Vorbis: NVorbis
///   ・APE / WavPack / DSF / Musepack / TTA / TAK / Opus (Windows が対応していない場合) など: ffmpeg (見つかれば)
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private WaveOutEvent? _out;
    private WaveStream? _reader;
    private SampleChannel? _channel;
    private bool _stopping;
    private float _volume = 0.8f;

    /// <summary>最後まで再生した (停止ボタンでは呼ばれない)。</summary>
    public event Action? Ended;

    public string? Path { get; private set; }
    /// <summary>使っている読み込み方法 (表示用)。</summary>
    public string Decoder { get; private set; } = "";
    public bool IsOpen => _reader != null;
    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public bool IsPaused => _out?.PlaybackState == PlaybackState.Paused;
    public TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;
    public bool CanSeek => _reader is { CanSeek: true };

    public TimeSpan Position
    {
        get { try { return _reader?.CurrentTime ?? TimeSpan.Zero; } catch { return TimeSpan.Zero; } }
        set
        {
            if (_reader == null || !CanSeek) return;
            var v = value < TimeSpan.Zero ? TimeSpan.Zero : value > Duration ? Duration : value;
            try { _reader.CurrentTime = v; } catch { }
        }
    }

    public float Volume
    {
        get => _volume;
        set { _volume = Math.Clamp(value, 0f, 1f); if (_channel != null) _channel.Volume = _volume; }
    }

    /// <summary>ffmpeg.exe の場所 (設定で指定されたもの。null なら自動で探す)。</summary>
    public static string? FfmpegOverride { get => Ffmpeg.Override; set => Ffmpeg.Override = value; }

    /// <summary>Windows や内蔵の読み込みでは再生できない形式 (ffmpeg を使う)。</summary>
    private static readonly HashSet<string> FfmpegOnly = new(StringComparer.OrdinalIgnoreCase)
    { ".ape", ".wv", ".mpc", ".mp+", ".dsf", ".dff", ".tta", ".tak", ".ac3", ".dts", ".mka", ".spx", ".shn", ".ofr" };

    /// <summary>ファイルを開く (再生はまだ始めない)。開けなければ例外 (メッセージは日本語)。</summary>
    /// <param name="knownDuration">タグから分かっている長さ (ffmpeg で再生するときのシークに使う)。</param>
    public void Open(string path, TimeSpan knownDuration)
    {
        Close();
        // Media Foundation の読み込みは COM を使うので、再生スレッドから読めるよう画面のスレッド (STA) ではなく MTA のスレッドで作る
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            Task.Run(() => OpenCore(path, knownDuration)).GetAwaiter().GetResult();
            return;
        }
        OpenCore(path, knownDuration);
    }

    private void OpenCore(string path, TimeSpan knownDuration)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        var errors = new List<string>();
        WaveStream? reader = null; string decoder = "";

        bool Try(string name, Func<WaveStream> make)
        {
            try
            {
                var r = make();
                // 先頭が読めるか確かめる (開けても中身を読めない形式がある)
                var buf = new byte[r.WaveFormat.BlockAlign * 64];
                if (r.Read(buf, 0, buf.Length) <= 0 && r.Length > 0) throw new InvalidDataException("音声を読めません");
                r.Position = 0;
                reader = r; decoder = name;
                return true;
            }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); return false; }
        }

        if (!FfmpegOnly.Contains(ext))
        {
            var ok = ext switch
            {
                ".ogg" or ".oga" => Try("Ogg Vorbis", () => new VorbisWaveReader(path)),
                ".aif" or ".aiff" or ".aifc" => Try("AIFF", () => new AiffFileReader(path)),
                ".wav" => Try("WAV", () => new WaveFileReader(path) is { } w && (w.WaveFormat.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible) ? w : throw new NotSupportedException("圧縮 WAV")),
                _ => false,
            };
            if (!ok) Try("Windows (Media Foundation)", () => new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true }));
        }
        if (reader == null)
        {
            var ff = FindFfmpeg();
            if (ff != null) Try("ffmpeg", () => new FfmpegReader(ff, path, knownDuration));
            else errors.Add("ffmpeg: 見つかりません");
        }
        if (reader == null)
        {
            var needFfmpeg = FindFfmpeg() == null;
            throw new NotSupportedException(needFfmpeg
                ? $"この形式 ({ext.TrimStart('.').ToUpperInvariant()}) を再生するには ffmpeg が必要です。"
                : "再生できませんでした (ファイルが壊れている可能性があります)。\n" + string.Join("\n", errors));
        }

        _reader = reader!;
        Decoder = decoder;
        Path = path;
        _channel = new SampleChannel(_reader, true) { Volume = _volume };
        _out = new WaveOutEvent { DesiredLatency = 200, NumberOfBuffers = 3 };
        _out.PlaybackStopped += OnStopped;
        _out.Init(_channel);
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (_stopping) return;
        if (e.Exception != null) Failed?.Invoke(e.Exception);
        else Ended?.Invoke();
    }

    /// <summary>再生の途中で読めなくなった。</summary>
    public event Action<Exception>? Failed;

    public void Play() { _out?.Play(); }
    public void Pause() { _out?.Pause(); }

    public void Stop()
    {
        if (_out == null) return;
        _stopping = true;
        try { _out.Stop(); } finally { _stopping = false; }
        Position = TimeSpan.Zero;
    }

    /// <summary>ファイルを閉じる (保存・移動の前にファイルを手放す)。</summary>
    public void Close()
    {
        _stopping = true;
        try
        {
            if (_out != null) { _out.PlaybackStopped -= OnStopped; try { _out.Stop(); } catch { } _out.Dispose(); }
            _reader?.Dispose();
        }
        catch { }
        finally { _out = null; _reader = null; _channel = null; Path = null; Decoder = ""; _stopping = false; }
    }

    public void Dispose() => Close();

    /// <summary>ffmpeg.exe を探す (Core の Ffmpeg.Find)。</summary>
    public static string? FindFfmpeg() => Ffmpeg.Find();
}

/// <summary>
/// ffmpeg で 44.1kHz / 2ch / 32bit float の PCM に変換しながら読む。シークは ffmpeg を指定位置から起動し直す。
/// </summary>
internal sealed class FfmpegReader : WaveStream
{
    private readonly string _ffmpeg, _file;
    private readonly WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
    private readonly long _length;
    private Process? _proc;
    private Stream? _stdout;
    private long _pos;

    public FfmpegReader(string ffmpeg, string file, TimeSpan duration)
    {
        _ffmpeg = ffmpeg; _file = file;
        if (duration <= TimeSpan.Zero) duration = Ffmpeg.Probe(ffmpeg, file); // タグから長さが分からない形式は ffmpeg に聞く
        _length = duration > TimeSpan.Zero ? (long)(duration.TotalSeconds * _format.AverageBytesPerSecond) / _format.BlockAlign * _format.BlockAlign : 0;
        Start(0);
    }

    public override bool CanSeek => _length > 0;
    public override WaveFormat WaveFormat => _format;

    public override long Length => _length > 0 ? _length : Math.Max(_pos, 1);

    public override long Position
    {
        get => _pos;
        set
        {
            value = Math.Max(0, value / _format.BlockAlign * _format.BlockAlign);
            if (value == _pos && _proc != null) return;
            Start(value);
        }
    }

    private void Start(long pos)
    {
        Kill();
        var seconds = (double)pos / _format.AverageBytesPerSecond;
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-nostdin", "-hide_banner", "-loglevel", "error" }) psi.ArgumentList.Add(a);
        if (seconds > 0) { psi.ArgumentList.Add("-ss"); psi.ArgumentList.Add(seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)); }
        foreach (var a in new[] { "-i", _file, "-vn", "-f", "f32le", "-ac", "2", "-ar", "44100", "pipe:1" }) psi.ArgumentList.Add(a);
        _proc = Process.Start(psi) ?? throw new IOException("ffmpeg を起動できません");
        _proc.ErrorDataReceived += (_, _) => { };
        _proc.BeginErrorReadLine();
        _stdout = _proc.StandardOutput.BaseStream;
        _pos = pos;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_stdout == null) return 0;
        count -= count % _format.BlockAlign;
        var total = 0;
        while (total < count)
        {
            int n;
            try { n = _stdout.Read(buffer, offset + total, count - total); } catch { n = 0; }
            if (n <= 0) break;
            total += n;
        }
        total -= total % _format.BlockAlign;
        _pos += total;
        return total;
    }

    private void Kill()
    {
        try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
        try { _proc?.Dispose(); } catch { }
        _proc = null; _stdout = null;
    }

    protected override void Dispose(bool disposing)
    {
        Kill();
        base.Dispose(disposing);
    }
}
