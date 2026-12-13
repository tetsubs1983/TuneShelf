// TuneShelf.Core の動作確認: サンプル音源を生成してタグ・アートワーク・整頓・オンライン検索を試す
// 使い方: SmokeTest <作業フォルダ> [--online] [--samples-only]
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TuneShelf.Core;
using TuneShelf.Core.Online;

var dir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "TuneShelfSmoke");
var online = args.Contains("--online");
var samplesOnly = args.Contains("--samples-only");
int fails = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); if (!ok) fails++; }

// 海外アーティストの本国表記: カタカナ名の判定
Check(ITunes.LooksTransliterated("テイラー・スウィフト") && ITunes.LooksTransliterated("ﾀﾞﾌﾄ･ﾊﾟﾝｸ") && ITunes.LooksTransliterated("マルーン5"), "カタカナ名を判定");
Check(!ITunes.LooksTransliterated("宇多田ヒカル") && !ITunes.LooksTransliterated("いきものがかり") && !ITunes.LooksTransliterated("Jamiroquai") && !ITunes.LooksTransliterated("ー・"), "漢字・ひらがな・英字の名前は対象外");
if (args.Contains("--original-names"))
{
    // 日本のストアで取得して、海外のアーティストだけ本国の表記になるか (ネットに接続)
    ITunes.OriginalNamesCachePath = null;
    ITunes.OriginalNamesTrace = s => Console.WriteLine("    " + s);
    foreach (var (artist, album) in new[] { ("Taylor Swift", "1989"), ("Daft Punk", "Discovery"), ("Edith Piaf", "Non, je ne regrette rien"), ("Jamiroquai", "Emergency on Planet Earth"),
                                            ("Beyonce", "Lemonade"), ("宇多田ヒカル", "First Love"), ("サカナクション", "シンシロ"), ("Sakanaction", "834.194") })
    {
        var found = await ITunes.SearchAsync(artist, album, "JP", CancellationToken.None);
        var c = found.FirstOrDefault();
        if (c == null) { Console.WriteLine($"{artist} / {album}: 見つからない"); continue; }
        var before = c.Artist;
        await ITunes.FillDetailsAsync(c, "JP", CancellationToken.None, artist);
        Console.WriteLine($"{artist} / {album}: {before} → {c.Artist} / {c.Title} / {string.Join(", ", c.Tracks.Take(3).Select(t => $"{t.Title} [{t.Artist}]"))}");
    }
    return fails;
}

if (Directory.Exists(dir)) Directory.Delete(dir, true);
var messy = Path.Combine(dir, "messy");
Directory.CreateDirectory(Path.Combine(messy, "dl", "sub"));

// --- サンプル生成 (無音 MP3 フレーム / PCM WAV) ---
static void WriteMp3(string path, double seconds)
{
    var frame = new byte[417];
    frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0x44;
    using var fs = File.Create(path);
    for (var i = 0; i < (int)(seconds * 38.28); i++) fs.Write(frame);
}
static void WriteWav(string path, double seconds)
{
    var rate = 44100; var n = (int)(rate * seconds) * 4;
    using var bw = new BinaryWriter(File.Create(path));
    bw.Write("RIFF"u8); bw.Write(36 + n); bw.Write("WAVE"u8);
    bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)2); bw.Write(rate); bw.Write(rate * 4); bw.Write((short)4); bw.Write((short)16);
    bw.Write("data"u8); bw.Write(n); bw.Write(new byte[n]);
}
static byte[] MakePng(int size)
{
    var px = new byte[size * size * 4];
    for (var y = 0; y < size; y++) for (var x = 0; x < size; x++)
    {
        var i = (y * size + x) * 4;
        px[i] = (byte)(x * 255 / size); px[i + 1] = (byte)(y * 255 / size); px[i + 2] = 200; px[i + 3] = (byte)(x < size / 4 ? 0 : 255);
    }
    var bs = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, px, size * 4);
    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bs));
    using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray();
}

// 整理途中のライブラリを再現: ルートにジャンル別フォルダが散らばり、表記ゆれ・単独の曲・付属画像がある
List<string> MakeGenreLibrary(string root)
{
    var w = new WriteOptions();
    var made = new List<string>();
    void T(string rel, string artist, string album, string genre, string title, int no)
    {
        var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        WriteMp3(p, 5 + no);
        TagIO.Write(p, new TrackTags { [TagField.Title] = title, [TagField.Artist] = artist, [TagField.Album] = album, [TagField.Genre] = genre, [TagField.Track] = no == 0 ? "" : no.ToString() }, null, w);
        made.Add(p);
    }
    T(@"Hip Hop\Nujabes\Modal Soul\01 Feather.mp3", "Nujabes feat. Cise Starr", "Modal Soul", "Hip Hop", "Feather", 1);
    T(@"Hip Hop\Nujabes\Modal Soul\02 Ordinary Joe.mp3", "Nujabes", "Modal Soul", "Hip Hop", "Ordinary Joe", 2);
    File.WriteAllBytes(Path.Combine(root, @"Hip Hop\Nujabes\Modal Soul\cover.png"), MakePng(64));
    T(@"Hip-Hop\Nas\Illmatic\01 N.Y. State of Mind.mp3", "Nas", "Illmatic", "Hip-Hop", "N.Y. State of Mind", 1);
    T(@"Hip-Hop\Nas\Illmatic\02 Life's a Bitch.mp3", "Nas ft. AZ", "Illmatic", "hip hop", "Life's a Bitch", 2);
    T(@"Death Metal\Death\Human\01 Flattening of Emotions.mp3", "Death", "Human", "Death Metal", "Flattening of Emotions", 1);
    T(@"Djent\Periphery\II\01 Muramasa.mp3", "Periphery", "Periphery II", "Djent", "Muramasa", 1);
    T(@"Jazz Rock; Jazz\Weather Report\Heavy Weather\01 Birdland.mp3", "Weather Report", "Heavy Weather", "Jazz Rock; Jazz", "Birdland", 1);
    T(@"Dark Wave\Clan of Xymox\Medusa\01 Theatricals.mp3", "Clan of Xymox", "Medusa", "Dark Wave", "Theatricals", 1);
    T(@"EBM\Front 242\Official Version\01 W.Y.H.I.W.Y.G..mp3", "Front 242", "Official Version", "EBM", "W.Y.H.I.W.Y.G.", 1);
    T(@"Experimental\Merzbow\Pulse Demon\01 Woodpecker No. 1.mp3", "Merzbow", "Pulse Demon", "Experimental", "Woodpecker No. 1", 1);
    T(@"Devotional & Spiritual\Unknown Monks\Chants\01 Om.mp3", "Unknown Monks", "Chants", "Devotional & Spiritual", "Om", 1);
    T(@"Zydeco\Clifton Chenier\Bogalusa Boogie\01 Bogalusa Boogie.mp3", "Clifton Chenier", "Bogalusa Boogie", "Zydeco", "Bogalusa Boogie", 1);
    // アルバム単位ではない、孤立した曲 (タグはある)
    T(@"Downloads\some_single.mp3", "Kendrick Lamar", "", "Hip-Hop/Rap", "HUMBLE.", 0);
    T(@"Derek Duke\track.mp3", "Derek Duke", "Diablo III Soundtrack", "Soundtrack", "Tristram", 0);
    T(@"Matt Uelmen\loose\x.mp3", "Matt Uelmen", "Diablo II", "Game", "Rogue", 0);
    // タグの無いファイルは動かさない
    var untagged = Path.Combine(root, @"Downloads\untagged.mp3"); WriteMp3(untagged, 4); made.Add(untagged);
    return made;
}
if (args.Contains("--genre-library"))
{
    var gl = Path.Combine(dir, "genrelib"); Directory.CreateDirectory(gl);
    MakeGenreLibrary(gl);
    Console.WriteLine("genre library: " + gl); return 0;
}

var files = new List<string>();
string[] titles =["はじまりの朝", "Blue/Sky", "夜明け前: interlude", "さよなら?"];
for (var i = 0; i < titles.Length; i++)
{
    var p = Path.Combine(messy, i < 2 ? "" : "dl", $"track{i + 1:00}.mp3");
    WriteMp3(p, 8 + i); files.Add(p);
}
var wav = Path.Combine(messy, "dl", "sub", "05 ボーナス.wav"); WriteWav(wav, 3); files.Add(wav);
File.WriteAllText(Path.Combine(messy, "dl", "sub", "notes.txt"), "memo");
var png = MakePng(2000);
File.WriteAllBytes(Path.Combine(messy, "cover.png"), png);
if (samplesOnly)
{
    // 画面確認用: タグが中途半端なアルバムをいくつか作る
    var w = new WriteOptions();
    void Album(string folder, string artist, string album, string genre, string year, string[] songs, bool art, bool numbered)
    {
        var d = Path.Combine(messy, folder); Directory.CreateDirectory(d);
        for (var i = 0; i < songs.Length; i++)
        {
            var p = Path.Combine(d, numbered ? $"{i + 1:00} {songs[i]}.mp3" : $"{songs[i]}.mp3");
            WriteMp3(p, 60 + i * 7);
            var t = new TrackTags { [TagField.Title] = songs[i], [TagField.Artist] = artist, [TagField.Album] = album, [TagField.Genre] = i == 0 ? "" : genre, [TagField.Year] = i < 2 ? year : "" };
            TagIO.Write(p, t, art && i == 0 ? new ArtworkChange(MakePng(1600)) : null, w);
        }
    }
    Album("新しいフォルダ", "宇多田ヒカル", "First Love", "J-Pop", "1999", ["Automatic -Part II-", "In My Room", "First Love", "甘いワナ ～Paint It, Black", "time will tell"], true, true);
    Album(@"DL\misc", "Daft Punk", "Discovery", "Electronic", "2001", ["One More Time", "Aerodynamic", "Digital Love"], false, false);
    Album("CD取り込み", "サカナクション", "シンシロ", "J-Rock", "2009", ["Ame(B)", "ライトダンス", "セントレイ"], false, true);
    Console.WriteLine("samples: " + messy); return 0;
}

// --- 書き込み・読み戻し ---
var opt = new WriteOptions();
for (var i = 0; i < files.Count; i++)
{
    var t = new TrackTags
    {
        [TagField.Title] = i < titles.Length ? titles[i] : "ボーナス",
        [TagField.Artist] = i == 2 ? "テスト楽団 feat. ゲスト" : "テスト楽団",
        [TagField.Album] = "試験盤／第一集",
        [TagField.Genre] = "J-Pop",
        [TagField.Year] = "２０２４",
        [TagField.Track] = (i + 1) + "/5",
        [TagField.ArtistSort] = "てすとがくだん",
    };
    TagIO.Write(files[i], t, i == 0 ? new ArtworkChange(png) : null, opt);
}
var r0 = TagIO.Read(files[0]);
Check(r0.ReadError == null, "MP3 読み込み " + r0.ReadError);
Check(r0.Tags[TagField.Title] == "はじまりの朝", "日本語タイトル往復: " + r0.Tags[TagField.Title]);
Check(r0.Tags[TagField.Year] == "2024", "全角数字の年 → " + r0.Tags[TagField.Year]);
Check(r0.Tags[TagField.Track] == "1", "トラック 1/5 → " + r0.Tags[TagField.Track]);
Check(r0.Tags[TagField.ArtistSort] == "てすとがくだん", "読みの往復");
Check(r0.TagFormats.Contains("Id3v2") && !r0.TagFormats.Contains("Id3v1"), "ID3v2 のみ: " + r0.TagFormats);
var head = File.ReadAllBytes(files[0])[..5];
Check(head[0] == 'I' && head[3] == 3, $"ID3v2.3 で保存 (v2.{head[3]})");
Check(r0.Artwork != null && r0.Artwork.IsPng && r0.Artwork.Width == 2000, "PNG アートワーク埋め込み " + r0.Artwork?.Summary);
var issues = Artwork.IPhoneIssues(r0.Artwork, r0.PictureCount, new ArtworkPolicy());
Check(issues.Count > 0, "iPhone 互換チェックで大きすぎ検出: " + string.Join(",", issues));

