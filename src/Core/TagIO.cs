using System.IO;
using TagLib;

namespace TuneShelf.Core;

/// <summary>書き込み時の挙動。</summary>
public sealed class WriteOptions
{
    /// <summary>MP3 の ID3v2 バージョン (3 = iPhone/iTunes で最も確実、4 = 最新)。</summary>
    public int Id3Version { get; set; } = 3;
    /// <summary>ID3v1 (日本語が化ける古い形式) を削除する。</summary>
    public bool RemoveId3v1 { get; set; } = true;
    /// <summary>ファイルの更新日時を保存前の値に戻す。</summary>
    public bool PreserveTimestamp { get; set; }
}

/// <summary>アートワークの変更指示。</summary>
public sealed record ArtworkChange(byte[]? NewImage)
{
    public static ArtworkChange Remove => new((byte[]?)null);
    public bool IsRemove => NewImage == null;
}

public static class TagIO
{
    public static readonly string[] Extensions =
    [
        ".mp3", ".m4a", ".m4b", ".m4p", ".mp4", ".aac", ".alac", ".flac", ".ogg", ".oga", ".opus",
        ".wma", ".asf", ".wav", ".aif", ".aiff", ".aifc", ".ape", ".wv", ".mpc", ".dsf", ".mp2",
    ];

