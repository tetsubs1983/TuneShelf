namespace TuneShelf.Core;

/// <summary>編集対象になるタグ項目。表計算 UI の列と 1 対 1 で対応する。</summary>
public enum TagField
{
    Title, Artist, AlbumArtist, Album, Genre, Year, Track, TrackCount, Disc, DiscCount,
    Composer, Comment, Compilation, TitleSort, ArtistSort, AlbumArtistSort, AlbumSort,
}

/// <summary>1 曲ぶんのテキスト系タグ。値はすべて文字列で持ち、数値項目は保存時に解釈する。</summary>
public sealed class TrackTags
{
    private readonly Dictionary<TagField, string> _values = new();

    public string this[TagField f]
    {
        get => _values.TryGetValue(f, out var v) ? v : "";
        set => _values[f] = Normalize(f, value);
    }

    public TrackTags Clone()
    {
        var c = new TrackTags();
        foreach (var kv in _values) c._values[kv.Key] = kv.Value;
        return c;
    }

    public bool SameAs(TrackTags other) => AllFields.All(f => this[f] == other[f]);

    public static readonly TagField[] AllFields = Enum.GetValues<TagField>();

    public static bool IsNumeric(TagField f) =>
        f is TagField.Year or TagField.Track or TagField.TrackCount or TagField.Disc or TagField.DiscCount;

    /// <summary>入力値の正規化。前後の空白を除き、数値項目は「3/12」「０３」なども受け付ける。</summary>
    public static string Normalize(TagField f, string? value)
    {
        var s = (value ?? "").Replace("\r", "").Replace("\n", " ").Trim();
        if (f == TagField.Compilation)
        {
            var t = TextUtil.ToHalfWidthAscii(s).ToLowerInvariant();
            return t is "1" or "true" or "yes" or "y" or "はい" or "○" or "✓" or "on" ? "1" : "";
        }
        if (!IsNumeric(f)) return s;
        s = TextUtil.ToHalfWidthAscii(s);
        var slash = s.IndexOf('/');
        if (slash >= 0) s = s[..slash];
        var digits = new string(s.TakeWhile(char.IsAsciiDigit).ToArray());
        if (digits.Length == 0) return "";
        var n = uint.Parse(digits.Length > 9 ? digits[..9] : digits);
        return n == 0 ? "" : n.ToString();
    }

    public uint Number(TagField f) => uint.TryParse(this[f], out var n) ? n : 0;

    public static string DisplayName(TagField f) => f switch
    {
        TagField.Title => "タイトル",
        TagField.Artist => "アーティスト",
        TagField.AlbumArtist => "アルバムアーティスト",
        TagField.Album => "アルバム",
        TagField.Genre => "ジャンル",
        TagField.Year => "年",
        TagField.Track => "トラック",
        TagField.TrackCount => "トラック数",
        TagField.Disc => "ディスク",
        TagField.DiscCount => "ディスク数",
        TagField.Composer => "作曲者",
        TagField.Comment => "コメント",
        TagField.Compilation => "コンピレーション",
        TagField.TitleSort => "読み (タイトル)",
        TagField.ArtistSort => "読み (アーティスト)",
        TagField.AlbumArtistSort => "読み (アルバムアーティスト)",
        TagField.AlbumSort => "読み (アルバム)",
        _ => f.ToString(),
    };
}

/// <summary>ファイルから読み取った 1 曲の情報 (タグ + 技術情報 + アートワーク)。</summary>
public sealed class TrackFile
{
    public required string Path { get; set; }
    public required TrackTags Tags { get; init; }
    public string Format { get; init; } = "";
    public string Codec { get; init; } = "";
    public int Bitrate { get; init; }
    public int SampleRate { get; init; }
    public TimeSpan Duration { get; init; }
    public long Size { get; init; }
    /// <summary>読んだ時点のファイル更新日時 (ライブラリのキャッシュが最新かどうかの判定用)。</summary>
    public DateTime ModifiedUtc { get; init; }
    public string TagFormats { get; init; } = "";
    public ArtworkInfo? Artwork { get; init; }
    public int PictureCount { get; init; }
    public string? ReadError { get; init; }
}
