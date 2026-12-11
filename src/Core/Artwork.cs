using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TuneShelf.Core;

/// <summary>埋め込みアートワークの情報。</summary>
public sealed class ArtworkInfo
{
    /// <summary>画像のバイト列。ライブラリのキャッシュから読んだ場合は、必要になった時点でファイルから読む。</summary>
    public byte[] Data { get => _data ??= Loader?.Invoke() ?? []; init => _data = value; }
    private byte[]? _data;
    /// <summary>キャッシュ由来のときの遅延読み込み。</summary>
    public Func<byte[]>? Loader { get; init; }
    /// <summary>画像のバイト数 (キャッシュ由来でも画像を読まずに分かる)。</summary>
    public int Length { get => _data?.Length ?? _length; init => _length = value; }
    private int _length;
    public string Mime { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsJpeg { get; init; }
    public bool IsPng { get; init; }
    public bool IsProgressive { get; init; }
    public bool IsCmyk { get; init; }
    public bool IsFrontCover { get; init; } = true;
    public bool Decodable { get; init; } = true;

    public string Summary => Decodable ? $"{Width}×{Height} {(IsJpeg ? "JPEG" : IsPng ? "PNG" : Mime)} {TextUtil.FormatSize(Length)}" : "読めない画像";

    /// <summary>ハッシュ (同じアルバムで同じ画像かどうかの判定用)。</summary>
    public string Hash { get => _hash ??= Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Data))[..16]; init => _hash = value; }
    private string? _hash;
}

public sealed record ArtworkPolicy(int MaxPixels = 1000, int JpegQuality = 90);

public static class Artwork
{
    /// <summary>画像バイト列を解析する。解析できなければ Decodable=false。</summary>
    public static ArtworkInfo Inspect(byte[] data, bool frontCover = true)
    {
        var isJpeg = data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8;
        var isPng = data.Length > 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47;
        try
        {
            using var ms = new MemoryStream(data, false);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var f = dec.Frames[0];
            return new ArtworkInfo
            {
                Data = data, IsJpeg = isJpeg, IsPng = isPng,
                Mime = isJpeg ? "image/jpeg" : isPng ? "image/png" : "image/" + (dec.CodecInfo?.FileExtensions?.Split(',')[0].Trim('.') ?? "unknown"),
                Width = f.PixelWidth, Height = f.PixelHeight,
                IsProgressive = isJpeg && IsProgressiveJpeg(data),
                IsCmyk = f.Format == PixelFormats.Cmyk32,
                IsFrontCover = frontCover,
            };
        }
        catch
        {
            return new ArtworkInfo { Data = data, IsJpeg = isJpeg, IsPng = isPng, Mime = isJpeg ? "image/jpeg" : isPng ? "image/png" : "", Decodable = false, IsFrontCover = frontCover };
        }
    }

    /// <summary>JPEG の SOF マーカーを走査してプログレッシブ (SOF2) かどうか判定。</summary>
    public static bool IsProgressiveJpeg(byte[] d)
    {
        var i = 2;
        while (i + 4 < d.Length)
        {
            if (d[i] != 0xFF) { i++; continue; }
            var m = d[i + 1];
            if (m == 0xFF) { i++; continue; }
            if (m is 0xD8 or 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
            if (m == 0xDA) return false; // スキャン開始まで SOF2 が無ければベースライン
            if (m is 0xC2 or 0xC6 or 0xCA or 0xCE) return true;
            if (m is 0xC0 or 0xC1 or 0xC3) return false;
            var len = (d[i + 2] << 8) | d[i + 3];
            i += 2 + len;
        }
        return false;
    }

    /// <summary>iPhone のミュージック (Finder/iTunes 同期) で表示されない、または不安定になりやすい点を列挙する。</summary>
    public static List<string> IPhoneIssues(ArtworkInfo? art, int pictureCount, ArtworkPolicy policy)
    {
        var list = new List<string>();
        if (art == null) { list.Add("アートワークなし"); return list; }
        if (!art.Decodable) list.Add("画像が壊れている/未対応形式");
        if (!art.IsJpeg && !art.IsPng) list.Add("JPEG/PNG 以外");
        if (art.IsProgressive) list.Add("プログレッシブ JPEG");
        if (art.IsCmyk) list.Add("CMYK カラー");
        if (Math.Max(art.Width, art.Height) > Math.Max(policy.MaxPixels, 1500)) list.Add($"大きすぎる ({art.Width}×{art.Height})");
        if (art.Length > 2 * 1024 * 1024) list.Add("ファイルサイズが 2MB 超");
        if (pictureCount > 1) list.Add($"画像が {pictureCount} 枚");
        if (!art.IsFrontCover) list.Add("種類が「表紙」でない");
        return list;
    }

    /// <summary>
    /// iPhone 向けに最適化: RGB・ベースライン JPEG・長辺 MaxPixels 以下・正方形でなければそのまま (切り抜かない)。
    /// </summary>
    public static byte[] OptimizeForIPhone(byte[] data, ArtworkPolicy policy)
    {
        int w, h;
        using (var ms = new MemoryStream(data, false))
        {
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            w = dec.Frames[0].PixelWidth; h = dec.Frames[0].PixelHeight;
        }
        var scale = Math.Min(1.0, (double)policy.MaxPixels / Math.Max(w, h));

        // 縮小はデコーダー側で行う (高品質・どのスレッドでも動く)
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (scale < 1.0)
        {
            if (w >= h) bi.DecodePixelWidth = Math.Max(1, (int)Math.Round(w * scale));
            else bi.DecodePixelHeight = Math.Max(1, (int)Math.Round(h * scale));
        }
        bi.StreamSource = new MemoryStream(data, false);
        bi.EndInit();
        bi.Freeze();

        // 透過は白背景に合成して BGR24 にする (CMYK もここで RGB 化される)
        var bgra = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
        int tw = bgra.PixelWidth, th = bgra.PixelHeight;
        var px = new byte[tw * th * 4];
        bgra.CopyPixels(px, tw * 4, 0);
        var stride = (tw * 3 + 3) & ~3;
        var rgb = new byte[stride * th];
        for (var y = 0; y < th; y++)
            for (var x = 0; x < tw; x++)
            {
                var s = (y * tw + x) * 4; var d = y * stride + x * 3;
                var a = px[s + 3];
                for (var c = 0; c < 3; c++) rgb[d + c] = (byte)((px[s + c] * a + 255 * (255 - a) + 127) / 255);
            }
        var bgr = BitmapSource.Create(tw, th, 96, 96, PixelFormats.Bgr24, null, rgb, stride);

        var enc = new JpegBitmapEncoder { QualityLevel = Math.Clamp(policy.JpegQuality, 50, 100) };
        enc.Frames.Add(BitmapFrame.Create(bgr));
        using var outMs = new MemoryStream();
        enc.Save(outMs);
        return outMs.ToArray();
    }

    /// <summary>表示用の縮小画像 (UI スレッド外でも作れるよう Freeze 済み)。</summary>
    public static BitmapSource? Thumbnail(byte[] data, int decodeSize)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.DecodePixelWidth = decodeSize;
            bi.StreamSource = new MemoryStream(data, false);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}