var opt1000 = Artwork.OptimizeForIPhone(r0.Artwork!.Data, new ArtworkPolicy(1000, 90));
var inf = Artwork.Inspect(opt1000);
Check(inf.IsJpeg && !inf.IsProgressive && inf.Width == 1000 && !inf.IsCmyk, "最適化 → " + inf.Summary);
TagIO.Write(files[0], null, new ArtworkChange(opt1000), opt);
r0 = TagIO.Read(files[0]);
Check(Artwork.IPhoneIssues(r0.Artwork, r0.PictureCount, new ArtworkPolicy()).Count == 0, "最適化後は問題なし " + r0.Artwork?.Summary);
Check(r0.Tags[TagField.Title] == "はじまりの朝", "アートワークのみ更新でタグ維持");

var rw = TagIO.Read(wav);
Check(rw.ReadError == null && rw.Tags[TagField.Album] == "試験盤／第一集", "WAV タグ往復 " + rw.ReadError);
Check(rw.Duration.TotalSeconds is > 2.9 and < 3.1, "WAV 長さ " + rw.Duration);

// --- ファイル名パターン・アルバム補完 ---
var pf = TagTools.ParseFileName("{Track} {Title}", "05 ボーナス");
Check(pf != null && pf[TagField.Track] == "05" && pf[TagField.Title] == "ボーナス", "ファイル名解析");
var all = files.Select(TagIO.Read).ToList();
var fixedTags = TagTools.FixAlbum(all.Select(a => (a.Tags, Path.GetFileName(a.Path))).ToList());
Check(fixedTags.All(t => t[TagField.AlbumArtist] == "テスト楽団"), "アルバムアーティスト補完 (feat. を除外)");
Check(fixedTags.All(t => t[TagField.TrackCount] == "5" && t[TagField.Disc] == "1"), "トラック数・ディスク補完");
for (var i = 0; i < files.Count; i++) TagIO.Write(files[i], fixedTags[i], null, opt);

// --- 整頓 ---
var lib = Path.Combine(dir, "library");
var oo = new OrganizeOptions { DestinationRoot = messy, SourceRoot = messy, Template = OrganizeTemplates.ArtistAlbumYear };
var plan = Organizer.Plan(files.Select(f => (f, TagIO.Read(f).Tags)), oo);
foreach (var p in plan) Console.WriteLine($"     {p.Status,-9} {Path.GetRelativePath(messy, p.Source)} → {Path.GetRelativePath(messy, p.Target)} {p.Note}");
Check(plan.Any(p => p.Target.EndsWith(@"テスト楽団\試験盤／第一集 (2024)\02 Blue／Sky.mp3")), "書式どおりのパス (禁止文字は全角化)");
Check(plan.Any(p => p.IsCompanion && p.Source.EndsWith("cover.png")), "付属ファイル cover.png も移動");
var res = Organizer.Execute(plan, oo, Path.Combine(dir, "journal"), null, CancellationToken.None);
Check(res.Failed == 0 && res.Done == plan.Count(p => p.Status is PlanStatus.Move or PlanStatus.Renamed), $"整頓実行 {res.Done} 件");
Check(!Directory.Exists(Path.Combine(messy, "dl")) || Directory.Exists(Path.Combine(messy, "dl", "sub")), "空フォルダ削除 (notes.txt 入りは残す)");
Check(Directory.Exists(messy), "読み込み元ルート自体は消さない");
var undo = Organizer.Undo(res.JournalPath!);
Check(undo.Failed == 0 && files.All(File.Exists), $"元に戻す {undo.Done} 件 " + string.Join("; ", undo.Errors));

var untagged = Path.Combine(messy, "untagged.mp3"); WriteMp3(untagged, 2);
var plan2 = Organizer.Plan([(untagged, TagIO.Read(untagged).Tags)], oo);
Check(plan2[0].Status == PlanStatus.Conflict, "タグなしファイルは移動しない: " + plan2[0].Note);
var noTitle = new TrackTags { [TagField.Artist] = "A", [TagField.Album] = "B", [TagField.Track] = "3" };
var rendered = Organizer.Render(OrganizeTemplates.Default, noTitle, ".mp3", oo, "元の名前");
Check(rendered == @"Other\Other\A\B\03 元の名前.mp3","曲名なしは元のファイル名: " + rendered);
Check(TuneShelf.Core.Online.Matcher.CleanTitle("First Love (Remastered 2014)") == "First Love" && TuneShelf.Core.Online.Matcher.CleanTitle("First Love - EP") == "First Love", "アルバム名の付記除去");

// --- フィーチャリング・ジャンル英語化・ジャンル\アーティスト\アルバム ---
foreach (var (input, expect) in new[]
{
    ("Calvin Harris ft. Rihanna", "Calvin Harris"), ("AI feat. 三浦大知", "AI"), ("Daft Punk", "Daft Punk"), ("Aft Band", "Aft Band"),
    ("SKY-HI (feat. Novel Core)", "SKY-HI"), ("Ed Sheeran Featuring Justin Bieber", "Ed Sheeran"), ("Ｃｈａｒａ ｆｔ． 誰か", "Ｃｈａｒａ"),
    ("米津玄師 × 菅田将暉", "米津玄師"), ("Drake ft Future", "Drake"), ("Defeat The Low", "Defeat The Low"), ("Simon & Garfunkel", "Simon & Garfunkel"),
})
    Check(TagTools.MainArtist(input) == expect, $"ft. 前のアーティスト: {input} → {TagTools.MainArtist(input)}");
foreach (var (input, expect) in new[]
{
    ("ロック", "Rock"), ("アニメ", "Anime"), ("J-Pop", "J-Pop"), ("ヒップホップ/ラップ", "Hip-Hop/Rap"), ("R&B/ソウル", "R&B/Soul"),
    ("オルタナティブ", "Alternative"), ("サウンドトラック", "Soundtrack"), ("歌謡曲", "Kayokyoku"), ("ジャズ", "Jazz"), ("ロック/ポップ", "Rock/Pop"), ("Ｒｏｃｋ", "Rock"),
})
    Check(GenreNames.ToEnglish(input) == expect, $"ジャンル英語化: {input} → {GenreNames.ToEnglish(input)}");
var feat = new TrackTags { [TagField.Artist] = "Calvin Harris ft. Rihanna", [TagField.Album] = "18 Months", [TagField.Genre] = "ダンス", [TagField.Track] = "5", [TagField.Title] = "We Found Love" };
var gaa = Organizer.Render(OrganizeTemplates.GenreArtistAlbum, feat, ".m4a", new OrganizeOptions { DestinationRoot = messy });
Check(gaa == @"Dance\Calvin Harris\18 Months\05 We Found Love.m4a", "ジャンル\\アーティスト\\アルバム (ft. 以降は除く): " + gaa);
var fileArtist = Organizer.Render(@"{Genre}\{Artist}\{Album}\{Track:00} {Artist} - {Title}", feat, ".m4a", new OrganizeOptions { DestinationRoot = messy });
Check(fileArtist == @"Dance\Calvin Harris\18 Months\05 Calvin Harris ft. Rihanna - We Found Love.m4a", "ファイル名側のアーティストはそのまま: " + fileArtist);
var featAa = new TrackTags { [TagField.Artist] = "A ft. B", [TagField.AlbumArtist] = "A feat. B", [TagField.Album] = "X", [TagField.Genre] = "Pop", [TagField.Track] = "1", [TagField.Title] = "T", [TagField.Disc] = "2", [TagField.DiscCount] = "2" };
var aaR = Organizer.Render(OrganizeTemplates.GenreArtistAlbum, featAa, ".mp3", new OrganizeOptions { DestinationRoot = messy });
Check(aaR == @"Pop\A\X\2-01 T.mp3", "アルバムアーティストも ft. 以降を除く: " + aaR);

// --- 親ジャンル (広いジャンル) へのまとめ ---
foreach (var (input, expect) in new[]
{
    ("Death Metal", "Metal"), ("Melodic Death Metal", "Metal"), ("Black Metal", "Metal"), ("Metalcore", "Metal"), ("AOR", "Rock"), ("Hard Rock", "Rock"),
    ("Alternative", "Rock"), ("Punk", "Rock"), ("Shoegaze", "Rock"), ("J-Rock", "Rock"), ("Pop Rock", "Rock"),
    ("J-Pop", "Pops"), ("K-Pop", "Pops"), ("C-Pop", "Pops"), ("Thai Pops", "Pops"), ("Mandopop", "Pops"), ("Pop", "Pops"), ("City Pop", "Pops"), ("Kayokyoku", "Pops"),
    ("Afro-Cuban", "Latin"), ("Afro-Cuban Jazz", "Latin"), ("Bossa Nova", "Latin"), ("Salsa", "Latin"), ("Reggaeton", "Latin"), ("Latin Rock", "Latin"),
    ("House", "Electronic"), ("Deep House", "Electronic"), ("Drum & Bass", "Electronic"), ("Dubstep", "Electronic"), ("Ambient", "Electronic"), ("Dance", "Electronic"),
    ("Hip-Hop/Rap", "Hip-Hop"), ("Trap", "Hip-Hop"), ("R&B/Soul", "R&B & Soul"), ("Funk", "R&B & Soul"), ("Neo-Soul", "R&B & Soul"),
    ("Smooth Jazz", "Jazz"), ("Bebop", "Jazz"), ("Fusion", "Jazz"), ("Opera", "Classical"), ("Baroque Era", "Classical"),
    ("Anime", "Anime"), ("Soundtrack", "Soundtrack"), ("Video Game", "Soundtrack"), ("Bluegrass", "Country"), ("Delta Blues", "Blues"), ("Dancehall", "Reggae"),
    ("Enka", "World"), ("Celtic", "World"), ("New Age", "Easy Listening"), ("Christmas", "Holiday"), ("Gospel", "Religious"), ("", "Other"),
    ("ロック", "Rock"), ("デスメタル", "Metal"), ("ジャパニーズ・ロック", "Rock"), ("Rock; Pop", "Rock"), ("Progressive Death Metal", "Metal"), ("Tech House", "Electronic"),
})
    Check(GenreTaxonomy.ParentOf(input) == expect, $"親ジャンル: {input} → {GenreTaxonomy.ParentOf(input)}");
var dm = new TrackTags { [TagField.Artist] = "Death ft. X", [TagField.Album] = "Human", [TagField.Genre] = "Death Metal", [TagField.Track] = "1", [TagField.Title] = "Flattening of Emotions" };
var tree = Organizer.Render(OrganizeTemplates.GenreTree, dm, ".flac", new OrganizeOptions { DestinationRoot = messy });
Check(tree == @"Metal\Death Metal\Death\Human\01 Flattening of Emotions.flac", "親ジャンル\\サブジャンル\\アーティスト\\アルバム: " + tree);
var aor = new TrackTags { [TagField.AlbumArtist] = "Boz Scaggs", [TagField.Album] = "Silk Degrees", [TagField.Genre] = "AOR", [TagField.Track] = "2", [TagField.Title] = "Lowdown" };
Check(Organizer.Render(OrganizeTemplates.GenreTree, aor, ".mp3", new OrganizeOptions { DestinationRoot = messy }) == @"Rock\AOR\Boz Scaggs\Silk Degrees\02 Lowdown.mp3", "AOR → Rock\\AOR");
var jp = new TrackTags { [TagField.AlbumArtist] = "宇多田ヒカル", [TagField.Album] = "First Love", [TagField.Genre] = "J-Pop", [TagField.Track] = "1", [TagField.Title] = "Automatic" };
Check(Organizer.Render(OrganizeTemplates.GenreTree, jp, ".m4a", new OrganizeOptions { DestinationRoot = messy }) == @"Pops\J-Pop\宇多田ヒカル\First Love\01 Automatic.m4a", "J-Pop → Pops\\J-Pop");

// --- ライブラリのキャッシュ ---
var cacheFile = Path.Combine(dir, "cache", "library-cache.json.gz");
var withArt = files.Select(TagIO.Read).First(f => f.Artwork != null);
LibraryCache.Load(cacheFile);
LibraryCache.Put(withArt);
LibraryCache.Save(cacheFile);
LibraryCache.Load(cacheFile);
var fi2 = new FileInfo(withArt.Path);
var fromCache = LibraryCache.TryGet(withArt.Path, fi2.Length, fi2.LastWriteTimeUtc);
Check(fromCache != null && fromCache.Tags.SameAs(withArt.Tags) && fromCache.Duration == TimeSpan.FromMilliseconds((long)withArt.Duration.TotalMilliseconds), "キャッシュから同じタグ・長さを復元");
Check(fromCache?.Artwork?.Hash == withArt.Artwork!.Hash && fromCache.Artwork.Width == withArt.Artwork.Width, "キャッシュのアートワーク情報 (画像は読まずに)");
Check(fromCache?.Artwork?.Data.SequenceEqual(withArt.Artwork.Data) == true, "アートワークは表示時にファイルから読む");
File.SetLastWriteTimeUtc(withArt.Path, DateTime.UtcNow.AddMinutes(1));
fi2.Refresh();
Check(LibraryCache.TryGet(withArt.Path, fi2.Length, fi2.LastWriteTimeUtc) == null, "更新されたファイルはキャッシュを使わない");

