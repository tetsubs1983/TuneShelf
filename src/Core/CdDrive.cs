using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TuneShelf.Core.Online;

namespace TuneShelf.Core;

/// <summary>CD の 1 トラック。位置の単位は 1/75 秒のセクター (LBA。プリギャップ 150 を含まない)。</summary>
public sealed class CdTrack
{
    public int Number { get; init; }
    public int StartLba { get; init; }
    /// <summary>終わり (このセクターは含まない)。</summary>
    public int EndLba { get; init; }
    public bool IsAudio { get; init; }
    /// <summary>プリエンファシス付きで録音されている (古い CD の一部)。</summary>
    public bool PreEmphasis { get; init; }
    public int Sectors => EndLba - StartLba;
    public TimeSpan Length => TimeSpan.FromSeconds(Sectors / 75.0);
}

/// <summary>CD に書き込まれた曲名など (CD-Text)。</summary>
public sealed class CdText
{
    public string Album { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public Dictionary<int, string> Titles { get; } = new();
    public Dictionary<int, string> Artists { get; } = new();
    public bool IsEmpty => Album == "" && AlbumArtist == "" && Titles.Count == 0;
}

/// <summary>
/// 光学ドライブから音楽 CD を直接読む (Windows 標準の CD-ROM ドライバー経由。管理者権限は不要)。
/// </summary>
public sealed class CdDrive : IDisposable
{
    public const int SectorBytes = 2352;
    /// <summary>1 回に読むセクター数 (64KB 以内)。</summary>
    public const int MaxSectorsPerRead = 26;

    private readonly SafeFileHandle _h;
    public string Drive { get; }

    private CdDrive(string drive, SafeFileHandle h) { Drive = drive; _h = h; }

    public static IEnumerable<string> Drives() => DiscToc.CdDrives();

    public static CdDrive Open(string drive)
    {
        drive = drive.TrimEnd('\\');
        var h = CreateFile($@"\\.\{drive}", 0x80000000 | 0x40000000 /*GENERIC_READ|WRITE (取り出しに必要)*/, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) h = CreateFile($@"\\.\{drive}", 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"{drive} を開けません");
        return new CdDrive(drive, h);
    }

