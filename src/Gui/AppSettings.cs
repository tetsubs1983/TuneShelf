using System.IO;
using System.Text.Json;
using TuneShelf.Core;

namespace TuneShelf.Gui;

public sealed class AppSettings
{
    // 書き込み
    public int Id3Version { get; set; } = 3;
    public bool RemoveId3v1 { get; set; } = true;
    public bool PreserveTimestamp { get; set; }

    // アートワーク
    public int ArtworkMaxPixels { get; set; } = 1000;
    public int ArtworkJpegQuality { get; set; } = 90;
    /// <summary>アートワークを設定するとき自動で iPhone 向けに最適化する。</summary>
    public bool AutoOptimizeArtwork { get; set; } = true;
    /// <summary>自動補完で、アートワークのない曲にフォルダ内の cover.jpg などを使う。</summary>
    public bool UseFolderImage { get; set; } = true;

    // オンライン
    public string ITunesCountry { get; set; } = "JP";
    /// <summary>日本のストアでも、海外のアーティストは本国の表記 (カタカナにしない) にする。</summary>
    public bool PreferOriginalNames
    {
        get => TuneShelf.Core.Online.ITunes.PreferOriginalNames;
        set => TuneShelf.Core.Online.ITunes.PreferOriginalNames = value;
    }
    public string GnudbUser { get; set; } = "user";
    public string LookupSource { get; set; } = "iTunes";

    // 整頓
    public string OrganizeTemplate { get; set; } = OrganizeTemplates.Default;
    public string VariousArtistsName { get; set; } = "Various Artists";
    public bool OrganizeCompanions { get; set; } = true;
    public bool OrganizeRemoveEmpty { get; set; } = true;
    public string? LastJournal { get; set; }
    /// <summary>DB から取得した情報を反映したら、保存して ジャンル\アーティスト\アルバム に仕訳する。</summary>
    public bool OrganizeAfterLookup { get; set; } = true;
    /// <summary>そのとき、DB で見つからなかったアルバムや単独の曲も今のタグで仕訳する。</summary>
    public bool SortUnmatchedAfterLookup { get; set; } = true;
    /// <summary>仕訳の前に、ジャンルの親子関係をネット (Wikidata) で調べる。</summary>
    public bool GenreFromWeb { get; set; } = true;
    /// <summary>手で決めた親ジャンル (ジャンルの表記キー → 親ジャンル)。</summary>
    public Dictionary<string, string> GenreOverrides { get; set; } = [];
    public int SettingsVersion { get; set; }

    // ライブラリ: 登録したフォルダ・ドライブ (次回起動時に自動で読み込む)
    public List<string> LibraryFolders { get; set; } = [];
    public bool LoadLibraryOnStartup { get; set; } = true;
    /// <summary>プレイヤーの音量 (0～100)。</summary>
    public int PlayerVolume { get; set; } = 80;
    /// <summary>プレイヤーの連続再生。</summary>
    public bool PlayerAutoNext { get; set; } = true;
    /// <summary>APE・WavPack・DSF などを再生する ffmpeg.exe (空なら自動で探す)。</summary>
    public string? FfmpegPath { get; set; }
    /// <summary>タグの復旧で使う AcoustID (音声指紋のデータベース) の API キー。</summary>
    public string? AcoustIdKey { get; set; }
    /// <summary>ファイル名の復旧 (タグから付け直す) の書式。</summary>
    public string? RenameTemplate { get; set; }
    /// <summary>まとめて編集の「反映の後」(0 = 何もしない、1 = 保存、2 = 保存して仕訳)。</summary>
    public int BulkEditAfter { get; set; }
    /// <summary>アーティストごとのジャンル統一の「そろえた後」(0 = 何もしない、1 = 保存、2 = 保存して仕訳)。</summary>
    public int GenreUnifyAfter { get; set; } = 2;
    /// <summary>ジャンル統一で、国・地域のジャンル (J-Pop / K-Pop / C-Pop など) にも付け替える。</summary>
    public bool GenreRegional { get; set; } = true;
    /// <summary>重複を探す: 音声データが同じファイル / 曲名・アーティスト・長さが同じ曲 / 別のアルバムの同じ曲も。</summary>
    public bool DupAudio { get; set; } = true;
    public bool DupTags { get; set; } = true;
    public bool DupAcrossAlbums { get; set; }
    /// <summary>重複を探す: チェックした曲を 0 = 「_未整理\重複」へ移す、1 = ごみ箱へ。</summary>
    public int DupAction { get; set; }
    /// <summary>アートワークをまとめて探す: 表示するアルバム (0 = ない曲があるアルバム、1 = 全曲にない、2 = あるアルバム、3 = すべて、4 = 小さい画像)。</summary>
    public int ArtBatchFilter { get; set; }
    /// <summary>アートワークをまとめて探す: 設定した後 (0 = 何もしない、1 = 保存)。</summary>
    public int ArtBatchAfter { get; set; }
    /// <summary>調べたアーティストの国の記録。</summary>
    public static string ArtistCountriesPath => Path.Combine(Dir, "artist-countries.json");
    /// <summary>CD 取り込み: 形式・確認読み・終わったら取り出す・保存先の登録フォルダ。</summary>
    public RipFormat RipFormat { get; set; } = RipFormat.Flac;
    public bool RipVerify { get; set; } = true;
    public bool RipEject { get; set; } = true;
    public string? RipLibrary { get; set; }
    public bool RipLog { get; set; } = true;
    /// <summary>ドライブの型番ごとの読み取りオフセット (サンプル数)。</summary>
    public Dictionary<string, int> RipOffsets { get; set; } = new();