// --- 表記ゆれ・単独の曲・散らばったジャンルフォルダの整頓 (実際のフォルダ) ---
foreach (var (a, b) in new[] { ("Hip Hop", "Hip-Hop"), ("hip-hop", "Hip-Hop"), ("HipHop", "Hip-Hop"), ("Hip-Hop/Rap", "Hip-Hop"), ("Rap/Hip Hop", "Hip-Hop"),
    ("R&B/Soul", "R&B"), ("RnB", "R&B"), ("Drum and Bass", "Drum & Bass"), ("Drum'n'Bass", "Drum & Bass"), ("death metal", "Death Metal"),
    ("Synthpop", "Synth-Pop"), ("Post Rock", "Post-Rock"), ("Soundtracks", "Soundtrack"), ("Jazz Rock; Jazz", "Jazz Rock"), ("Darkwave", "Dark Wave") })
    Check(GenreTaxonomy.Canonical(a) == b, $"表記ゆれ: {a} → {GenreTaxonomy.Canonical(a)}");
var sp = GenreTaxonomy.BuildSpellings(["Zydeco", "zydeco", "Zydeco", "Witch Folk", "witch-folk"]);
Check(GenreTaxonomy.Canonical("ZYDECO", sp) == "Zydeco", "知らないジャンルもライブラリで多い表記にそろえる: " + GenreTaxonomy.Canonical("ZYDECO", sp));
foreach (var (g, parent) in new[] { ("Dark Wave", "Rock"), ("EBM", "Electronic"), ("Experimental", "Experimental"), ("Devotional & Spiritual", "Religious"),
    ("Gothic", "Rock"), ("Karaoke", "Pops"), ("Keyboard", "Easy Listening"), ("Free Improvisation", "Jazz"), ("General Sound Effects", "Soundtrack"),
    ("Zydeco", "Other"), ("Jazz Rock", "Jazz"), ("Experimental Rock", "Rock"), ("Indian", "World") })
    Check(GenreTaxonomy.ParentOf(g) == parent, $"親ジャンル: {g} → {GenreTaxonomy.ParentOf(g)}");

