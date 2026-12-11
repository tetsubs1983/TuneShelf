using System.Diagnostics;
using System.IO;

namespace TuneShelf.Core;

public enum RipFormat { Flac, Alac, Mp3, Aac, Wav }

public static class RipFormats
{
    public static readonly RipFormat[] All = [RipFormat.Flac, RipFormat.Alac, RipFormat.Mp3, RipFormat.Aac, RipFormat.Wav];

    public static string Display(RipFormat f) => f switch
    {
        RipFormat.Flac => "FLAC (可逆圧縮・おすすめ)",
        RipFormat.Alac => "ALAC / Apple Lossless (.m4a、可逆・iPhone で再生可)",
        RipFormat.Mp3 => "MP3 320kbps",
        RipFormat.Aac => "AAC 256kbps (.m4a)",
        RipFormat.Wav => "WAV (無圧縮)",
        _ => f.ToString(),
    };

    public static string Extension(RipFormat f) => f switch
    {
        RipFormat.Flac => ".flac",
        RipFormat.Mp3 => ".mp3",
        RipFormat.Wav => ".wav",
        _ => ".m4a",
    };

    public static bool NeedsFfmpeg(RipFormat f) => f != RipFormat.Wav;

    internal static string[] FfmpegArgs(RipFormat f) => f switch
    {
        RipFormat.Flac => ["-c:a", "flac", "-compression_level", "8", "-f", "flac"],
        RipFormat.Alac => ["-c:a", "alac", "-f", "ipod"],
        RipFormat.Mp3 => ["-c:a", "libmp3lame", "-b:a", "320k", "-f", "mp3"],
        RipFormat.Aac => ["-c:a", "aac", "-b:a", "256k", "-f", "ipod"],
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };
}

/// <summary>1 トラックの読み取り結果。</summary>
public sealed class RipTrackResult
{
    public required byte[] Pcm { get; init; }
    /// <summary>取り込んだデータの CRC32 (EAC の「コピー CRC」と同じ計算)。</summary>
    public uint CopyCrc { get; set; }
    /// <summary>確認読み (2 回目) の CRC32。確認読みをしなければ null。</summary>
    public uint? TestCrc { get; set; }
    /// <summary>1 回目と 2 回目で違った部分の数 (読み直して一致したものを使った)。</summary>
    public int Fixed { get; set; }
    /// <summary>読み直しても一致しなかった部分の数 (音飛び・ノイズの可能性)。</summary>
    public int Suspicious { get; set; }
    /// <summary>読めなかったセクター数 (無音で埋めた)。</summary>
    public int ReadErrors { get; set; }
    public bool Verified => TestCrc != null && Suspicious == 0 && ReadErrors == 0;
    public TimeSpan Elapsed { get; set; }
}

/// <summary>
/// 音楽 CD の取り込み。2 回読んで比べ (確認読み)、違った部分だけ何度か読み直して、2 回同じ結果が出たデータを使う。
/// </summary>
public static class CdRipper
{
    private const int Chunk = CdDrive.MaxSectorsPerRead;