    /// <summary>ディスクが入っていて読める状態か。</summary>
    public bool HasMedia() => DeviceIoControl(_h, 0x2D4800 /*IOCTL_STORAGE_CHECK_VERIFY*/, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

    /// <summary>目次を読む (データトラックも含む)。</summary>
    public List<CdTrack> ReadTracks()
    {
        var buf = new byte[804];
        if (!DeviceIoControl(_h, 0x00024000 /*IOCTL_CDROM_READ_TOC*/, IntPtr.Zero, 0, buf, buf.Length, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CD の目次を読めません (ディスクが入っていないか、音楽 CD ではありません)");
        int first = buf[2], last = buf[3];
        var entries = new List<(int No, int Lba, int Control)>();
        for (var i = 0; i <= last - first + 1; i++)
        {
            var b = 4 + i * 8;
            var lba = buf[b + 5] * 60 * 75 + buf[b + 6] * 75 + buf[b + 7] - 150; // MSF → LBA
            entries.Add((buf[b + 2], lba, buf[b + 1] & 0x0F));
            if (buf[b + 2] == 0xAA) break;
        }
        var tracks = new List<CdTrack>();
        for (var i = 0; i + 1 < entries.Count; i++)
        {
            var e = entries[i];
            var audio = (e.Control & 0x4) == 0;
            var end = entries[i + 1].Lba;
            // CD-EXTRA: 最後の音楽トラックとデータトラックの間には 11400 セクターのすき間がある
            if (audio && (entries[i + 1].Control & 0x4) != 0 && entries[i + 1].No != 0xAA) end -= 11400;
            tracks.Add(new CdTrack { Number = e.No, StartLba = e.Lba, EndLba = end, IsAudio = audio, PreEmphasis = audio && (e.Control & 0x1) != 0 });
        }
        if (!tracks.Any(t => t.IsAudio)) throw new InvalidOperationException("音楽トラックがありません");
        return tracks;
    }

    /// <summary>DB 検索用の目次 (音楽トラックのみ)。</summary>
    public static DiscToc TocOf(IReadOnlyList<CdTrack> tracks)
    {
        var audio = tracks.Where(t => t.IsAudio).ToList();
        return new DiscToc { Offsets = audio.Select(t => t.StartLba + 150).ToArray(), LeadOut = audio[^1].EndLba + 150 };
    }

    /// <summary>音声セクターを読む (1 セクター 2352 バイト、44.1kHz 16bit ステレオ)。読めなければ false。</summary>
    public bool ReadRaw(int lba, int count, byte[] buf, int offset = 0)
    {
        if (count <= 0 || count > MaxSectorsPerRead) throw new ArgumentOutOfRangeException(nameof(count));
        var info = new byte[16];
        BitConverter.GetBytes((long)lba * 2048).CopyTo(info, 0); // DiskOffset (2048 バイト単位で指定する決まり)
        BitConverter.GetBytes(count).CopyTo(info, 8);              // SectorCount
        BitConverter.GetBytes(2).CopyTo(info, 12);                 // TrackMode = CDDA
        var tmp = offset == 0 ? buf : new byte[count * SectorBytes];
        var gch = GCHandle.Alloc(info, GCHandleType.Pinned);
        try
        {
            var ok = DeviceIoControl(_h, 0x0002403E /*IOCTL_CDROM_RAW_READ*/, gch.AddrOfPinnedObject(), info.Length, tmp, count * SectorBytes, out var got, IntPtr.Zero);
            if (!ok || got != count * SectorBytes) return false;
        }
        finally { gch.Free(); }
        if (tmp != buf) Buffer.BlockCopy(tmp, 0, buf, offset, count * SectorBytes);
        return true;
    }

    /// <summary>CD-Text を読む (無ければ null)。</summary>
    public CdText? ReadCdText()
    {
        var req = new byte[4] { 5 /*CDROM_READ_TOC_EX_FORMAT_CDTEXT*/, 0, 0, 0 };
        var buf = new byte[0x10000];
        var gch = GCHandle.Alloc(req, GCHandleType.Pinned);
        int got;
        try
        {
            if (!DeviceIoControl(_h, 0x00024054 /*IOCTL_CDROM_READ_TOC_EX*/, gch.AddrOfPinnedObject(), req.Length, buf, buf.Length, out got, IntPtr.Zero)) return null;
        }
        finally { gch.Free(); }
        var len = Math.Min(got, (buf[0] << 8 | buf[1]) + 2);
        return ParseCdText(buf.AsSpan(4, Math.Max(0, len - 4)));
    }

    /// <summary>CD-Text のパック (18 バイトずつ) を解釈する。ブロック 0 (最初の言語) だけを使う。</summary>
    public static CdText? ParseCdText(ReadOnlySpan<byte> packs)
    {
        var n = packs.Length / 18;
        if (n == 0) return null;
        // 文字コード: サイズ情報パック (0x8F) の先頭バイト。0x80 = シフト JIS
        var charset = 0;
        for (var i = 0; i < n; i++)
        {
            var p = packs.Slice(i * 18, 18);
            if (p[0] == 0x8F && ((p[3] >> 4) & 7) == 0 && p[1] == 0) { charset = p[4]; break; }
        }
        var streams = new Dictionary<int, (int FirstTrack, List<byte> Bytes, bool Dbcs)>();
        for (var i = 0; i < n; i++)
        {
            var p = packs.Slice(i * 18, 18);
            int type = p[0];
            if (type is not (0x80 or 0x81) || ((p[3] >> 4) & 7) != 0) continue;
            if (!streams.TryGetValue(type, out var s)) streams[type] = s = (p[1] & 0x7F, new List<byte>(), (p[3] & 0x80) != 0);
            s.Bytes.AddRange(p.Slice(4, 12).ToArray());
        }
        if (streams.Count == 0) return null;
        Encoding enc;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            enc = charset == 0x80 || streams.Values.Any(v => v.Dbcs) ? Encoding.GetEncoding(932) : Encoding.Latin1;
        }
        catch { enc = Encoding.Latin1; }

        var text = new CdText();
        foreach (var (type, s) in streams)
        {
            var items = Split(s.Bytes, s.Dbcs || charset == 0x80, enc);
            for (var k = 0; k < items.Count; k++)
            {
                var track = s.FirstTrack + k;
                var v = items[k] == "\t" && k > 0 ? items[k - 1] : items[k]; // TAB は「前と同じ」
                v = v.Trim();
                if (v == "") continue;
                if (track == 0) { if (type == 0x80) text.Album = v; else text.AlbumArtist = v; }
                else (type == 0x80 ? text.Titles : text.Artists)[track] = v;
            }
        }
        return text.IsEmpty ? null : text;

        static List<string> Split(List<byte> bytes, bool dbcs, Encoding enc)
        {
            var list = new List<string>();
            var cur = new List<byte>();
            var step = dbcs ? 2 : 1;
            for (var i = 0; i + step - 1 < bytes.Count; i += step)
            {
                var isNull = bytes[i] == 0 && (!dbcs || bytes[i + 1] == 0);
                if (isNull) { list.Add(enc.GetString(cur.ToArray())); cur.Clear(); }
                else { cur.Add(bytes[i]); if (dbcs) cur.Add(bytes[i + 1]); }
            }
            return list;
        }
    }

    /// <summary>ドライブの型番 (例「HL-DT-ST BDDVDRW CH12NS28」)。オフセットをドライブごとに覚えるのに使う。</summary>
    public string Model()
    {
        var query = new byte[12]; // PropertyId = StorageDeviceProperty, QueryType = Standard
        var buf = new byte[1024];
        var gch = GCHandle.Alloc(query, GCHandleType.Pinned);
        try
        {
            if (!DeviceIoControl(_h, 0x002D1400 /*IOCTL_STORAGE_QUERY_PROPERTY*/, gch.AddrOfPinnedObject(), query.Length, buf, buf.Length, out var got, IntPtr.Zero)) return "";
            string At(int pos)
            {
                var o = BitConverter.ToInt32(buf, pos);
                if (o <= 0 || o >= got) return "";
                var end = Array.IndexOf(buf, (byte)0, o);
                return Encoding.ASCII.GetString(buf, o, (end < 0 ? got : end) - o).Trim();
            }
            var vendor = At(12); var product = At(16); // VendorIdOffset / ProductIdOffset
            if (vendor.Equals("ATA", StringComparison.OrdinalIgnoreCase)) vendor = ""; // 接続方式の名前なので省く
            return string.Join(" ", new[] { vendor, product }.Where(s => s != ""));
        }
        finally { gch.Free(); }
    }

    /// <summary>ディスクを取り出す。</summary>
    public bool Eject() => DeviceIoControl(_h, 0x2D4808 /*IOCTL_STORAGE_EJECT_MEDIA*/, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

    public void Dispose() => _h.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
}