var glib = Path.Combine(dir, "genrelib");
var gfiles = MakeGenreLibrary(glib);
var go = new OrganizeOptions { DestinationRoot = glib, SourceRoot = glib, Template = OrganizeTemplates.GenreTree };
var gplan = Organizer.Plan(gfiles.Select(f => (f, TagIO.Read(f).Tags)), go);
var gres = Organizer.Execute(gplan, go, Path.Combine(dir, "journal2"), null, CancellationToken.None);
var after = Directory.GetFiles(glib, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(glib, f)).OrderBy(x => x).ToList();
foreach (var f in after) Console.WriteLine("     " + f);
var top = Directory.GetDirectories(glib).Select(Path.GetFileName).OrderBy(x => x).ToList();
Console.WriteLine("     ルート: " + string.Join(", ", top));
Check(gres.Failed == 0, "整頓の実行 " + string.Join("; ", gres.Errors));
Check(after.Count(f => f.StartsWith(@"Hip-Hop\Hip-Hop\") && f.EndsWith(".mp3")) == 5, "Hip Hop / Hip-Hop / hip hop / Hip-Hop/Rap が 1 つのフォルダに");
Check(after.Contains(@"Hip-Hop\Hip-Hop\Nujabes\Modal Soul\cover.png"), "付属の画像も一緒に移動");
Check(after.Contains(@"Hip-Hop\Hip-Hop\Kendrick Lamar\不明なアルバム\HUMBLE..mp3") || after.Any(f => f.StartsWith(@"Hip-Hop\Hip-Hop\Kendrick Lamar\")), "アルバムの無い単独の曲も仕訳");
Check(after.Any(f => f.StartsWith(@"Soundtrack\Soundtrack\Derek Duke\Diablo III Soundtrack\")) && after.Any(f => f.StartsWith(@"Soundtrack\Video Game\Matt Uelmen\Diablo II\")), "番号の無い単独の曲も仕訳");
Check(after.Contains(@"Downloads\untagged.mp3"), "タグの無い曲は動かさない");
Check(!top.Contains("Hip Hop") && !top.Contains("Death Metal") && !top.Contains("Djent") && !top.Contains("Jazz Rock; Jazz") && !top.Contains("Derek Duke") && !top.Contains("Matt Uelmen"),
    "古いジャンル・アーティストのフォルダは空になって削除");
Check(top.All(t => GenreTaxonomy.Parents.Contains(t) || t == "Downloads"), "ルートには親ジャンルのフォルダだけ: " + string.Join(", ", top));

// --- 整頓済みフォルダの「01 曲名 (2).mp3」(重複) を再整頓しても、自分自身へ移そうとしない ---
var dlib = Path.Combine(dir, "duplib");
var dw = new WriteOptions();
string DT(string rel, string title, int no)
{
    var p = Path.Combine(dlib, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!);
    WriteMp3(p, 5 + no);
    TagIO.Write(p, new TrackTags { [TagField.Title] = title, [TagField.Artist] = "菅野よう子", [TagField.Album] = "GITS OST", [TagField.Genre] = "Anime", [TagField.Track] = no.ToString() }, null, dw);
    return p;
}
var dfiles = new List<string>
{
    DT(@"Anime\Anime\菅野よう子\GITS OST\02 ヤキトリ (2).mp3", "ヤキトリ", 2),          // 重複の方が先に来る並び
    DT(@"Anime\Anime\菅野よう子\GITS OST\01 Run Rabbit Junk (2).mp3", "Run Rabbit Junk", 1),
    DT(@"Anime\Anime\菅野よう子\GITS OST\01 Run Rabbit Junk.mp3", "Run Rabbit Junk", 1),
    DT(@"Anime\Anime\菅野よう子\GITS OST\02 ヤキトリ.mp3", "ヤキトリ", 2),
    // 入れ替わり: 「03 C」の場所にある曲は 04 へ、「04 D (旧)」の場所にある曲は 03 へ
    DT(@"Anime\Anime\菅野よう子\GITS OST\04 D.mp3", "C", 3),
    DT(@"Anime\Anime\菅野よう子\GITS OST\03 C.mp3", "D", 4),
};
var dgo = new OrganizeOptions { DestinationRoot = dlib, SourceRoot = dlib, Template = OrganizeTemplates.GenreTree };
var dplan = Organizer.Plan(dfiles.Select(f => (f, TagIO.Read(f).Tags)), dgo);
foreach (var p in dplan) Console.WriteLine($"     {p.Status,-9} {Path.GetRelativePath(dlib, p.Source)} → {Path.GetRelativePath(dlib, p.Target)} {p.Note}");
Check(dplan.Where(p => p.Source.Contains(" (2)")).All(p => p.Status == PlanStatus.Unchanged), "「(2)」付きの重複はそのまま残す");
var dres = Organizer.Execute(dplan, dgo, Path.Combine(dir, "journal3"), null, CancellationToken.None);
Check(dres.Failed == 0, "重複・入れ替わりのある再整頓でエラーなし " + string.Join("; ", dres.Errors));
var dafter = Directory.GetFiles(dlib, "*.mp3", SearchOption.AllDirectories).Select(f => (Name: Path.GetFileName(f), Title: TagIO.Read(f).Tags[TagField.Title])).ToList();
Check(dafter.Count == 6 && dafter.Any(x => x.Name == "03 C.mp3" && x.Title == "C") && dafter.Any(x => x.Name == "04 D.mp3" && x.Title == "D"), "入れ替わりも正しく移動");

// --- 残ったファイル・タグの無い曲を種類別 (Zip・Jpg・Mp3 …) にまとめる ---
{
    var llib = Path.Combine(dir, "leftoverlib");
    void Put(string rel, string text = "x") { var p = Path.Combine(llib, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
    string Mp3(string rel) { var p = Path.Combine(llib, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); WriteMp3(p, 3); return p; }
    var tagged = Mp3(@"Rock\Rock\A\B\01 T.mp3");                                  // タグのある曲 (untagged に入れない) → 残す
    Put(@"Rock\Rock\A\B\cover.jpg"); Put(@"Rock\Rock\A\B\Scans\back.jpg");      // アルバムの付属 → 残す
    Put(@"Rock\Rock\Old\Album\cover.jpg"); Put(@"Rock\Rock\Old\Album\list.m3u"); Put(@"Rock\Rock\Old\Album\scans.zip"); // 曲が出て行った後の残り
    Put(@"Pops\Pops\Old\Album\cover.jpg");                                       // 同じ名前になる → (2)
    Put(@"Chinese Pops\伍思凱\info.txt");                                         // ルート直下の、音源の無いフォルダ
    var g1 = Mp3(@"Downloads\untagged.mp3"); Put(@"Downloads\readme.txt");       // タグの無い曲 + 残り
    var g2 = Path.Combine(llib, @"Downloads\take 1.wav"); WriteWav(g2, 1);
    Put(@"Game\x.spc"); var g3 = Mp3(@"Game\y.mp3");
    var wmp2 = Path.Combine(llib, @"Death Metal\DT\Disc 2\AlbumArtSmall.jpg"); Put(@"Death Metal\DT\Disc 2\AlbumArtSmall.jpg");
    File.SetAttributes(wmp2, FileAttributes.Hidden | FileAttributes.System);    // 隠しファイルだけ → 削除
    Put(@"_未整理\前回の分\a.txt");                                                // 以前に元の構成のまままとめた分 → 種類別に直す
    Put(@"_未整理\Zip\old.zip");                                                  // すでに種類別 → そのまま
    Put("root.zip"); Put("readme.txt"); var g4 = Mp3("loose.mp3"); var rootTagged = Mp3("tagged root.mp3"); // ライブラリ直下のファイル
    var ini = Path.Combine(llib, "desktop.ini"); Put("desktop.ini"); File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System); // 隠しファイル → そのまま

    Check(Organizer.TypeFolderName("a.ZIP") == "Zip" && Organizer.TypeFolderName("a.jpeg") == "Jpg" && Organizer.TypeFolderName("a.mp3") == "Mp3" && Organizer.TypeFolderName("README") == "拡張子なし",
        "種類別のフォルダ名 (Zip・Jpg・Mp3)");
    var gp = Organizer.PlanGatherByType(llib, new[] { g1, g2, g3, g4 });
    foreach (var p in gp.Items) Console.WriteLine($"     {Path.GetRelativePath(llib, p.Source)} → {Path.GetRelativePath(llib, p.Target)}");
    Check(gp.UntaggedAudio == 4 && !gp.Items.Any(i => i.Source == tagged || i.Source == rootTagged), "タグの無い曲 (Mp3・Wav) だけを動かし、タグのある曲は動かさない");
    Check(gp.Folders.Contains(Organizer.RootFilesLabel), "ライブラリ直下のファイルも対象");
    var lo = new OrganizeOptions { DestinationRoot = llib, SourceRoot = llib, Mode = OrganizeMode.Move, RemoveEmptyFolders = true };
    var lres = Organizer.Execute(gp.Items, lo, Path.Combine(dir, "journal5"), null, CancellationToken.None);
    var lRemoved = Organizer.RemoveEmptyFolders(llib);
    var ltop = Directory.GetDirectories(llib).Select(Path.GetFileName).OrderBy(x => x).ToList();
    var types = Directory.GetDirectories(Path.Combine(llib, "_未整理")).Select(Path.GetFileName).OrderBy(x => x).ToList();
    Console.WriteLine("     ルート: " + string.Join(", ", ltop) + " / _未整理: " + string.Join(", ", types) + $" (空フォルダ削除 {lRemoved})");
    Check(lres.Failed == 0 && types.SequenceEqual(new[] { "Jpg", "M3u", "Mp3", "Spc", "Txt", "Wav", "Zip" }), "種類別のフォルダにまとまる: " + string.Join(", ", types));
    string U(string rel) => Path.Combine(llib, "_未整理", rel);
    Check(File.Exists(U(@"Mp3\Downloads - untagged.mp3")) && File.Exists(U(@"Wav\Downloads - take 1.wav")) && File.Exists(U(@"Mp3\Game - y.mp3")) && File.Exists(U(@"Spc\Game - x.spc")),
        "タグの無い曲は拡張子のフォルダへ (元のフォルダ名付き)");
    Check(File.Exists(U(@"Jpg\Old - Album - cover.jpg")) && File.Exists(U(@"Jpg\Old - Album - cover (2).jpg")) && File.Exists(U(@"Zip\Old - Album - scans.zip")) &&
          File.Exists(U(@"M3u\Old - Album - list.m3u")) && File.Exists(U(@"Txt\Chinese Pops - 伍思凱 - info.txt")) && File.Exists(U(@"Txt\Downloads - readme.txt")),
        "音源以外のファイルは種類別のフォルダへ (同じ名前は番号付き)");
    Check(File.Exists(U(@"Txt\前回の分 - a.txt")) && File.Exists(U(@"Zip\old.zip")), "以前に元の構成でまとめた分も種類別に、種類別の分はそのまま");
    Check(File.Exists(U(@"Zip\root.zip")) && File.Exists(U(@"Txt\readme.txt")) && File.Exists(U(@"Mp3\loose.mp3")) && File.Exists(rootTagged) && File.Exists(ini),
        "ライブラリ直下の Zip・テキスト・タグの無い曲は種類別へ、タグのある曲・隠しファイルはそのまま");
    Check(ltop.SequenceEqual(new[] { "_未整理", "Rock" }), "元のフォルダは削除 (ルートは「_未整理」と曲のあるフォルダだけ): " + string.Join(", ", ltop));
    Check(File.Exists(tagged) && File.Exists(Path.Combine(llib, @"Rock\Rock\A\B\Scans\back.jpg")) && File.Exists(Path.Combine(llib, @"Rock\Rock\A\B\cover.jpg")),
        "タグのある曲・アルバムの付属ファイルはそのまま");
    Check(Organizer.PlanGatherByType(llib, new[] { U(@"Mp3\Downloads - untagged.mp3") }).Items.Count == 0, "2 回目は何もしない");
    var lundo = Organizer.Undo(lres.JournalPath!);
    Check(lundo.Failed == 0 && File.Exists(g1) && File.Exists(g2) && File.Exists(Path.Combine(llib, @"Rock\Rock\Old\Album\cover.jpg")) && File.Exists(Path.Combine(llib, @"Chinese Pops\伍思凱\info.txt")),
        "元に戻せる " + string.Join("; ", lundo.Errors));
}

// --- 左のツリーからのドラッグ＆ドロップで渡すパス ---
{
    var dlib2 = Path.Combine(dir, "draglib");
    string F(string rel) { var p = Path.Combine(dlib2, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); WriteMp3(p, 1); return p; }
    var a1 = new[] { F(@"Rock\A\Album1\01.mp3"), F(@"Rock\A\Album1\02.mp3") }; File.WriteAllText(Path.Combine(dlib2, @"Rock\A\Album1\cover.jpg"), "x");
    var a2 = new[] { F(@"Rock\A\Album2\01.mp3"), F(@"Rock\A\Album2\02.mp3"), F(@"Rock\A\Album2\03.mp3") };
    var a3 = new[] { F(@"Rock\B\Album3\01.mp3") }; var bonus = F(@"Rock\B\Album3\Bonus\x.mp3");
    var loose = F("loose.mp3");
    var dp = Organizer.PathsForDrag(a1.Concat(a2.Take(2)).Concat(a3).Append(loose), [dlib2]);
    foreach (var p in dp) Console.WriteLine("     drag: " + Path.GetRelativePath(dlib2, p));
    Check(dp.Contains(Path.Combine(dlib2, @"Rock\A\Album1")) && !dp.Any(p => p.StartsWith(Path.Combine(dlib2, @"Rock\A\Album1") + "\\")), "ドラッグ: アルバムの曲がすべて含まれていればフォルダごと (cover.jpg も一緒に)");
    Check(dp.Contains(a2[0]) && dp.Contains(a2[1]) && !dp.Contains(Path.Combine(dlib2, @"Rock\A\Album2")), "ドラッグ: 一部の曲だけならファイルを渡す");
    Check(dp.Contains(a3[0]) && !dp.Contains(Path.Combine(dlib2, @"Rock\B\Album3")), "ドラッグ: サブフォルダにほかの曲があればフォルダごとにはしない");
    Check(dp.Contains(loose) && !dp.Contains(dlib2), "ドラッグ: 登録フォルダ自体はフォルダとして渡さない");
}

// --- タグの復旧: 重複の検出・音声指紋の結果の読み取り・盤の選び方 ---
{
    var rlib = Path.Combine(dir, "recoverlib");
    Directory.CreateDirectory(Path.Combine(rlib, "Album"));
    string R(string name, double sec, string title)
    {
        var p = Path.Combine(rlib, "Album", name); WriteMp3(p, sec);
        TagIO.Write(p, new TrackTags { [TagField.Title] = title, [TagField.Artist] = "X" }, null, new WriteOptions());
        return p;
    }
    var orig = R("01 Song.mp3", 6, "Song");
    var copy1 = Path.Combine(rlib, "Album", "01 Song (2).mp3"); File.Copy(orig, copy1);
    TagIO.Write(copy1, new TrackTags { [TagField.Title] = "壊れたタグ", [TagField.Artist] = "?" }, null, new WriteOptions()); // タグは違うが音声は同じ
    var other = R("02 Other.mp3", 9, "Other");
    var ritems = new[] { copy1, orig, other }.Select(p => new RecoveryItem { Path = p, Current = TagIO.Read(p).Tags }).ToList();
    var dupGroups = TagRecovery.FindDuplicates(ritems, null, CancellationToken.None);
    Check(dupGroups.Count == 1 && dupGroups[0].Count == 2, "重複: タグが違っても音声が同じファイルを見つける");
    Check(ritems.Single(i => i.Path == copy1).DuplicateOf?.Path == orig && ritems.Single(i => i.Path == orig).DuplicateOf == null && ritems.Single(i => i.Path == other).DuplicateOf == null,
        "重複: 「(2)」の付かない方を残す・違う曲は重複にしない");

    // AcoustID の検索結果 (JSON) の読み取り
    var json = """
    {"status":"ok","results":[{"id":"a1","score":0.97,"recordings":[{"id":"rec1","title":"Feather","duration":175,
      "artists":[{"name":"Nujabes"},{"name":"Cise Starr","joinphrase":""}],
      "releases":[
        {"id":"relA","title":"Modal Soul","country":"JP","date":{"year":2005},"medium_count":1,"track_count":14,"artists":[{"name":"Nujabes"}],
         "mediums":[{"position":1,"track_count":14,"tracks":[{"position":2,"title":"Feather","artists":[{"name":"Nujabes","joinphrase":" feat. "},{"name":"Cise Starr"}]}]}]},
        {"id":"relB","title":"Hydeout Productions Best","date":{"year":2010},"medium_count":2,"track_count":30,
         "mediums":[{"position":2,"track_count":15,"tracks":[{"position":7,"title":"Feather"}]}]}]}]}]}
    """;
    using var jd = System.Text.Json.JsonDocument.Parse(json);
    var ms = AcoustId.Parse(jd.RootElement);
    var mA = ms.FirstOrDefault(m => m.ReleaseId == "relA");
    Check(ms.Count == 2 && mA != null && mA.Track == 2 && mA.TrackCount == 14 && mA.Album == "Modal Soul" && mA.Year == "2005" && mA.Artist == "Nujabes feat. Cise Starr" && mA.AlbumArtist == "Nujabes",
        "AcoustID の結果から 盤・何曲目・アーティストを読む: " + string.Join(" | ", ms.Select(m => $"{m.Album} {m.Disc}-{m.Track} {m.Artist}")));
    var mB = ms.First(m => m.ReleaseId == "relB");
    Check(mB.Disc == 2 && mB.Track == 7 && mB.DiscCount == 2 && mB.Artist == "Nujabes; Cise Starr", "2 枚組の盤・アーティストが複数 (区切りなし) の読み取り: " + mB.Artist);

    // 同じフォルダの曲はなるべく同じ盤にそろえる
    AcoustMatch M(string rel, string album, int track, double score, int count) => new(score, "r" + track, "T" + track, "A", TimeSpan.Zero, rel, album, "A", "2000", "", 1, 1, track, count);
    var c1 = new RecoveryItem { Path = @"C:\x\Album\1.mp3", Current = new TrackTags(), Matches = [M("best", "Best Of", 5, 0.99, 30), M("orig", "Original", 1, 0.95, 3)] };
    var c2 = new RecoveryItem { Path = @"C:\x\Album\2.mp3", Current = new TrackTags(), Matches = [M("orig", "Original", 2, 0.96, 3)] };
    var c3 = new RecoveryItem { Path = @"C:\x\Album\3.mp3", Current = new TrackTags(), Matches = [M("orig", "Original", 3, 0.9, 3), M("best", "Best Of", 9, 0.92, 30)] };
    TagRecovery.ChooseReleases([c1, c2, c3]);
    Check(new[] { c1, c2, c3 }.All(c => c.Chosen?.ReleaseId == "orig") && c1.Chosen!.Track == 1, "盤の選び方: 同じフォルダの曲が多く入っている盤にそろえる (ベスト盤より元のアルバム)");
    var tf = TagRecovery.TagsFromMatch(new TrackTags { [TagField.Genre] = "Jazz", [TagField.Title] = "壊れた" }, c1.Chosen!);
    Check(tf[TagField.Title] == "T1" && tf[TagField.Album] == "Original" && tf[TagField.Track] == "1" && tf[TagField.Genre] == "Jazz", "指紋の結果でタグを作る (ジャンルなどは残す)");

    // 音声指紋 (ffmpeg の Chromaprint)
    if (Ffmpeg.Find() is { } ffx)
    {
        var wavFp = Path.Combine(rlib, "fp.wav"); WriteWav(wavFp, 15);
        var fp = Ffmpeg.Fingerprint(ffx, wavFp);
        Check(fp.StartsWith("AQ") && fp.Length > 20, "音声指紋を計算 (ffmpeg / Chromaprint): " + fp[..Math.Min(20, fp.Length)] + "…");
    }
    else Console.WriteLine("     (ffmpeg が無いので音声指紋のテストは省略)");

    // AcoustID の実際の検索 (API キーがあるときだけ: 環境変数 ACOUSTID_KEY)
    if (Environment.GetEnvironmentVariable("ACOUSTID_KEY") is { Length: > 0 } akey && args.Contains("--online"))
    {
        var wavFp = Path.Combine(rlib, "fp.wav");
        var acRes = await AcoustId.LookupAsync(akey, Ffmpeg.Fingerprint(Ffmpeg.Find()!, wavFp), TimeSpan.FromSeconds(15), CancellationToken.None);
        Check(true, $"AcoustID に問い合わせできる (結果 {acRes.Count} 件)");
    }
}

// --- ファイル名の復旧 (タグから付け直す。フォルダはそのまま) ---
{
    var nlib = Path.Combine(dir, "renamelib", "Album");
    Directory.CreateDirectory(nlib);
    string N(string name, string title, string no, double sec, string artist = "Artist")
    {
        var p = Path.Combine(nlib, name); WriteMp3(p, sec);
        TagIO.Write(p, new TrackTags { [TagField.Title] = title, [TagField.Track] = no, [TagField.Artist] = artist }, null, new WriteOptions());
        return p;
    }
    var n1 = N("01 Song (2).mp3", "Alpha", "1", 3);
    var n2 = N("track02.mp3", "Beta", "2", 4);
    var n3 = N("x.mp3", "Alpha", "1", 5);           // 同じ名前になる → 番号付き
    var n4 = N("y.mp3", "", "", 6);                 // 曲名なし → 変えない
    var n5 = N("05 Epsilon.mp3", "Gamma", "3", 7);  // 入れ替わり: この名前は n6 が使う
    var n6 = N("03 Gamma.mp3", "Epsilon", "5", 8);
    var n7 = N("04 Delta.mp3", "Delta", "4", 9);    // すでに正しい
    var nfiles = new[] { n1, n2, n3, n4, n5, n6, n7 };
    var rplan = Organizer.PlanRename(nfiles.Select(f => (f, TagIO.Read(f).Tags)), Organizer.RenamePresets[0].Template);
    foreach (var p in rplan) Console.WriteLine($"     {p.Status,-9} {Path.GetFileName(p.Source)} → {Path.GetFileName(p.Target)} {p.Note}");
    Check(rplan.All(p => Path.GetDirectoryName(p.Target) == nlib), "ファイル名の復旧: フォルダは動かさない");
    Check(rplan.Single(p => p.Source == n4).Status == PlanStatus.Conflict && rplan.Single(p => p.Source == n7).Status == PlanStatus.Unchanged, "曲名の無い曲・すでに正しい名前の曲は変えない");
    var rres = Organizer.Execute(rplan, new OrganizeOptions { Mode = OrganizeMode.Move, DestinationRoot = nlib }, Path.Combine(dir, "journal6"), null, CancellationToken.None);
    var names = Directory.GetFiles(nlib).Select(f => (Name: Path.GetFileName(f), Title: TagIO.Read(f).Tags[TagField.Title])).OrderBy(x => x.Name).ToList();
    Console.WriteLine("     → " + string.Join(", ", names.Select(x => $"{x.Name}={x.Title}")));
    Check(rres.Failed == 0 && names.Count == 7, "ファイル名の復旧: エラーなし " + string.Join("; ", rres.Errors));
    Check(names.Contains(("01 Alpha.mp3", "Alpha")) && names.Contains(("01 Alpha (2).mp3", "Alpha")) && names.Contains(("02 Beta.mp3", "Beta")) &&
          names.Contains(("03 Gamma.mp3", "Gamma")) && names.Contains(("05 Epsilon.mp3", "Epsilon")) && names.Contains(("04 Delta.mp3", "Delta")) && names.Contains(("y.mp3", "")),
        "タグどおりの名前に (同じ名前は番号付き・入れ替わりも正しく)");
    var rp2 = Organizer.PlanRename(Directory.GetFiles(nlib).Select(f => (f, TagIO.Read(f).Tags)), "[{Disc}-][{Track:00} ][{Artist} - ]{Title}");
    Check(rp2.Any(p => Path.GetFileName(p.Target) == "02 Artist - Beta.mp3"), "書式「01 アーティスト - 曲名」");
    var rundo = Organizer.Undo(rres.JournalPath!);
    Check(rundo.Failed == 0 && nfiles.All(File.Exists), "元の名前に戻せる " + string.Join("; ", rundo.Errors));
}

// --- 検索欄の絞り込み (大文字小文字・全角半角・ひらがなカタカナ・アクセントを区別しない、空白区切りは AND) ---
{
    var key = SearchText.Key("Spiritual State", "Nujabes", "Nujabes", "モーダル・ソウル", "Hip-Hop", "01 Beyoncé.mp3");
    bool M(string q) => SearchText.Matches(key, SearchText.Terms(q));
    Check(M("nujabes") && M("ＮＵＪＡＢＥＳ") && M("もーだる") && M("beyonce") && M("nujabes spiritual") && M("  state  "), "検索: 表記の違いを区別しない・複数の語");
    Check(!M("nujabes jazz") && !M("stateNujabes") && !M("state nujabesnujabes"), "検索: 含まない語・項目をまたぐ一致はしない");
    Check(SearchText.Terms("").Length == 0 && SearchText.Terms("　a　b ").Length == 2, "検索: 全角空白も区切り");
}

// --- アーティストごとのジャンル統一・国・地域のジャンル ---
{
    var songs = new List<ArtistGenreSong>
    {
        new("Bill Evans", "Waltz for Debby", "Jazz"), new("Bill Evans", "Waltz for Debby", "Jazz"),
        new("Bill Evans", "Sunday at the Village Vanguard", "jazz"), new("Bill Evans", "Portrait in Jazz", "Classical"),
        new("Bill Evans", "Explorations", ""),
        new("Miles Davis", "Kind of Blue", "Jazz"), new("Miles Davis", "Milestones", "Jazz"),       // 1 ジャンルだけ → 対象外
        new("Various Artists", "Hits", "Pop"), new("Various Artists", "Hits 2", "Rock"),             // VA → 対象外
        new("宇多田ヒカル", "First Love", "Pop"), new("宇多田ヒカル", "Distance", "Pop"),             // 名前は漢字+カナ → 日本 → J-Pop
        new("Perfume", "GAME", "Electronic"), new("Perfume", "JPN", "Pop"),                        // 拮抗 (1:1)
        new("周杰倫", "Jay", "Mandopop"),
    };
    Func<string, string?> country = a => a switch { "周杰倫" => "TW", _ => RegionalGenre.GuessFromName(a) };
    var plain = ArtistGenres.Find(songs, null, "Various Artists");
    // 周杰倫 は Mandopop → C-Pop の別名の書き換え (v0.22)
    Check(plain.Select(g => g.Artist).SequenceEqual(["Bill Evans", "Perfume", "周杰倫"]),$"ジャンル統一: 分かれたアーティストだけ ({string.Join(",", plain.Select(g => g.Artist))})");
    var be = plain[0];
    Check(be.Suggested == "Jazz" && be.Genres[0].Albums == 2 && be.EmptySongs == 1 && Math.Abs(be.Share - 2 / 3.0) < 1e-9, "ジャンル統一: 多いジャンル (表記ゆれをまとめて) をおすすめ");
    var reg = ArtistGenres.Find(songs, null, "Various Artists", country);
    Check(reg.Any(g => g.Artist == "宇多田ヒカル" && g.Suggested == "J-Pop" && g.Regional && !g.Split), "地域ジャンル: 日本のアーティストの Pop → J-Pop");
    Check(reg.Any(g => g.Artist == "周杰倫" && g.Suggested == "C-Pop"), "地域ジャンル: 台湾の Mandopop → C-Pop");
    Check(RegionalGenre.Apply("Rock", "JP") == "J-Rock" && RegionalGenre.Apply("Hip Hop", "KR") == "K-Hip Hop" && RegionalGenre.Apply("Visual Kei", "JP") == "Visual Kei"
          && RegionalGenre.Apply("Pop", "US") == "Pop" && RegionalGenre.Apply("Anime", "JP") == "Anime", "地域ジャンル: 大まかなジャンルだけ付け替える");
    Check(RegionalGenre.GuessFromName("あいみょん") == "JP" && RegionalGenre.GuessFromName("아이유") == "KR" && RegionalGenre.GuessFromName("周杰倫") == null
          && RegionalGenre.GuessFromName("Perfume") == null && RegionalGenre.GuessFromName("スティング") == null && RegionalGenre.GuessFromName("宇多田ヒカル") == "JP",
          "地域ジャンル: 名前の文字から国を推定 (カタカナだけは決めない)");
    Check(GenreTaxonomy.ParentOf("C-Pop") == GenreTaxonomy.Pops && GenreTaxonomy.ParentOf("K-Rock") == GenreTaxonomy.Rock && GenreTaxonomy.Canonical("j-hip hop") == "J-Hip Hop",
          "地域ジャンル: 親ジャンルと表記");
    var mixed = new List<ArtistGenreSong>
    {
        new("天野月子", "A", "J-Pop"), new("天野月子", "B", "J-Pop"), new("天野月子", "C", "Pops"), new("天野月子", "D", "Rock"),
        new("Michael Jackson", "Bad", "Pop"), new("Michael Jackson", "Thriller", "Pop"), new("Michael Jackson", "Off the Wall", "Pops"),
        new("Toto", "IV", "Pops"), new("Toto", "Hydra", "Pops"),                                                    // Pops だけ → 対象外
    };
    var mx = ArtistGenres.Find(mixed, null, "VA", a => a == "天野月子" ? "JP" : a == "Toto" ? "US" : "US");
    var amano = mx.First(g => g.Artist == "天野月子");
    Check(amano.Genres[0] is ("J-Pop", 3, 3) && amano.Genres[1].Genre == "J-Rock" && amano.Share == 0.75 && amano.Merged["J-Pop"].SequenceEqual(["Pops"]),
          "ジャンル統一: 国のジャンルにまとめて数える (J-Pop + Pops → J-Pop 3 枚)");
    Check(mx.First(g => g.Artist == "Michael Jackson") is { Suggested: "Pop", Split: true } && !mx.Any(g => g.Artist == "Toto"), "ジャンル統一: Pop と Pops をまとめる");
    var need = ArtistGenres.NeedCountry(songs, "Various Artists").Select(x => x.Artist).ToList();
    Check(need.Contains("Perfume") && need.Contains("宇多田ヒカル") && !need.Contains("Bill Evans") && !need.Contains("Miles Davis"), $"地域ジャンル: 国を調べるアーティスト ({string.Join(",", need)})");
    var cpath = Path.Combine(Path.GetTempPath(), $"ts-smoke-countries-{Environment.ProcessId}.json");
    var cc = new ArtistCountries(cpath); cc.Set("Perfume", "JP"); cc.Set("Nobody", ""); cc.Save();
    var cc2 = new ArtistCountries(cpath);
    Check(cc2.Get("perfume") == "JP" && cc2.Get("Nobody") == "" && cc2.Get("Other") == null, "地域ジャンル: 国の記録の保存・読み込み");
    File.Delete(cpath);

    // 重複を探す (v0.23)
    {
        static TimeSpan t(double s) => TimeSpan.FromSeconds(s);
        var ds = new List<DupSong>
        {
            new(@"X:\A\01 Song.mp3", "Song", "Band", "Album", t(200), 320, "MP3", false, 8),                 // 0 残す
            new(@"X:\A\01 Song (2).mp3", "Song", "Band", "Album", t(200), 320, "MP3", false, 8),             // 1 同じ音声のコピー
            new(@"X:\A\01 Song.flac", "Song (2011 Remaster)", "Band", "Album", t(201), 900, "FLAC", true, 5), // 2 ロスレス → こちらを残す
            new(@"X:\Best\05 Song.mp3", "Song", "Band", "Best", t(200.5), 256, "MP3", false, 8),            // 3 別アルバム
            new(@"X:\A\02 Song (Live).mp3", "Song (Live)", "Band", "Album", t(200), 320, "MP3", false, 8),   // 4 ライブ → 別の曲
            new(@"X:\A\03 Other.mp3", "Other", "Band", "Album", t(200), 320, "MP3", false, 8),              // 5 別の曲
            new(@"X:\A\04 Song.mp3", "Song", "Band", "Album", t(260), 320, "MP3", false, 8),                // 6 長さが違う
            new(@"X:\N\Intro.mp3", "Intro", "", "", t(60), 128, "MP3", false, 1), new(@"X:\M\Intro.mp3", "Intro", "", "", t(60), 128, "MP3", false, 1), // アーティストなし
        };
        Func<string, string?> fakeHash = p => p.Contains("01 Song") && p.EndsWith(".mp3") ? "H1" : p;
        var dg = DuplicateFinder.Find(ds, new DupOptions { AcrossAlbums = false }, fakeHash);
        Check(dg.Count == 1 && dg[0].Members.Select(m => m.Index).OrderBy(i => i).SequenceEqual([0, 1, 2]) && dg[0].Members[0] is { Index: 2, Keep: true }
              && dg[0].Members.First(m => m.Index == 1) is { Suggest: true } && dg[0].Members.First(m => m.Index == 0) is { Suggest: true },
              $"重複: 同じアルバムの同じ曲・(2) のコピー・リマスター表記 ({string.Join(" / ", dg.Select(g => string.Join(",", g.Members.Select(m => $"{m.Index}{(m.Keep ? "*" : "")}"))))})");
        var dg2 = DuplicateFinder.Find(ds, new DupOptions { AcrossAlbums = true }, fakeHash);
        var best = dg2.SelectMany(g => g.Members).FirstOrDefault(m => m.Index == 3);
        Check(best is { Suggest: false } && !dg2.SelectMany(g => g.Members).Any(m => m.Index is 4 or 5 or 6 or 7 or 8), "重複: 別アルバムは選ばない・ライブ/別の曲/長さ違い/アーティストなしは別");
        var dg3 = DuplicateFinder.Find(ds, new DupOptions { CompareTags = false }, fakeHash);
        Check(dg3.Count == 1 && dg3[0].AllSameAudio && dg3[0].Members.Count == 2 && dg3[0].Members[0].Index == 0, "重複: 音声データだけで比べる");
        // キャッシュの長さ (ミリ秒未満切り捨て) と読み直した長さ (端数あり) が混ざっても同じ音声を見つける
        var mixedLen = new List<DupSong>
        {
            new(@"X:\A\x.mp3", "", "", "", TimeSpan.FromMilliseconds(57521), 189, "MP3", false, 1),
            new(@"X:\B\x.mp3", "", "", "", TimeSpan.FromMilliseconds(57521.6326), 189, "MP3", false, 1),
        };
        Check(DuplicateFinder.Find(mixedLen, new DupOptions(), _ => "same").Count == 1, "重複: 長さの端数が違っても音声データを比べる");
        Check(DuplicateFinder.NormalizeTitle("Song - 2011 Remaster") == "song" && DuplicateFinder.NormalizeTitle("Song [Remastered 2009]") == "song"
              && DuplicateFinder.NormalizeTitle("Song (Live)") != "song" && DuplicateFinder.NormalizeTitle("Ｓｏｎｇ") == "song", "重複: 曲名の比較");
    }

    // アートワーク検索 (v0.24): アルバム名の整理・一致度・並べ方
    {
        Check(TuneShelf.Core.Online.CoverArt.CleanAlbum("Abbey Road (Disc 1)") == "Abbey Road" && TuneShelf.Core.Online.CoverArt.CleanAlbum("天龍 [CD2]") == "天龍"
              && TuneShelf.Core.Online.CoverArt.CleanAlbum("Mint Jams") == "Mint Jams", "アートワーク: アルバム名から Disc を除く");
        TuneShelf.Core.Online.ArtworkCandidate C(string src, string t, string a, string url) => new() { Source = src, Title = t, Artist = a, Url = url, ThumbUrl = url, Caption = t };
        var exact = C("Deezer", "Abbey Road", "The Beatles", "u1");
        var remaster = C("iTunes", "Abbey Road (Remastered)", "The Beatles", "u2");
        var other = C("iTunes", "Let It Be", "The Beatles", "u3");
        var wrongArtist = C("iTunes", "Abbey Road", "George Benson", "u4");
        double S(TuneShelf.Core.Online.ArtworkCandidate c) => c.Score = TuneShelf.Core.Online.CoverArt.Score("The Beatles", "Abbey Road", c);
        Check(S(exact) > 0.95 && S(remaster) >= 0.85 && S(other) < 0.8 && S(wrongArtist) < S(exact) && S(wrongArtist) >= 0.6,
            $"アートワーク: 一致度 ({exact.Score:0.00} {remaster.Score:0.00} {other.Score:0.00} {wrongArtist.Score:0.00})");
        var dupUrl = C("iTunes", "Abbey Road", "The Beatles", "u1");
        dupUrl.Score = 1;
        var ranked = TuneShelf.Core.Online.CoverArt.Rank([other, wrongArtist, remaster, exact, dupUrl]);
        Check(ranked.Count == 4 && ranked[0].Url == "u1" && ranked[^1].Url == "u3", "アートワーク: 同じ画像は 1 つ、一致度の高い順 (" + string.Join(",", ranked.Select(r => r.Url)) + ")");
        // v0.25: 本・オーディオブックの情報源
        Check(TuneShelf.Core.Online.CoverArt.CleanAlbum("Live Wire 7/8") == "Live Wire" && TuneShelf.Core.Online.CoverArt.CleanAlbum("Album 24/7") == "Album 24/7"
              && TuneShelf.Core.Online.CoverArt.CleanAlbum("Hits (Disc 2/3)") == "Hits" && TuneShelf.Core.Online.CoverArt.CleanAlbum("24/7") == "24/7", "アートワーク: 「7/8」(何枚目) を除く");
        Check(TuneShelf.Core.Online.CoverArt.BookTerm("Various Artists", "DUO 3.0") == "DUO 3.0" && TuneShelf.Core.Online.CoverArt.BookTerm("(アーティスト不明)", "DUO 3.0") == "DUO 3.0"
              && TuneShelf.Core.Online.CoverArt.BookTerm("遠山顕", "快適♪トラベル英会話") == "快適♪トラベル英会話 遠山顕", "アートワーク: 本を探す語");
        var book = C(TuneShelf.Core.Online.CoverArt.ITunesBooksName, "DUO 3.0", "鈴木陽一", "b1");
        var music = C("iTunes", "DUO 3.0", "鈴木陽一", "b2");
        var sb = TuneShelf.Core.Online.CoverArt.ScoreFor("アルク", "DUO 3.0", book);
        var sm = TuneShelf.Core.Online.CoverArt.ScoreFor("アルク", "DUO 3.0", music);
        Check(sb >= 0.85 && sm < 0.8, $"アートワーク: 本は題名だけの一致も認める ({sb:0.00} / 音楽 {sm:0.00})");
    }

    // 国別ジャンル (v0.22: ヨーロッパ・東南アジア・インド・中東・中南米)
    Check(GenreTaxonomy.Canonical("Mandopop") == "C-Pop" && GenreTaxonomy.Canonical("Cantopop") == "C-Pop" && GenreTaxonomy.Canonical("Chinese Pop") == "C-Pop"
          && GenreTaxonomy.Canonical("Thai Pops") == "T-Pop" && GenreTaxonomy.Canonical("J-Pops") == "J-Pop" && GenreTaxonomy.Canonical("Pops") == "Pops"
          && GenreTaxonomy.Canonical("UK Pop") == "British Pop" && GenreTaxonomy.Canonical("french pops") == "French Pop",
          $"国別ジャンル: 別名をまとめる ({GenreTaxonomy.Canonical("Mandopop")}, {GenreTaxonomy.Canonical("Thai Pops")}, {GenreTaxonomy.Canonical("UK Pop")})");
    Check(RegionalGenre.Apply("Pop", "GB") == "British Pop" && RegionalGenre.Apply("Pops", "FR") == "French Pop" && RegionalGenre.Apply("Pop", "SE") == "Swedish Pop"
          && RegionalGenre.Apply("Pop", "TH") == "T-Pop" && RegionalGenre.Apply("Rock", "IN") == "Indian Rock" && RegionalGenre.Apply("Pop", "EG") == "Arabic Pop"
          && RegionalGenre.Apply("Hip-Hop", "FR") == "French Hip Hop" && RegionalGenre.Apply("Pop", "MX") == "Latin Pop" && RegionalGenre.Apply("Pop", "CA") == "Pop"
          && RegionalGenre.Apply("French Pop", "BE") == "Belgian Pop" && RegionalGenre.Apply("Chanson", "FR") == "Chanson" && RegionalGenre.Apply("Latin Pop", "ES") == "Latin Pop"
          && RegionalGenre.Apply("Britpop", "GB") == "Britpop" && RegionalGenre.Apply("Soul", "GB") == "British R&B",
          $"国別ジャンル: 付け替え ({RegionalGenre.Apply("Pop", "GB")}, {RegionalGenre.Apply("Pop", "TH")}, {RegionalGenre.Apply("Pop", "EG")})");
    Check(GenreTaxonomy.ParentOf("British Pop") == GenreTaxonomy.Pops && GenreTaxonomy.ParentOf("French Rock") == GenreTaxonomy.Rock
          && GenreTaxonomy.ParentOf("Swedish Hip Hop") == GenreTaxonomy.HipHop && GenreTaxonomy.ParentOf("Indian R&B") == GenreTaxonomy.RnB
          && GenreTaxonomy.ParentOf("T-Pop") == GenreTaxonomy.Pops && GenreTaxonomy.ParentOf("Latin Pop") == GenreTaxonomy.Latin && GenreTaxonomy.ParentOf("Brazilian Pop") == GenreTaxonomy.Latin,
          $"国別ジャンル: 親ジャンル ({GenreTaxonomy.ParentOf("British Pop")}, {GenreTaxonomy.ParentOf("Brazilian Pop")})");
    Check(RegionalGenre.GuessFromName("ปาล์มมี่") == "TH" && RegionalGenre.GuessFromName("עומר אדם") == "IL" && RegionalGenre.GuessFromName("Σάκης Ρουβάς") == "GR"
          && RegionalGenre.GuessFromName("ΛRCΛNGΣL") == null && RegionalGenre.GuessFromName("अरिजीत सिंह") == "IN" && RegionalGenre.GuessFromName("Sơn Tùng M-TP") == "VN"
          && RegionalGenre.GuessFromName("Björk") == null && RegionalGenre.GuessFromName("فيروز") == null,
          "国別ジャンル: 名前の文字から国を推定 (タイ・ヘブライ・ギリシャ・インド・ベトナム)");
    Check(RegionalGenre.CountryFor("林俊傑", "SG") == "SG-C" && RegionalGenre.Apply("Pop", "SG-C") == "C-Pop" && RegionalGenre.Apply("Pop", "SG") == "Singaporean Pop"
          && RegionalGenre.Apply("C-Pop", "SG") == "C-Pop" && RegionalGenre.CountryName("SG-C") == "シンガポール" && RegionalGenre.CountryName("FR") == "フランス",
          "国別ジャンル: シンガポールの華人歌手は C-Pop");
    Check(RegionalGenre.IsRegional("French Pop") && RegionalGenre.IsRegional("Mandopop") && !RegionalGenre.IsRegional("Pop") && RegionalGenre.IsCandidate("British Rock"),
          "国別ジャンル: 地域のジャンルかどうか");
    var eu = new List<ArtistGenreSong>
    {
        new("ABBA", "Arrival", "Pop"), new("ABBA", "Voulez-Vous", "Pops"), new("ABBA", "Gold", "Swedish Pop"),
        new("Jay Chou", "Jay", "Mandopop"), new("Jay Chou", "Fantasy", "Cantopop"),
    };
    var euG = ArtistGenres.Find(eu, null, "VA", a => a == "ABBA" ? "SE" : null);
    Check(euG.First(g => g.Artist == "ABBA") is { Suggested: "Swedish Pop", Genres.Count: 1 } && euG.First(g => g.Artist == "Jay Chou") is { Suggested: "C-Pop", Genres.Count: 1 },
          "国別ジャンル: ABBA → Swedish Pop、Mandopop + Cantopop → C-Pop (国が分からなくても)");
}

// --- CD 取り込み (ドライブなしで確かめられる部分: CRC・WAV・CD-Text の解釈) ---
{
    Check(CdRipper.Crc32("123456789"u8) == 0xCBF43926, "CD: CRC32 (EAC と同じ計算)");
    var pcm = new byte[44100 * 4]; for (var i = 0; i < pcm.Length; i++) pcm[i] = (byte)(i * 7);
    var ripWav = Path.Combine(Path.GetTempPath(), $"ts-smoke-{Environment.ProcessId}.wav");
    CdRipper.Save(pcm, RipFormat.Wav, ripWav, null, default);
    var wf = TagIO.Read(ripWav);
    Check(Math.Abs(wf.Duration.TotalSeconds - 1) < 0.01 && new FileInfo(ripWav).Length == pcm.Length + 44, "CD: WAV で保存 (1 秒)");
    File.Delete(ripWav);
    // CD-Text: アルバム (トラック 0) と 2 曲のタイトル、演奏者は 2 曲目が TAB (前と同じ)
    static byte[] Packs(int type, byte[] text)
    {
        var list = new List<byte>(); var seq = 0;
        for (var off = 0; off < text.Length; off += 12)
        {
            var chunk = text.Skip(off).Take(12).ToArray();
            list.AddRange(new byte[] { (byte)type, 0, (byte)seq++, 0 }); list.AddRange(chunk); list.AddRange(new byte[12 - chunk.Length]); list.AddRange(new byte[2]);
        }
        return list.ToArray();
    }
    var latin = System.Text.Encoding.Latin1;
    var packs = Packs(0x80, latin.GetBytes("My Album\0First\0Second\0")).Concat(Packs(0x81, latin.GetBytes("Band\0Singer\0\t\0"))).ToArray();
    var ct = CdDrive.ParseCdText(packs);
    // AccurateRip: ずらし計算で探したオフセットが、切り出して直接計算した値と一致するか / DB ファイルの解釈
    {
        var rnd = new Random(1);
        const int margin = 700, samples = 588 * 50;
        var ext = new byte[(samples + 2 * margin) * 4]; rnd.NextBytes(ext);
        var (v1, v2) = TuneShelf.Core.Online.AccurateRip.Checksums(ext.AsSpan((margin + 123) * 4, samples * 4), false, false);
        var hits = TuneShelf.Core.Online.AccurateRip.FindOffsets(ext, margin, samples, [(v1, 5)]);
        Check(hits.Count == 1 && hits[0].Offset == 123 && hits[0].Confidence == 5, $"CD: AccurateRip のオフセット検出 (+123 → {string.Join(",", hits.Select(h => h.Offset))})");
        var ids = new TuneShelf.Core.Online.AccurateRip.DiscIds(0x00179937, 0x0108dfc1, 0xb40e420e, 2);
        var bin = new List<byte> { 2 }; bin.AddRange(BitConverter.GetBytes(ids.Id1)); bin.AddRange(BitConverter.GetBytes(ids.Id2)); bin.AddRange(BitConverter.GetBytes(ids.Cddb));
        foreach (var (c, crc) in new[] { (7, v1), (3, v2) }) { bin.Add((byte)c); bin.AddRange(BitConverter.GetBytes(crc)); bin.AddRange(new byte[4]); }
        var ar = TuneShelf.Core.Online.AccurateRip.Parse(bin.ToArray(), ids);
        Check(ar != null && ar.Match(0, v1, 0) == (7, 7) && ar.Match(1, 1, v2) == (3, 3) && ar.Match(1, 1, 2).Matched == 0, "CD: AccurateRip の DB ファイルを読んで照合");
        Check(ids.Url.EndsWith("/7/3/9/dBAR-002-00179937-0108dfc1-b40e420e.bin"), "CD: AccurateRip の URL");
    }
    Check(ct != null && ct.Album == "My Album" && ct.Titles[1] == "First" && ct.Titles[2] == "Second" && ct.AlbumArtist == "Band" && ct.Artists[1] == "Singer" && ct.Artists[2] == "Singer",
        "CD: CD-Text の曲名・演奏者 (TAB は前と同じ)");
}

// --- まとめて編集 (ジャンル・アーティスト・アルバム名の変更・まとめ) ---
{
    TrackTags T(string artist, string albumArtist, string album, string genre, string artistSort = "") =>
        new() { [TagField.Artist] = artist, [TagField.AlbumArtist] = albumArtist, [TagField.Album] = album, [TagField.Genre] = genre, [TagField.ArtistSort] = artistSort };
    var tracks = new List<TrackTags>
    {
        T("Nujabes", "Nujabes", "Modal Soul", "Hip Hop", "ぬじゃべす"),
        T("nujabes ft. Shing02", "Nujabes", "Modal Soul", "Hip-Hop"),
        T("Shing02", "Nujabes", "Modal Soul", "Hip-Hop"),      // ゲストの曲: アーティストはそのまま
        T("Fat Jon", "", "Other", "Jazz"),
    };
    // ジャンルを 1 つに (表記ゆれをまとめる)
    var s1 = new BulkEditSpec(); s1.Set[TagField.Genre] = "Hip-Hop";
    var c1 = BulkEdit.Compute(tracks.Take(3).ToList(), s1);
    Check(c1.Count == 1 && c1[0].Index == 0 && c1[0].New == "Hip-Hop", "ジャンルをまとめる: 変わるのは違う曲だけ " + c1.Count);
    // アーティスト名の変更: 名前が同じ部分だけ (ft. 以降は残す、ゲストの曲・大文字小文字違いも)
    var s2 = new BulkEditSpec { RenameArtistTo = "NUJABES", ArtistNames = ["Nujabes"], KeepFeat = true };
    var c2 = BulkEdit.Compute(tracks, s2);
    string New(List<(int Index, TagField Field, string Old, string New)> cs, int i, TagField f) => cs.FirstOrDefault(c => c.Index == i && c.Field == f).New ?? "(変わらない)";
    Check(New(c2, 0, TagField.Artist) == "NUJABES" && New(c2, 1, TagField.Artist) == "NUJABES ft. Shing02" && New(c2, 2, TagField.Artist) == "(変わらない)" &&
          New(c2, 2, TagField.AlbumArtist) == "NUJABES" && !c2.Any(c => c.Index == 3),
          "アーティスト名の変更: " + string.Join(" / ", c2.Select(c => $"{c.Index}:{c.Field}={c.New}")));
    Check(New(c2, 0, TagField.ArtistSort) == "" && !c2.Any(c => c.Index != 0 && c.Field == TagField.ArtistSort), "名前を変えた曲の読みを空にする");
    // 全曲を同じ値に (ft. を残す / 残さない)
    var s3 = new BulkEditSpec { KeepFeat = true, ClearSort = false }; s3.Set[TagField.Artist] = "X"; s3.Set[TagField.Album] = "";
    var c3 = BulkEdit.Compute(tracks, s3);
    Check(New(c3, 1, TagField.Artist) == "X ft. Shing02" && New(c3, 3, TagField.Album) == "" && !c3.Any(c => c.Field == TagField.ArtistSort), "ft. を残して全曲を同じ名前に・空にする");
    s3.KeepFeat = false;
    Check(New(BulkEdit.Compute(tracks, s3), 1, TagField.Artist) == "X", "ft. も含めて置き換え");
    var s4 = new BulkEditSpec(); s4.Set[TagField.Year] = "２０２４年";
    Check(BulkEdit.Compute(tracks, s4).All(c => c.New == "2024"), "数値項目は正規化 (全角 → 2024)");
}

// --- 一括取得の結果の記録 ---
{
    var lq = new TuneShelf.Core.Online.AlbumQuery([new TuneShelf.Core.Online.LocalTrack(new TrackTags(), TimeSpan.FromSeconds(200), "01.mp3")], "Nujabes", "Modal Soul");
    var lcFile = Path.Combine(dir, "lookup-cache.json.gz");
    TuneShelf.Core.Online.LookupCache.Load(lcFile);
    var k = TuneShelf.Core.Online.LookupCache.Key(lq, TuneShelf.Core.Online.AutoSource.Auto, "JP", true);
    var cand = new TuneShelf.Core.Online.ReleaseCandidate { Source = "iTunes", Id = "1078914477", Title = "Modal Soul", Score = 95, Genre = "Hip-Hop/Rap", Detailed = true,
        Tracks = [new TuneShelf.Core.Online.ReleaseTrack { Disc = 1, Number = 1, Title = "Feather", Length = TimeSpan.FromSeconds(200) }] };
    TuneShelf.Core.Online.LookupCache.Put(k, 70, cand);
    TuneShelf.Core.Online.LookupCache.Save();
    TuneShelf.Core.Online.LookupCache.Load(lcFile);
    Check(TuneShelf.Core.Online.LookupCache.TryGet(k, 70, out var hit) && hit?.Id == "1078914477" && hit.Tracks.Count == 1 && hit.Tracks[0].Title == "Feather", "一括取得の結果を記録して次回に使う");
    Check(!TuneShelf.Core.Online.LookupCache.TryGet(k.Replace("Auto", "MusicBrainz"), 70, out _), "検索先が違えば記録を使わない");
    TuneShelf.Core.Online.LookupCache.Put(k, 60, new TuneShelf.Core.Online.ReleaseCandidate { Source = "iTunes", Id = "x", Score = 65 });
    Check(!TuneShelf.Core.Online.LookupCache.TryGet(k, 80, out _), "前回より厳しい基準なら取り直す");
}

// --- 文字化けの修復 (Shift_JIS を Latin-1 として書いたタグ) ---
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
string Garble(string s) => System.Text.Encoding.Latin1.GetString(System.Text.Encoding.GetEncoding(932).GetBytes(s));
foreach (var jpText in new[] { "オーバーマン キングゲイナー", "鳥の詩", "山本麻里安", "ささきいさお", "ちっちゃな雪使いシュガー ED", "マジンガーＺ　OP英語詞", "桃井はるこ" })
    Check(TextRepair.FixMojibake(Garble(jpText)) == jpText, $"文字化けを修復: {Garble(jpText)} → {TextRepair.FixMojibake(Garble(jpText))}");
foreach (var good in new[] { "Jimmy Ågren", "Georg Friedrich Händel", "Canvas boy × Palette girl", "Beyoncé", "Café Müller", "Björk", "Señor", "Ågren, Jimmy", "MAZINGER Z", "宇多田ヒカル", "Sigur Rós", "Mötley Crüe",
    "Brahms; Hélène Grimaud", "Cachaça (Baião)", "Générique", "Márta Sebestyén", "Gånglåt från Knapptibble", "Albéniz: Iberia - XI Jeréz", "Júdás", "Coletânea I - Canções" })
    Check(TextRepair.FixMojibake(good) == good, $"正しい西欧文字は変えない: {good} → {TextRepair.FixMojibake(good)}");
Check(TextRepair.FixMojibake(System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes("Café ジャズ"))) == "Café ジャズ", "UTF-8 の文字化けも修復");
var garbledFile = Path.Combine(dir, "garbled.mp3"); WriteMp3(garbledFile, 3);
TagIO.Write(garbledFile, new TrackTags { [TagField.Title] = "MAZINGER Z", [TagField.Artist] = Garble("ささきいさお") }, null, new WriteOptions());
var gt = TagIO.Read(garbledFile).Tags;
Check(TextRepair.Repair(gt)?[TagField.Artist] == "ささきいさお" && TextRepair.Repair(gt)?[TagField.Title] == "MAZINGER Z", "ファイルのタグの文字化けを修復: " + TextRepair.Repair(gt)?[TagField.Artist]);
Check(TagTools.MainArtist("Nujabes; fat jon") == "Nujabes" && TagTools.MainArtist("tsutchie; FORCE OF NATURE") == "tsutchie", "複数アーティスト (;) はフォルダには最初の 1 人");

// --- 音声部分が壊れていてもタグは読む ---
var broken = Path.Combine(dir, "broken.mp3"); WriteMp3(broken, 3);
TagIO.Write(broken, new TrackTags { [TagField.Title] = "Wake Up the City", [TagField.Artist] = "Incognito", [TagField.Album] = "Jazz Funk", [TagField.Genre] = "Acid Jazz" }, null, new WriteOptions());
{
    var bytes = File.ReadAllBytes(broken);
    var tagEnd = 10 + ((bytes[6] << 21) | (bytes[7] << 14) | (bytes[8] << 7) | bytes[9]);
    for (var i = tagEnd; i < bytes.Length; i++) bytes[i] = 0x00; // 音声のフレームを壊す
    File.WriteAllBytes(broken, bytes);
}
var br = TagIO.Read(broken);
Check(br.ReadError == null && br.Tags[TagField.Artist] == "Incognito", "音声が壊れたファイルもタグを読む: " + (br.ReadError ?? br.Tags[TagField.Artist]));

// --- ライブラリ全体の仕訳: 親ジャンルに分けられないものは「_未整理」へ、空フォルダは削除 ---
var ulib = Path.Combine(dir, "unsortedlib");
string UT(string rel, string? genre)
{
    var p = Path.Combine(ulib, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!);
    WriteMp3(p, 4);
    if (genre != null) TagIO.Write(p, new TrackTags { [TagField.Title] = "T", [TagField.Artist] = "A", [TagField.Album] = "B", [TagField.Genre] = genre, [TagField.Track] = "1" }, null, new WriteOptions());
    return p;
}
var u1 = UT(@"Rock\Rock\A\B\01 T.mp3", "Rock");
File.WriteAllBytes(Path.Combine(ulib, @"Rock\Rock\A\B\cover.jpg"), MakePng(16));
Directory.CreateDirectory(Path.Combine(ulib, @"Rock\Rock\A\B\Scans")); File.WriteAllText(Path.Combine(ulib, @"Rock\Rock\A\B\Scans\back.txt"), "x");
var u2 = UT(@"Downloads\untagged.mp3", null);
Directory.CreateDirectory(Path.Combine(ulib, "Chinese Pops")); File.WriteAllText(Path.Combine(ulib, @"Chinese Pops\info.txt"), "x");
Directory.CreateDirectory(Path.Combine(ulib, @"Rock\Rock\Old\Album")); File.WriteAllBytes(Path.Combine(ulib, @"Rock\Rock\Old\Album\cover.jpg"), MakePng(16));
var emptyDeep = Path.Combine(ulib, @"Death Metal\Dream Theater\Disc 2"); Directory.CreateDirectory(emptyDeep);
var wmp = Path.Combine(emptyDeep, "AlbumArtSmall.jpg"); File.WriteAllBytes(wmp, MakePng(8)); File.SetAttributes(wmp, FileAttributes.Hidden | FileAttributes.System);
var uo = new OrganizeOptions { DestinationRoot = ulib, SourceRoot = ulib, Template = OrganizeTemplates.GenreTree };
var up1 = Organizer.Plan(new[] { u1, u2 }.Select(f => (f, TagIO.Read(f).Tags)), uo);
var ur1 = Organizer.Execute(up1, uo, Path.Combine(dir, "journal4"), null, CancellationToken.None);
var upl = Organizer.PlanGatherByType(ulib, new[] { u2 }).Items;
foreach (var p in upl) Console.WriteLine($"     {Path.GetRelativePath(ulib, p.Source)} → {Path.GetRelativePath(ulib, p.Target)}");
var ur2 = Organizer.Execute(upl, uo, Path.Combine(dir, "journal4"), null, CancellationToken.None);
var removedDirs = Organizer.RemoveEmptyFolders(ulib);
var utop = Directory.GetDirectories(ulib).Select(Path.GetFileName).OrderBy(x => x).ToList();
Console.WriteLine("     ルート: " + string.Join(", ", utop) + $" (空フォルダ削除 {removedDirs})");
Check(ur2.Failed == 0 && utop.SequenceEqual(new[] { "_未整理", "Rock" }), "ルートは親ジャンルと「_未整理」だけ: " + string.Join(", ", utop));
Check(File.Exists(Path.Combine(ulib, @"_未整理\Mp3\Downloads - untagged.mp3")) && File.Exists(Path.Combine(ulib, @"_未整理\Txt\Chinese Pops - info.txt")), "タグの無い曲・残りのファイルは種類別 (Mp3・Txt) に「_未整理」へ");
Check(File.Exists(Path.Combine(ulib, @"_未整理\Jpg\Old - Album - cover.jpg")) && !Directory.Exists(Path.Combine(ulib, @"Rock\Rock\Old")), "音源の無くなったアルバムフォルダの画像も Jpg へ、元のフォルダは削除");
Check(File.Exists(Path.Combine(ulib, @"Rock\Rock\A\B\Scans\back.txt")) && File.Exists(Path.Combine(ulib, @"Rock\Rock\A\B\cover.jpg")), "アルバムの付属フォルダ・画像はそのまま");
Check(!Directory.Exists(Path.Combine(ulib, "Death Metal")), "隠しファイルだけの空フォルダは削除");
var uj = Organizer.CombineJournals(ur1.JournalPath, ur2.JournalPath);
var uundo = Organizer.Undo(uj!);
Check(uundo.Failed == 0 && File.Exists(u2) && File.Exists(Path.Combine(ulib, @"Chinese Pops\info.txt")), "まとめた記録で両方とも元に戻せる " + string.Join("; ", uundo.Errors));

// --- TOC ---
var toc = DiscToc.FromDurations([TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(180)]);
Check(toc.Offsets[1] == 150 + 15000 && toc.CddbId.Length == 8, $"TOC {toc.MusicBrainzToc} id={toc.CddbId}");

if (args.Contains("--genre-snapshot") || args.Contains("--genre-web"))
{
    // ネット (Wikidata) の情報から親ジャンルを決める。--genre-snapshot <出力先> でアプリ同梱用のデータを作る
    var gfile = Path.Combine(dir, "wikidata-genres.json.gz");
    if (args.Contains("--genre-snapshot"))
    {
        var i = Array.IndexOf(args, "--genre-snapshot");
        var outFile = i + 1 < args.Length ? args[i + 1] : gfile;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var graph = await GenreWeb.DownloadAsync(new Progress<string>(Console.WriteLine), CancellationToken.None);
        GenreWeb.SaveTo(outFile, graph);
        Console.WriteLine($"     snapshot: {outFile} {new FileInfo(outFile).Length / 1024} KB, nodes={graph.Nodes.Count}, names={graph.Names.Count}, {sw.Elapsed.TotalSeconds:F0}s");
        gfile = outFile;
    }
    GenreWeb.Load(gfile);
    string[] gs = ["Drum & Bass", "Death Metal", "Djent", "AOR", "J-Pop", "C-Pop", "Thai Pop", "Afro-Cuban", "Afro-Cuban Jazz", "Dark Wave", "EBM", "Gothic",
        "Experimental", "Free Improvisation", "Hip Hop", "Jazz Rock", "Karaoke", "Shoegaze", "Bossa Nova", "City Pop", "Synth-Pop", "Trip Hop", "House",
        "Post-Rock", "Industrial", "Neo-Soul", "Enka", "Anime", "Video Game", "Soundtrack", "Zydeco", "New Wave", "Dubstep", "Grindcore", "K-Pop", "Salsa",
        "Ska", "Bluegrass", "Gospel", "Ambient", "Trance", "Techno", "Visual Kei", "Kayokyoku", "Metalcore", "Hard Rock", "Alternative", "Punk", "R&B", "Funk"];
    foreach (var g in gs)
    {
        var r = GenreWeb.Get(g)!;
        var builtIn = GenreTaxonomy.BuiltInParentOf(g);
        var final = GenreTaxonomy.Explain(g);
        Console.WriteLine($"     {g,-18} → 最終:{final.Parent,-14}({final.Source,-7}) ネット:{(r.Parent == "" ? "-" : r.Parent + (r.Weak ? "?" : "")),-15} 内蔵:{builtIn,-14} {r.Path}");
    }
    Check(GenreWeb.GenreCount > 5000, $"Wikidata のジャンル {GenreWeb.GenreCount} 件");
    Check(GenreTaxonomy.ParentOf("J-Pop") == "Pops" && GenreTaxonomy.ParentOf("Afro-Cuban") == "Latin" && GenreTaxonomy.ParentOf("AOR") == "Rock", "ご指定の例 (J-Pop / Afro-Cuban / AOR)");
    Check(GenreTaxonomy.ParentOf("Drum & Bass") == "Electronic", "ネット: Drum & Bass → Electronic");
    Check(GenreTaxonomy.ParentOf("Death Metal") == "Metal", "ネット: Death Metal → Metal");
}

if (online)
{
    var ct = CancellationToken.None;
    List<ReleaseCandidate> mb = [];
    try { mb = await MusicBrainz.SearchAsync("宇多田ヒカル", "First Love", 0, ct); }
    catch (Exception ex) { Console.WriteLine("     MusicBrainz: " + ex.Message); }
    Check(mb.Count > 0, $"MusicBrainz 検索 {mb.Count} 件: {mb.FirstOrDefault()?.Display}");
    if (mb.Count > 0)
    {
        await MusicBrainz.FillDetailsAsync(mb[0], ct);
        Check(mb[0].Tracks.Count > 0, $"MusicBrainz 詳細 {mb[0].Tracks.Count} 曲 genre={mb[0].Genre} art={mb[0].ArtworkUrl}");
        // 取得した曲の長さから TOC を作って逆引き
        if (mb[0].Tracks.All(t => t.Length > TimeSpan.Zero) && mb[0].DiscCount == 1)
        {
            var t2 = DiscToc.FromDurations(mb[0].Tracks.Select(t => t.Length));
            var byToc = await MusicBrainz.LookupTocAsync(t2, ct);
            Check(byToc.Count > 0, $"MusicBrainz TOC 検索 {byToc.Count} 件");
            try
            {
                var gn = await Gnudb.QueryAsync(t2, ct);
                Console.WriteLine($"     gnudb 応答 {gn.Count} 件 {gn.FirstOrDefault()?.Display}");
                if (gn.Count > 0) { await Gnudb.FillDetailsAsync(gn[0], ct); Console.WriteLine($"     gnudb 詳細 {gn[0].Tracks.Count} 曲 {gn[0].Year} {gn[0].Genre}"); }
            }
            catch (Exception ex) { Console.WriteLine("     gnudb: " + ex.Message); }
        }
    }
    var it = await ITunes.SearchAsync("宇多田ヒカル", "First Love", "JP", ct);
    Check(it.Count > 0, $"iTunes 検索 {it.Count} 件: {it.FirstOrDefault()?.Display} {it.FirstOrDefault()?.Genre}");
    if (it.Count > 0)
    {
        await ITunes.FillDetailsAsync(it[0], "JP", ct);
        Check(it[0].Tracks.Count > 0, $"iTunes 詳細 {it[0].Tracks.Count} 曲");
        // 日本のストアでもジャンルは英語表記 (「アニメ」「ロック」→ Anime / Rock)
        var anime = await ITunes.SearchAsync("鬼滅の刃", "無限列車編 オリジナルサウンドトラック", "JP", ct);
        Check(anime.Count > 0 && anime.All(a => GenreNames.IsAlphabetic(a.Genre)), "iTunes (JP) のジャンルは英語: " + string.Join(", ", anime.Take(5).Select(a => a.Genre).Distinct()));
        if (anime.Count > 0)
        {
            await ITunes.FillDetailsAsync(anime[0], "JP", ct);
            Check(GenreNames.IsAlphabetic(anime[0].Genre) && anime[0].Genre != "", $"詳細取得後も英語: {anime[0].Title} [{anime[0].Genre}]");
        }
        var img = await Http.GetBytesAsync(it[0].ArtworkUrl!, ct);
        var ai = Artwork.Inspect(img);
        Check(ai.Decodable, "iTunes アートワーク取得 " + ai.Summary + (ai.IsProgressive ? " progressive" : ""));
    }
    var arts = await CoverArt.SearchAsync("宇多田ヒカル", "First Love", "JP", ct);
    Check(arts.Count > 0, $"アートワーク候補 {arts.Count} 件");

    // --- 一括取得の自動照合 ---
    // 実在アルバムの曲目・長さを「手元の曲」に見立て、タグが少し雑でも正しく選べるか
    if (it.Count > 0 && it.FirstOrDefault(c => c.Title.Contains("Remastered")) is { } remaster)
    {
        if (!remaster.Detailed) await ITunes.FillDetailsAsync(remaster, "JP", ct);
        var local = remaster.Tracks.Select(t => new LocalTrack(new TrackTags { [TagField.Title] = t.Title.ToLowerInvariant(), [TagField.Album] = "first love", [TagField.Artist] = "宇多田ヒカル" },
            t.Length + TimeSpan.FromMilliseconds(400), $"{t.Number:00} {t.Title}")).ToList();
        var best = await AutoMatch.FindBestAsync(new AlbumQuery(local, "宇多田ヒカル", "first love"), AutoSource.Auto, "JP", 70, true, null, ct);
        Check(best != null && best.Score >= 70 && best.Tracks.Count == local.Count, $"自動照合 (タグあり): {best?.Title} {best?.Score}% {best?.Tracks.Count} 曲");
        // アルバムの一部 (5 曲) だけ持っている場合も、曲数の近い EP ではなく正しい盤を選べるか
        var partial = local.Where((_, i) => i % 2 == 0).Take(5).ToList();
        var best3 = await AutoMatch.FindBestAsync(new AlbumQuery(partial, "宇多田ヒカル", "First Love"), AutoSource.Auto, "JP", 70, true, null, ct);
        var pmap = best3 == null ? [] : Matcher.Map(partial, best3);
        Check(best3 != null && best3.Score >= 70 && best3.Tracks.Count == 11 && pmap.All(m => m >= 0) &&
              partial.Select((p, i) => TuneShelf.Core.Online.Matcher.TitleSimilarity(p.Tags[TagField.Title], best3.Tracks[pmap[i]].Title)).All(s => s > 0.9),
              $"自動照合 (一部の曲だけ): {best3?.Title} {best3?.Score}% → 曲名で正しく対応");
        var untaggedLocal =remaster.Tracks.Select(t => new LocalTrack(new TrackTags(), t.Length, $"Track{t.Number:00}")).ToList();
        var best2 = await AutoMatch.FindBestAsync(new AlbumQuery(untaggedLocal, "", ""), AutoSource.Auto, "JP", 70, true, null, ct);
        Console.WriteLine($"     自動照合 (タグなし・長さのみ): {best2?.Title} / {best2?.Artist} {best2?.Score}% ({best2?.Source})");
    }
}

Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
return fails == 0 ? 0 : 1;
