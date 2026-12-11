using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace TuneShelf.Core;

/// <summary>
/// ffmpeg.exe (APE などの再生・音声指紋の計算に使う)。アプリには同梱せず、PC にあるものを探して使う。
/// </summary>
public static class Ffmpeg
{
    /// <summary>設定で指定された ffmpeg.exe の場所 (null なら自動で探す)。</summary>
    public static string? Override { get; set; }

    /// <summary>ffmpeg.exe を探す: 設定 → PATH → MediaGrab が取得したもの → TuneShelf のフォルダ。</summary>
    public static string? Find()
    {
        if (!string.IsNullOrWhiteSpace(Override) && File.Exists(Override)) return Override;
        var candidates = new List<string>();
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim('"'), "ffmpeg.exe"));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "MediaGrab", "tools", "ffmpeg.exe"));
        candidates.Add(Path.Combine(local, "TuneShelf", "tools", "ffmpeg.exe"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
        foreach (var c in candidates) { try { if (File.Exists(c)) return c; } catch { } }
        return null;
    }

    /// <summary>ffmpeg を実行して標準出力・標準エラーを返す。</summary>
    public static (int Exit, string Out, string Err) Run(string ffmpeg, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("ffmpeg を起動できません");
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        if (!p.WaitForExit((int)timeout.TotalMilliseconds)) { try { p.Kill(); } catch { } throw new TimeoutException("ffmpeg が応答しません"); }
        return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    /// <summary>ffmpeg の情報表示 (「Duration: 00:03:45.12」) から長さを読む。</summary>
    public static TimeSpan Probe(string ffmpeg, string file)
    {
        try
        {
            var (_, _, err) = Run(ffmpeg, ["-hide_banner", "-nostdin", "-i", file], TimeSpan.FromSeconds(10));
            var m = Regex.Match(err, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (!m.Success) return TimeSpan.Zero;
            return TimeSpan.FromHours(int.Parse(m.Groups[1].Value)) + TimeSpan.FromMinutes(int.Parse(m.Groups[2].Value)) +
                   TimeSpan.FromSeconds(double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
        catch { return TimeSpan.Zero; }
    }

    /// <summary>
    /// 音声指紋 (Chromaprint)。曲の先頭 120 秒から計算し、AcoustID が受け付ける形式 (圧縮 + URL 用 Base64) で返す。
    /// </summary>
    public static string Fingerprint(string ffmpeg, string file, CancellationToken ct = default)
    {
        var (exit, output, err) = Run(ffmpeg, ["-nostdin", "-hide_banner", "-loglevel", "error", "-i", file, "-t", "120", "-vn", "-f", "chromaprint", "-fp_format", "base64", "-"],
            TimeSpan.FromSeconds(120), ct);
        var fp = output.Trim();
        if (exit != 0 || fp.Length < 20) throw new InvalidDataException("音声指紋を計算できません" + (err.Trim() is { Length: > 0 } e ? ": " + e.Split('\n')[0] : ""));
        return fp;
    }
}