    public static bool IsAudio(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static readonly object _id3Lock = new();

    public static TrackFile Read(string path)
    {
        long size = 0; DateTime mtime = default;
        try { var fi = new FileInfo(path); size = fi.Length; mtime = fi.LastWriteTimeUtc; } catch { }
        try
        {
            TagLib.File f;
            try { f = TagLib.File.Create(path, ReadStyle.Average); }
            catch (CorruptFileException)
            {
                // 音声部分が壊れていて長さなどが読めなくても、タグだけは読めることが多い (仕訳できるように)
                f = TagLib.File.Create(path, ReadStyle.None);
            }
            using var _ = f;
            var t = f.Tag;
            var tags = new TrackTags
            {
                [TagField.Title] = t.Title ?? "",
                [TagField.Artist] = Join(t.Performers),
                [TagField.AlbumArtist] = Join(t.AlbumArtists),
                [TagField.Album] = t.Album ?? "",
                [TagField.Genre] = Join(t.Genres),
                [TagField.Year] = t.Year.ToString(),
                [TagField.Track] = t.Track.ToString(),
                [TagField.TrackCount] = t.TrackCount.ToString(),
                [TagField.Disc] = t.Disc.ToString(),
                [TagField.DiscCount] = t.DiscCount.ToString(),
                [TagField.Composer] = Join(t.Composers),
                [TagField.Comment] = t.Comment ?? "",
                [TagField.Compilation] = GetCompilation(f) ? "1" : "",
                [TagField.TitleSort] = t.TitleSort ?? "",
                [TagField.ArtistSort] = Join(t.PerformersSort),
                [TagField.AlbumArtistSort] = Join(t.AlbumArtistsSort),
                [TagField.AlbumSort] = t.AlbumSort ?? "",
            };

            ArtworkInfo? art = null;
            var pics = t.Pictures ?? [];
            if (pics.Length > 0)
            {
                var front = pics.FirstOrDefault(p => p.Type == PictureType.FrontCover) ?? pics[0];
                art = Artwork.Inspect(front.Data.Data, front.Type == PictureType.FrontCover);
            }

            var props = f.Properties;
            var codec = props?.Codecs?.FirstOrDefault(c => c != null)?.Description ?? "";
            return new TrackFile
            {
                Path = path, Tags = tags, Size = size, ModifiedUtc = mtime,
                Format = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
                Codec = codec,
                Bitrate = props?.AudioBitrate ?? 0,
                SampleRate = props?.AudioSampleRate ?? 0,
                Duration = props?.Duration ?? TimeSpan.Zero,
                TagFormats = f.TagTypesOnDisk.ToString().Replace(", ", "+"),
                Artwork = art,
                PictureCount = pics.Length,
            };
        }
        catch (Exception ex)
        {
            return new TrackFile
            {
                Path = path, Tags = new TrackTags(), Size = size,
                Format = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
                ReadError = ex is UnsupportedFormatException ? "未対応の形式" : ex is CorruptFileException ? "ファイルが壊れています" : ex.Message,
            };
        }
    }

    /// <summary>タグとアートワークを書き込む。tags が null ならテキストタグは変更しない。</summary>
    public static void Write(string path, TrackTags? tags, ArtworkChange? artwork, WriteOptions opt)
    {
        var attr = System.IO.File.GetAttributes(path);
        if (attr.HasFlag(FileAttributes.ReadOnly)) System.IO.File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
        var mtime = System.IO.File.GetLastWriteTimeUtc(path);

        // ID3v2 の既定バージョンは static 設定なので書き込み全体を直列化する
        lock (_id3Lock)
        {
            TagLib.Id3v2.Tag.DefaultVersion = (byte)(opt.Id3Version == 4 ? 4 : 3);
            TagLib.Id3v2.Tag.ForceDefaultVersion = true;
            TagLib.Id3v2.Tag.DefaultEncoding = StringType.UTF16;
            TagLib.Id3v2.Tag.ForceDefaultEncoding = opt.Id3Version != 4;

            using var f = TagLib.File.Create(path, ReadStyle.Average);
            var isMpeg = f is TagLib.Mpeg.AudioFile || f is TagLib.Aac.File;
            if (isMpeg)
            {
                // MP3 は必ず ID3v2 を持たせる (iPhone はこれしか読まない)
                f.GetTag(TagTypes.Id3v2, true);
                if (opt.RemoveId3v1) f.RemoveTags(TagTypes.Id3v1);
                f.RemoveTags(TagTypes.Ape); // MP3 の APE タグは iTunes が無視するので混乱の元
            }
            var t = f.Tag;

            if (tags != null)
            {
                t.Title = Null(tags[TagField.Title]);
                t.Performers = Arr(tags[TagField.Artist]);
                t.AlbumArtists = Arr(tags[TagField.AlbumArtist]);
                t.Album = Null(tags[TagField.Album]);
                t.Genres = Arr(tags[TagField.Genre]);
                t.Year = tags.Number(TagField.Year);
                t.Track = tags.Number(TagField.Track);
                t.TrackCount = tags.Number(TagField.TrackCount);
                t.Disc = tags.Number(TagField.Disc);
                t.DiscCount = tags.Number(TagField.DiscCount);
                t.Composers = Arr(tags[TagField.Composer]);
                t.Comment = Null(tags[TagField.Comment]);
                t.TitleSort = Null(tags[TagField.TitleSort]);
                t.PerformersSort = Arr(tags[TagField.ArtistSort]);
                t.AlbumArtistsSort = Arr(tags[TagField.AlbumArtistSort]);
                t.AlbumSort = Null(tags[TagField.AlbumSort]);
                SetCompilation(f, tags[TagField.Compilation] == "1");
            }

            if (artwork != null)
            {
                if (artwork.IsRemove) t.Pictures = [];
                else
                {
                    var info = Artwork.Inspect(artwork.NewImage!);
                    t.Pictures =
                    [
                        new Picture(new ByteVector(artwork.NewImage!))
                        {
                            Type = PictureType.FrontCover,
                            MimeType = info.IsPng ? "image/png" : "image/jpeg",
                            Description = "",
                        },
                    ];
                }
            }

            f.Save();
        }
        if (opt.PreserveTimestamp) System.IO.File.SetLastWriteTimeUtc(path, mtime);
    }

    /// <summary>表紙の画像だけ読む (キャッシュから読み込んだ曲のアートワークを、表示するときに取り出す)。</summary>
    public static byte[] ReadFrontPicture(string path)
    {
        try
        {
            using var f = TagLib.File.Create(path, ReadStyle.None);
            var pics = f.Tag.Pictures ?? [];
            if (pics.Length == 0) return [];
            return (pics.FirstOrDefault(p => p.Type == PictureType.FrontCover) ?? pics[0]).Data.Data;
        }
        catch { return []; }
    }

    private static bool GetCompilation(TagLib.File f)
    {
        try
        {
            if (f.GetTag(TagTypes.Id3v2) is TagLib.Id3v2.Tag id3 && id3.IsCompilation) return true;
            if (f.GetTag(TagTypes.Apple) is TagLib.Mpeg4.AppleTag apple && apple.IsCompilation) return true;
            if (f.GetTag(TagTypes.Xiph) is TagLib.Ogg.XiphComment x && x.IsCompilation) return true;
            if (f.GetTag(TagTypes.Ape) is TagLib.Ape.Tag ape && ape.GetItem("Compilation")?.ToString() == "1") return true;
            if (f.GetTag(TagTypes.Asf) is TagLib.Asf.Tag asf && asf.GetDescriptorString("WM/IsCompilation") is "1" or "true") return true;
        }
        catch { }
        return false;
    }

    private static void SetCompilation(TagLib.File f, bool on)
    {
        if (f.GetTag(TagTypes.Id3v2) is TagLib.Id3v2.Tag id3) id3.IsCompilation = on;
        if (f.GetTag(TagTypes.Apple) is TagLib.Mpeg4.AppleTag apple) apple.IsCompilation = on;
        if (f.GetTag(TagTypes.Xiph) is TagLib.Ogg.XiphComment x) x.IsCompilation = on;
        if (f.GetTag(TagTypes.Ape) is TagLib.Ape.Tag ape) ape.SetValue("Compilation", on ? "1" : "");
        if (f.GetTag(TagTypes.Asf) is TagLib.Asf.Tag asf) asf.SetDescriptorString(on ? "1" : "", "WM/IsCompilation");
    }

    private static string Join(string[]? a) => a == null ? "" : string.Join("; ", a.Where(s => !string.IsNullOrWhiteSpace(s)));
    private static string? Null(string s) => string.IsNullOrEmpty(s) ? null : s;
    private static string[] Arr(string s) => string.IsNullOrEmpty(s) ? [] : [s];

    /// <summary>フォルダ以下の音源ファイルを列挙 (アクセスできないフォルダは飛ばす)。</summary>
    public static IEnumerable<string> EnumerateAudio(string root)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        return Directory.EnumerateFiles(root, "*", opts).Where(IsAudio);
    }
}
