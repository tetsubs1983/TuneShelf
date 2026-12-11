namespace TuneShelf.Core.Online;

/// <summary>DB から得たアルバム候補。ソースが違っても同じ形で扱う。</summary>
public sealed class ReleaseCandidate
{
    public required string Source { get; init; }       // "MusicBrainz" / "iTunes" / "gnudb"
    public required string Id { get; init; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string ArtistSort { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Country { get; set; } = "";
    public string Label { get; set; } = "";
    public string FormatInfo { get; set; } = "";
    public int TrackCount { get; set; }
    public int DiscCount { get; set; } = 1;
    public string? ArtworkUrl { get; set; }
    public string? ArtworkThumbUrl { get; set; }
    public bool IsCompilation { get; set; }
    public List<ReleaseTrack> Tracks { get; set; } = [];
    /// <summary>曲目まで取得済みか (検索結果の段階では false のことがある)。</summary>
    public bool Detailed { get; set; }
    /// <summary>手元の曲との一致度 (0..100)。</summary>
    public int Score { get; set; }
    /// <summary>MusicBrainz のリリースグループ ID (ジャンルを後から引くため)。</summary>
    public string GroupId { get; set; } = "";

    public string Display => $"{Title} — {Artist}";
}

public sealed class ReleaseTrack
{
    public int Disc { get; set; } = 1;
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public TimeSpan Length { get; set; }
}

/// <summary>画像検索の候補。</summary>
public sealed class ArtworkCandidate
{
    public required string Source { get; init; }
    public required string Url { get; init; }
    public string ThumbUrl { get; init; } = "";
    public string Caption { get; set; } = "";
    /// <summary>候補のアルバム名・アーティスト (一致度の計算用)。</summary>
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    /// <summary>画像の大きさ (分かれば。1 辺のピクセル)。</summary>
    public int Size { get; init; }
    /// <summary>探したアルバム名・アーティストとの一致度 (0..1)。</summary>
    public double Score { get; set; }
}