    /// <param name="audioEnd">音楽部分の終わり (これより先と 0 より前は読まずに無音で埋める)。</param>
    /// <param name="offsetSamples">ドライブの読み取りオフセットの補正 (サンプル数。+6 なら 6 サンプル後ろから読む)。</param>
    public static RipTrackResult ReadTrack(CdDrive d, CdTrack t, int audioEnd, bool verify, IProgress<double>? progress, CancellationToken ct, int offsetSamples = 0)
    {
        var sw = Stopwatch.StartNew();
        // オフセットぶんずらしたバイト範囲を含むセクターを読み、あとで切り出す
        var startByte = (long)t.StartLba * CdDrive.SectorBytes + offsetSamples * 4L;
        var length = t.Sectors * CdDrive.SectorBytes;
        var r0 = (int)Math.Floor(startByte / (double)CdDrive.SectorBytes);
        var r1 = (int)Math.Ceiling((startByte + length) / (double)CdDrive.SectorBytes);
        var range = new CdTrack { Number = t.Number, StartLba = r0, EndLba = r1, IsAudio = true };
        var skip = (int)(startByte - (long)r0 * CdDrive.SectorBytes);

        var passes = verify ? 2 : 1;
        var bad = new HashSet<int>();
        var a = ReadPass(d, range, audioEnd, bad, p => progress?.Report(p / passes), ct);
        uint? testCrc = null;
        int fixedCount = 0, suspicious = 0, errors = bad.Count;
        if (verify)
        {
            var bad2 = new HashSet<int>();
            var b = ReadPass(d, range, audioEnd, bad2, p => progress?.Report(0.5 + p / 2), ct);
            testCrc = Crc32(b.AsSpan(skip, length));
            var buf = new byte[Chunk * CdDrive.SectorBytes];
            for (var lba = range.StartLba; lba < range.EndLba; lba += Chunk)
            {
                ct.ThrowIfCancellationRequested();
                var n = Math.Min(Chunk, range.EndLba - lba);
                var off = (lba - range.StartLba) * CdDrive.SectorBytes;
                var len = n * CdDrive.SectorBytes;
                if (a.AsSpan(off, len).SequenceEqual(b.AsSpan(off, len))) continue;
                // 違った部分: 離れた位置を読んでドライブのキャッシュを外してから、同じ結果が 2 回出るまで読み直す
                var seen = new List<byte[]> { a.AsSpan(off, len).ToArray(), b.AsSpan(off, len).ToArray() };
                byte[]? agreed = null;
                for (var k = 0; k < 8 && agreed == null; k++)
                {
                    FlushCache(d, lba, audioEnd, buf);
                    if (!ReadClipped(d, lba, n, buf, 0, audioEnd)) continue;
                    var r = buf.AsSpan(0, len).ToArray();
                    if (seen.Any(s => s.AsSpan().SequenceEqual(r))) agreed = r;
                    seen.Add(r);
                }
                if (agreed != null) { agreed.CopyTo(a, off); fixedCount++; }
                else { seen[^1].CopyTo(a, off); suspicious++; }
            }
            errors = Math.Max(bad.Count, bad2.Count);
        }
        var pcm = skip == 0 && a.Length == length ? a : a.AsSpan(skip, length).ToArray();
        progress?.Report(1);
        return new RipTrackResult
        {
            Pcm = pcm, CopyCrc = Crc32(pcm), TestCrc = testCrc, Fixed = fixedCount, Suspicious = suspicious, ReadErrors = errors, Elapsed = sw.Elapsed,
        };
    }

    /// <summary>
    /// 指定位置のまわりを読む (オフセット検出用): トラック t の前後に margin サンプルずつ余分に、1 回だけ読む。
    /// </summary>
    public static byte[] ReadAround(CdDrive d, CdTrack t, int margin, int audioEnd, CancellationToken ct)
    {
        var extra = (int)Math.Ceiling(2.0 * margin / AccurateRipSamples);
        var wide = new CdTrack { Number = t.Number, StartLba = t.StartLba, EndLba = t.EndLba + extra, IsAudio = true };
        return ReadTrack(d, wide, audioEnd, verify: false, null, ct, -margin).Pcm;
    }
    private const int AccurateRipSamples = 588;

    /// <summary>範囲外 (0 より前・音楽部分の後) は無音で埋めて読む。</summary>
    private static bool ReadClipped(CdDrive d, int lba, int n, byte[] buf, int off, int audioEnd)
    {
        var from = Math.Max(lba, 0); var to = Math.Min(lba + n, audioEnd);
        if (from >= to) { Array.Clear(buf, off, n * CdDrive.SectorBytes); return true; }
        if (from > lba) Array.Clear(buf, off, (from - lba) * CdDrive.SectorBytes);
        if (to < lba + n) Array.Clear(buf, off + (to - lba) * CdDrive.SectorBytes, (lba + n - to) * CdDrive.SectorBytes);
        return d.ReadRaw(from, to - from, buf, off + (from - lba) * CdDrive.SectorBytes);
    }

