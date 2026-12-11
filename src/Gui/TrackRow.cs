using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>表計算 UI の 1 行 = 1 ファイル。</summary>
public sealed class TrackRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>値の変更を記録する (元に戻す用)。</summary>
    public static UndoManager? Undo { get; set; }
    public static ArtworkPolicy Policy { get; set; } = new();

    private TrackFile _file;
    private TrackTags _original;
    private readonly TrackTags _tags;

    public TrackRow(TrackFile file)
    {
        _file = file;
        _original = file.Tags.Clone();
        // 文字化け (Shift_JIS を西欧文字として書いたタグなど) は直した値を「未保存の変更」として表示する。保存すると UTF-16 で書き直される
        var repaired = file.ReadError == null ? TextRepair.Repair(file.Tags) : null;
        EncodingRepaired = repaired != null;
        _tags = (repaired ?? file.Tags).Clone();
    }

    /// <summary>読み込み時に文字化けを直した (保存すればファイルにも反映)。</summary>
    public bool EncodingRepaired { get; }

    public TrackFile File => _file;
    public TrackTags Tags => _tags;
    public TrackTags OriginalTags => _original;

    // ---------- 編集可能な列 ----------
    public string Title { get => Get(TagField.Title); set => Set(TagField.Title, value); }
    public string Artist { get => Get(TagField.Artist); set => Set(TagField.Artist, value); }
    public string AlbumArtist { get => Get(TagField.AlbumArtist); set => Set(TagField.AlbumArtist, value); }
    public string Album { get => Get(TagField.Album); set => Set(TagField.Album, value); }
    public string Genre { get => Get(TagField.Genre); set => Set(TagField.Genre, value); }
    public string Year { get => Get(TagField.Year); set => Set(TagField.Year, value); }
    public string Track { get => Get(TagField.Track); set => Set(TagField.Track, value); }
    public string TrackCount { get => Get(TagField.TrackCount); set => Set(TagField.TrackCount, value); }
    public string Disc { get => Get(TagField.Disc); set => Set(TagField.Disc, value); }
    public string DiscCount { get => Get(TagField.DiscCount); set => Set(TagField.DiscCount, value); }
    public string Composer { get => Get(TagField.Composer); set => Set(TagField.Composer, value); }
    public string Comment { get => Get(TagField.Comment); set => Set(TagField.Comment, value); }
    public bool Compilation { get => Get(TagField.Compilation) == "1"; set => Set(TagField.Compilation, value ? "1" : ""); }
    public string TitleSort { get => Get(TagField.TitleSort); set => Set(TagField.TitleSort, value); }
    public string ArtistSort { get => Get(TagField.ArtistSort); set => Set(TagField.ArtistSort, value); }
    public string AlbumArtistSort { get => Get(TagField.AlbumArtistSort); set => Set(TagField.AlbumArtistSort, value); }
    public string AlbumSort { get => Get(TagField.AlbumSort); set => Set(TagField.AlbumSort, value); }

    // ---------- 読み取り専用の列 ----------
    public string FileName => Path.GetFileName(_file.Path);
    public string Folder => Path.GetDirectoryName(_file.Path) ?? "";
    public string Format => _file.Format;
    public string Duration => _file.Duration > TimeSpan.Zero ? TextUtil.FormatDuration(_file.Duration) : "";
    public string Bitrate => _file.Bitrate > 0 ? $"{_file.Bitrate} kbps" : "";
    public string Size => TextUtil.FormatSize(_file.Size);
    public string TagFormats => _file.TagFormats;
    public string? ReadError => _file.ReadError;

    /// <summary>並べ替え用の数値。</summary>
    public int TrackNo => (int)_tags.Number(TagField.Track);
    public int DiscNo => (int)Math.Max(1, _tags.Number(TagField.Disc));
    public int YearNo => (int)_tags.Number(TagField.Year);

    public string Get(TagField f) => _tags[f];

    private string? _searchKey;
    /// <summary>検索欄の絞り込み用 (曲名・アーティスト・アルバムアーティスト・アルバム・ジャンル・ファイル名)。タグやファイル名が変わったら作り直す。</summary>
    public string SearchKey => _searchKey ??= SearchText.Key(_tags[TagField.Title], _tags[TagField.Artist], _tags[TagField.AlbumArtist], _tags[TagField.Album], _tags[TagField.Genre], FileName);

    /// <summary>UI からの変更。Undo に記録する。</summary>
    public void Set(TagField f, string? value)
    {
        var nv = TrackTags.Normalize(f, value);
        var old = _tags[f];
        if (old == nv) { Raise(f.ToString()); return; } // 入力の正規化結果を表示に反映
        Undo?.Record(this, f, old, nv);
        SetSilently(f, nv);
    }

    /// <summary>Undo/Redo からの変更 (記録しない)。</summary>
    public void SetSilently(TagField f, string value)
    {
        _tags[f] = value;
        _searchKey = null; _tagsDirty = null;
        Raise(f.ToString());
        if (f == TagField.Track) Raise(nameof(TrackNo));
        if (f == TagField.Disc) Raise(nameof(DiscNo));
        if (f == TagField.Year) Raise(nameof(YearNo));
        RaiseState();
    }

    public bool IsFieldDirty(TagField f) => _tags[f] != _original[f];
    private bool? _tagsDirty;
    /// <summary>タグに未保存の変更がある (件数表示で全曲ぶん何度も調べるので、変わるまで覚えておく)。</summary>
    public bool TagsDirty => _tagsDirty ??= !_tags.SameAs(_original);

    // ---------- アートワーク ----------
    private ArtworkChange? _pendingArtwork;
    private ArtworkInfo? _pendingInfo;

    public ArtworkChange? PendingArtwork => _pendingArtwork;
    public ArtworkInfo? CurrentArtwork => _pendingArtwork == null ? _file.Artwork : _pendingInfo;
    public int CurrentPictureCount => _pendingArtwork == null ? _file.PictureCount : _pendingArtwork.IsRemove ? 0 : 1;

    public void SetArtwork(ArtworkChange? change, bool record = true)
    {
        if (record) Undo?.RecordArtwork(this, _pendingArtwork, change);
        _pendingArtwork = change;
        _pendingInfo = change?.NewImage != null ? Artwork.Inspect(change.NewImage) : null;
        _thumb = null; _thumbTried = false;
        Raise(nameof(Thumbnail)); Raise(nameof(ArtworkSummary)); Raise(nameof(ArtworkDirty)); Raise(nameof(ArtworkSortKey));
        RaiseState();
    }

    public bool ArtworkDirty => _pendingArtwork != null;
    public string ArtworkSummary => CurrentArtwork?.Summary ?? "なし";
    /// <summary>「画像」の列の並べ替え用: アートワークなし → あり (小さい順)。</summary>
    public long ArtworkSortKey => CurrentArtwork is { } a ? 1 + (long)a.Width * a.Height : 0;

    private BitmapSource? _thumb;
    private bool _thumbTried;

    /// <summary>同じ画像 (同じアルバム) の縮小画像は 1 回だけ作る。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BitmapSource?> ThumbCache = new();
    /// <summary>ファイルからの画像の読み込みを同時にやりすぎない。</summary>
    private static readonly SemaphoreSlim ThumbGate = new(3);

    /// <summary>
    /// 表の小さなアートワーク。ライブラリのキャッシュから読んだ曲は画像をファイルから読む必要があるので、
    /// 画面 (検索・スクロール) を止めないよう裏で読み込み、できたら表示する。
    /// </summary>
    public BitmapSource? Thumbnail
    {
        get
        {
            if (_thumb != null || _thumbTried || CurrentArtwork is not { } a) return _thumb;
            _thumbTried = true;
            var key = a.Hash is { Length: > 0 } h ? h : null; // キャッシュ由来でも画像を読まずに分かる
            if (key != null && ThumbCache.TryGetValue(key, out var hit)) return _thumb = hit;
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            _ = Task.Run(async () =>
            {
                BitmapSource? img = null;
                await ThumbGate.WaitAsync();
                try
                {
                    if (key == null || !ThumbCache.TryGetValue(key, out img))
                    {
                        img = Artwork.Thumbnail(a.Data, 64);
                        if (key != null)
                        {
                            if (ThumbCache.Count > 6000) ThumbCache.Clear();
                            ThumbCache[key] = img;
                        }
                    }
                }
                catch { }
                finally { ThumbGate.Release(); }
                _ = ui.BeginInvoke(() => { if (ReferenceEquals(CurrentArtwork, a) && img != null) { _thumb = img; Raise(nameof(Thumbnail)); } });
            });
            return null;
        }
    }

    // ---------- 状態 ----------
    public bool IsDirty => TagsDirty || ArtworkDirty;

    /// <summary>注意点 (iPhone 表示・整理上の問題)。</summary>
    public string Issues
    {
        get
        {
            if (_file.ReadError != null) return "⛔ " + _file.ReadError;
            var list = new List<string>();
            if (_tags[TagField.Title] == "") list.Add("曲名なし");
            if (_tags[TagField.Artist] == "") list.Add("アーティストなし");
            if (_tags[TagField.Album] == "") list.Add("アルバムなし");
            if (_tags[TagField.AlbumArtist] == "") list.Add("アルバムアーティストなし");
            if (_tags[TagField.Track] == "") list.Add("トラック番号なし");
            if (_tags[TagField.Genre] == "") list.Add("ジャンルなし");
            list.AddRange(Artwork.IPhoneIssues(CurrentArtwork, CurrentPictureCount, Policy));
            if (_file.Format == "MP3" && _file.TagFormats.Contains("Id3v1") && !_file.TagFormats.Contains("Id3v2")) list.Add("ID3v1 のみ");
            return string.Join(" / ", list);
        }
    }

    public string StatusGlyph => _isPlaying ? "\uE767" : _file.ReadError != null ? "" : IsDirty ? "" : Issues == "" ? "" : "";

    private bool _isPlaying;
    /// <summary>内蔵プレイヤーで再生中 (一時停止中も含む) の曲。</summary>
    public bool IsPlaying
    {
        get => _isPlaying;
        set { if (_isPlaying == value) return; _isPlaying = value; Raise(); Raise(nameof(StatusGlyph)); }
    }
    public string StatusTip => _file.ReadError ?? (IsDirty ? "未保存の変更があります" : "") + (Issues == "" ? (IsDirty ? "" : "問題なし") : (IsDirty ? "\n" : "") + Issues);
    public bool HasIssues => Issues != "";

    /// <summary>セルの変更強調表示を更新させるためのカウンタ。</summary>
    public int Version { get; private set; }

    private void RaiseState()
    {
        Version++;
        Raise(nameof(Version)); Raise(nameof(IsDirty)); Raise(nameof(Issues)); Raise(nameof(StatusGlyph)); Raise(nameof(StatusTip)); Raise(nameof(HasIssues));
    }

    /// <summary>保存後: ファイルを読み直した結果で置き換える。</summary>
    public void Reload(TrackFile file)
    {
        LibraryCache.Put(file); // 保存した内容でキャッシュを更新
        _file = file;
        _original = file.Tags.Clone();
        foreach (var f in TrackTags.AllFields) _tags[f] = file.Tags[f];
        _searchKey = null; _tagsDirty = null;
        _pendingArtwork = null; _pendingInfo = null; _thumb = null; _thumbTried = false;
        Raise(""); RaiseState();
    }

    /// <summary>整頓でファイルが移動した。</summary>
    public void Moved(string newPath)
    {
        LibraryCache.Rename(_file.Path, newPath);
        _file.Path = newPath;
        _searchKey = null;
        Raise(nameof(FileName)); Raise(nameof(Folder));
    }

    /// <summary>未保存の変更を捨てる。</summary>
    public void Revert()
    {
        foreach (var f in TrackTags.AllFields) if (IsFieldDirty(f)) Set(f, _original[f]);
        if (_pendingArtwork != null) SetArtwork(null);
    }

    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
