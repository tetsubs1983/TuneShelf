using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TuneShelf.Core.Online;

/// <summary>CD の目次 (TOC)。単位は 1/75 秒のフレーム。</summary>
public sealed class DiscToc
{
    public required int[] Offsets { get; init; }   // 各トラックの開始位置 (先頭は通常 150)
    public required int LeadOut { get; init; }      // 終端位置
    public bool Estimated { get; init; }

    public int Count => Offsets.Length;

    /// <summary>MusicBrainz の toc パラメータ形式 "1+N+leadout+off1+..."。</summary>
    public string MusicBrainzToc => string.Join("+", new[] { 1, Count, LeadOut }.Concat(Offsets));

    /// <summary>freedb/gnudb のディスク ID (8 桁 16 進)。</summary>
    public string CddbId
    {
        get
        {
            static int DigitSum(int n) { var s = 0; while (n > 0) { s += n % 10; n /= 10; } return s; }
            var n = Offsets.Sum(o => DigitSum(o / 75));
            var t = LeadOut / 75 - Offsets[0] / 75;
            var id = ((uint)(n % 0xFF) << 24) | ((uint)t << 8) | (uint)Count;
            return id.ToString("x8");
        }
    }

    /// <summary>
    /// 1 枚の CD から取り込んだ全曲の長さから TOC を推定する。
    /// FLAC/WAV/ALAC のような可逆形式なら長さが正確なので高確率で一致する (MP3 は誤差であいまい一致になる)。
    /// </summary>
    public static DiscToc FromDurations(IEnumerable<TimeSpan> durations)
    {
        var offs = new List<int>();
        var pos = 150;
        foreach (var d in durations)
        {
            offs.Add(pos);
            pos += (int)Math.Round(d.TotalSeconds * 75);
        }
        return new DiscToc { Offsets = offs.ToArray(), LeadOut = pos, Estimated = true };
    }

    // ---- 実際の CD ドライブから TOC を読む ----

    public static IEnumerable<string> CdDrives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).Select(d => d.Name[..2]);

    public static DiscToc ReadFromDrive(string drive)
    {
        using var h = CreateFile($@"\\.\{drive.TrimEnd('\\')}", 0x80000000 /*GENERIC_READ*/, 3, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"{drive} を開けません");
        var buf = new byte[804];
        if (!DeviceIoControl(h, 0x00024000 /*IOCTL_CDROM_READ_TOC*/, IntPtr.Zero, 0, buf, buf.Length, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CD の目次を読めません (ディスクが入っていないか、音楽 CD ではありません)");
        int first = buf[2], last = buf[3];
        var offsets = new List<int>();
        var leadOut = 0;
        for (var i = 0; i <= last - first + 1; i++)
        {
            var b = 4 + i * 8;
            var control = buf[b + 1] >> 4;
            var trackNo = buf[b + 2];
            var lba = buf[b + 5] * 60 * 75 + buf[b + 6] * 75 + buf[b + 7]; // MSF (150 フレームのプリギャップ込み)
            if (trackNo == 0xAA) { leadOut = lba; break; }
            if ((control & 0x4) != 0)
            {
                // データトラック (CD-EXTRA) はオーディオの終端 = データトラック開始 - 11400
                leadOut = lba - 11400;
                break;
            }
            offsets.Add(lba);
        }
        if (offsets.Count == 0) throw new InvalidOperationException("音楽トラックがありません");
        return new DiscToc { Offsets = offsets.ToArray(), LeadOut = leadOut };
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);
}
