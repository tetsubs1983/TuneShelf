using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuneShelf.Core;

/// <summary>
/// ライブラリのキャッシュ (読み込んだタグ・曲の長さ・アートワークの情報)。
/// 次回起動時はファイルのサイズと更新日時が同じならタグを読み直さずにここから表示するので、大きなライブラリでもすぐ開ける。
/// アートワークの画像そのものは保存せず、表示するときにファイルから読む。
/// </summary>
public static class LibraryCache
{
    public sealed class Art
    {
        public string Mime { get; set; } = "";
        public int W { get; set; }
        public int H { get; set; }
        public bool Jpeg { get; set; }
        public bool Png { get; set; }
        public bool Prog { get; set; }
        public bool Cmyk { get; set; }
        public bool Front { get; set; } = true;
        public bool Ok { get; set; } = true;
        public int Len { get; set; }
        public string Hash { get; set; } = "";
    }

    public sealed class Entry
    {
        public string P { get; set; } = "";
        public long S { get; set; }
        public long M { get; set; }
        public Dictionary<string, string> T { get; set; } = [];
        public string Fmt { get; set; } = "";
        public string Codec { get; set; } = "";
        public int Br { get; set; }
        public int Sr { get; set; }
        public long Ms { get; set; }
        public string Tf { get; set; } = "";
        public int Pc { get; set; }
        public Art? A { get; set; }
    }

    private sealed class FileData
    {
        public int Version { get; set; } = 1;
        public List<Entry> Entries { get; set; } = [];
    }

    private static readonly Dictionary<string, Entry> _map = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _lock = new();
    private static bool _dirty;
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public static int Count { get { lock (_lock) return _map.Count; } }

    /// <summary>キャッシュファイル (gzip 圧縮の JSON) を読み込む。壊れていれば空から始める。</summary>
    public static void Load(string file)
    {
        lock (_lock)
        {
            _map.Clear(); _dirty = false;
            try
            {
                if (!File.Exists(file)) return;
                using var fs = File.OpenRead(file);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                var data = JsonSerializer.Deserialize<FileData>(gz, Json);
                if (data?.Version != 1) return;
                foreach (var e in data.Entries) _map[e.P] = e;
            }
            catch { _map.Clear(); }
        }
    }

    /// <summary>変更があれば保存する (一時ファイルに書いてから差し替え)。</summary>
    public static void Save(string file)
    {
        List<Entry> entries;
        lock (_lock)
        {
            if (!_dirty) return;
            entries = _map.Values.ToList();
            _dirty = false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
                JsonSerializer.Serialize(gz, new FileData { Entries = entries }, Json);
            File.Move(tmp, file, overwrite: true);
        }
        catch { lock (_lock) _dirty = true; }
    }

    /// <summary>サイズと更新日時が一致すればキャッシュから TrackFile を作る。</summary>
    public static TrackFile? TryGet(string path, long size, DateTime modifiedUtc)
    {
        Entry? e;
        lock (_lock) if (!_map.TryGetValue(path, out e)) return null;
        if (e.S != size || e.M != modifiedUtc.Ticks) return null;

        var tags = new TrackTags();
        foreach (var (k, v) in e.T) if (Enum.TryParse<TagField>(k, out var f)) tags[f] = v;
        TrackFile? tf = null;
        ArtworkInfo? art = e.A is { } a ? new ArtworkInfo
        {
            Loader = () => TagIO.ReadFrontPicture(tf!.Path),
            Mime = a.Mime, Width = a.W, Height = a.H, IsJpeg = a.Jpeg, IsPng = a.Png, IsProgressive = a.Prog, IsCmyk = a.Cmyk,
            IsFrontCover = a.Front, Decodable = a.Ok, Length = a.Len, Hash = a.Hash,
        } : null;
        tf = new TrackFile
        {
            Path = path, Tags = tags, Size = e.S, ModifiedUtc = new DateTime(e.M, DateTimeKind.Utc),
            Format = e.Fmt, Codec = e.Codec, Bitrate = e.Br, SampleRate = e.Sr, Duration = TimeSpan.FromMilliseconds(e.Ms),
            TagFormats = e.Tf, PictureCount = e.Pc, Artwork = art,
        };
        return tf;
    }

    /// <summary>読み込んだ・保存した曲の情報を記録する (読み込みエラーの曲は記録しない)。</summary>
    public static void Put(TrackFile f)
    {
        if (f.ReadError != null || f.ModifiedUtc == default) { Remove(f.Path); return; }
        var e = new Entry
        {
            P = f.Path, S = f.Size, M = f.ModifiedUtc.Ticks,
            T = TrackTags.AllFields.Where(x => f.Tags[x] != "").ToDictionary(x => x.ToString(), x => f.Tags[x]),
            Fmt = f.Format, Codec = f.Codec, Br = f.Bitrate, Sr = f.SampleRate, Ms = (long)f.Duration.TotalMilliseconds, Tf = f.TagFormats, Pc = f.PictureCount,
            A = f.Artwork is { } a ? new Art
            {
                Mime = a.Mime, W = a.Width, H = a.Height, Jpeg = a.IsJpeg, Png = a.IsPng, Prog = a.IsProgressive, Cmyk = a.IsCmyk,
                Front = a.IsFrontCover, Ok = a.Decodable, Len = a.Length, Hash = a.Hash,
            } : null,
        };
        lock (_lock) { _map[f.Path] = e; _dirty = true; }
    }

    public static void Remove(string path)
    {
        lock (_lock) if (_map.Remove(path)) _dirty = true;
    }

    /// <summary>ファイルを移動したらキャッシュの場所も付け替える。</summary>
    public static void Rename(string from, string to)
    {
        lock (_lock)
        {
            if (!_map.Remove(from, out var e)) return;
            e.P = to; _map[to] = e; _dirty = true;
        }
    }

    /// <summary>フォルダを読み直したとき、そのフォルダ以下で見つからなくなったファイルの記録を消す。</summary>
    public static void PruneUnder(string root, ICollection<string> present)
    {
        var prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        var set = present as HashSet<string> ?? new HashSet<string>(present, StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var k in _map.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !set.Contains(k)).ToList())
            {
                _map.Remove(k); _dirty = true;
            }
        }
    }

    /// <summary>すべて消す (「キャッシュを使わずに読み直す」用)。</summary>
    public static void Clear()
    {
        lock (_lock) { _map.Clear(); _dirty = true; }
    }
}