    // 画面
    public List<string> RecentFolders { get; set; } = [];
    public List<string> HiddenColumns { get; set; } = ["TitleSort", "ArtistSort", "AlbumArtistSort", "AlbumSort", "Comment", "Composer", "DiscCount", "TagFormats", "Size", "Folder"];
    public string TreeMode { get; set; } = "Genre";
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }

    public ArtworkPolicy ArtworkPolicy => new(ArtworkMaxPixels, ArtworkJpegQuality);
    public WriteOptions WriteOptions => new() { Id3Version = Id3Version, RemoveId3v1 = RemoveId3v1, PreserveTimestamp = PreserveTimestamp };

    /// <summary>設定の保存先。環境変数 TUNESHELF_DATA があればそこを使う (動作確認で本来の設定を汚さないため)。</summary>
    public static string Dir => Environment.GetEnvironmentVariable("TUNESHELF_DATA") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TuneShelf");
    public static string JournalDir => Path.Combine(Dir, "整頓の記録");
    /// <summary>ライブラリのキャッシュ (タグなど)。消してもよい (次回はファイルから読み直す)。</summary>
    /// <summary>ネット (Wikidata) から取得した音楽ジャンルのつながり。</summary>
    public static string GenreWebPath => Path.Combine(Dir, "wikidata-genres.json.gz");

    public static string CachePath => Environment.GetEnvironmentVariable("TUNESHELF_DATA") is { Length: > 0 } d ? Path.Combine(d, "library-cache.json.gz")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TuneShelf", "library-cache.json.gz");

    /// <summary>フォルダをライブラリに登録 (すでに登録したフォルダの中なら何もしない。中に含むフォルダは統合)。</summary>
    public bool AddLibraryFolder(string folder)
    {
        var full = Norm(folder);
        if (LibraryFolders.Any(f => IsUnder(full, Norm(f)))) return false;
        LibraryFolders.RemoveAll(f => IsUnder(Norm(f), full));
        LibraryFolders.Add(full);
        return true;
    }

    /// <summary>path が folder 自身かその中にあるか。</summary>
    public static bool IsUnder(string path, string folder)
    {
        var p = Norm(path); var f = Norm(folder);
        return string.Equals(p, f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string Norm(string p)
    {
        try { p = Path.GetFullPath(p); } catch { }
        return p.Length > 3 ? p.TrimEnd('\\') : p; // "D:\" はそのまま
    }

    /// <summary>このファイルが入っている登録フォルダ (いちばん内側)。</summary>
    public string? LibraryRootOf(string path) =>
        LibraryFolders.Where(f => IsUnder(path, f)).OrderByDescending(f => f.Length).FirstOrDefault();
    private static string FilePath => Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        TuneShelf.Core.Online.ITunes.OriginalNamesCachePath ??= Path.Combine(Dir, "artist-original-names.json");
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) is { } s)
            {
                // v0.3: 整頓の既定を「ジャンル\アーティスト\アルバム」に変更 (旧既定のままなら移行)
                if (s.SettingsVersion < 2 && s.OrganizeTemplate == OrganizeTemplates.ArtistAlbumYear) s.OrganizeTemplate = OrganizeTemplates.GenreTree;
                // v0.4: 既定を「親ジャンル\サブジャンル\アーティスト\アルバム」に変更
                if (s.SettingsVersion < 3 && s.OrganizeTemplate == OrganizeTemplates.GenreArtistAlbum) s.OrganizeTemplate = OrganizeTemplates.GenreTree;
                s.SettingsVersion = 3;
                return s;
            }
        }
        catch { }
        return new() { SettingsVersion = 3 };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { }
    }

    public void AddRecent(string folder)
    {
        RecentFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        RecentFolders.Insert(0, folder);
        if (RecentFolders.Count > 10) RecentFolders.RemoveRange(10, RecentFolders.Count - 10);
    }
}