    private static byte[] ReadPass(CdDrive d, CdTrack t, int audioEnd, HashSet<int> bad, Action<double> progress, CancellationToken ct)
    {
        var data = new byte[(long)t.Sectors * CdDrive.SectorBytes];
        var one = new byte[CdDrive.SectorBytes];
        for (var lba = t.StartLba; lba < t.EndLba; lba += Chunk)
        {
            ct.ThrowIfCancellationRequested();
            var n = Math.Min(Chunk, t.EndLba - lba);
            var off = (lba - t.StartLba) * CdDrive.SectorBytes;
            var ok = false;
            for (var k = 0; k < 3 && !ok; k++) ok = ReadClipped(d, lba, n, data, off, audioEnd);
            if (!ok)
            {
                // 1 セクターずつ読み直し、それでも読めなければ無音で埋める
                for (var s = 0; s < n; s++)
                {
                    var got = false;
                    for (var k = 0; k < 5 && !got; k++) got = ReadClipped(d, lba + s, 1, one, 0, audioEnd);
                    if (got) one.CopyTo(data, off + s * CdDrive.SectorBytes);
                    else { Array.Clear(data, off + s * CdDrive.SectorBytes, CdDrive.SectorBytes); bad.Add(lba + s); }
                }
            }
            progress((double)(lba - t.StartLba + n) / t.Sectors);
        }
        return data;
    }

    private static void FlushCache(CdDrive d, int lba, int audioEnd, byte[] buf)
    {
        // 今の位置から離れたところ (できれば 3 万セクター = 約 70MB 先) を少し読むと、多くのドライブで先読みのキャッシュが入れ替わる
        var far = lba + 30000 < audioEnd - Chunk ? lba + 30000 : Math.Max(0, lba - 30000);
        if (Math.Abs(far - lba) < 2000) far = lba > audioEnd / 2 ? 0 : Math.Max(0, audioEnd - Chunk);
        try { d.ReadRaw(far, Math.Min(Chunk, Math.Max(1, audioEnd - far)), buf); } catch { }
    }

    // ---- 保存 ----

    /// <summary>PCM (44.1kHz 16bit ステレオ) を指定の形式で保存する。</summary>
    public static void Save(byte[] pcm, RipFormat format, string path, string? ffmpeg, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".part";
        try
        {
            if (format == RipFormat.Wav)
            {
                using var fs = File.Create(tmp);
                WriteWav(fs, pcm);
            }
            else
            {
                if (ffmpeg == null) throw new InvalidOperationException("ffmpeg.exe が見つかりません (WAV 以外の形式で保存するのに必要です)");
                EncodeWithFfmpeg(ffmpeg, pcm, RipFormats.FfmpegArgs(format), tmp, ct);
            }
            File.Move(tmp, path, overwrite: false);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    public static void WriteWav(Stream s, byte[] pcm)
    {
        using var w = new BinaryWriter(s, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(44100 * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
    }

    private static void EncodeWithFfmpeg(string ffmpeg, byte[] pcm, string[] codec, string output, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true,
        };
        foreach (var x in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "s16le", "-ar", "44100", "-ac", "2", "-i", "pipe:0", "-map_metadata", "-1" })
            psi.ArgumentList.Add(x);
        foreach (var x in codec) psi.ArgumentList.Add(x);
        psi.ArgumentList.Add(output); // PCM は標準入力から渡す
        using var p = Process.Start(psi) ?? throw new IOException("ffmpeg を起動できません");
        var err = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.ReadToEndAsync();
        using (ct.Register(() => { try { p.Kill(); } catch { } }))
        {
            try
            {
                var stdin = p.StandardInput.BaseStream;
                for (var off = 0; off < pcm.Length; off += 1 << 20)
                {
                    ct.ThrowIfCancellationRequested();
                    stdin.Write(pcm, off, Math.Min(1 << 20, pcm.Length - off));
                }
                stdin.Close();
            }
            catch (IOException) { /* ffmpeg が先に終了した (下でエラーとして扱う) */ }
            p.WaitForExit();
        }
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0 || !File.Exists(output))
            throw new IOException("変換できませんでした: " + (err.Result.Trim() is { Length: > 0 } e ? e.Split('\n')[0] : $"ffmpeg 終了コード {p.ExitCode}"));
    }

    // ---- CRC32 ----

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        var c = (uint)i;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
