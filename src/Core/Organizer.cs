using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TuneShelf.Core;

public enum OrganizeMode { Move, Copy }

public sealed class OrganizeOptions
{
    /// <summary>整頓先のルートフォルダ。</summary>
    public required string DestinationRoot { get; set; }
    /// <summary>フォルダとファイル名の書式 (拡張子は自動で付く)。</summary>
    public string Template { get; set; } = OrganizeTemplates.Default;
    public OrganizeMode Mode { get; set; } = OrganizeMode.Move;
    /// <summary>アルバムフォルダ内の画像・cue・log なども一緒に移す。</summary>
    public bool MoveCompanionFiles { get; set; } = true;
    /// <summary>移動後に空になったフォルダを削除する。</summary>
    public bool RemoveEmptyFolders { get; set; } = true;
    /// <summary>コンピレーションは「Various Artists」(アルバムアーティスト) 配下にまとめる。</summary>
    public string VariousArtistsName { get; set; } = "Various Artists";
    /// <summary>読み込んだ元フォルダ。空フォルダ削除はここより上には遡らない。</summary>
    public string? SourceRoot { get; set; }
    /// <summary>フォルダ名ではアーティストの「ft. 〇〇」「feat. 〇〇」以降を外す。</summary>
    public bool FolderMainArtist { get; set; } = true;
    /// <summary>アーティスト・アルバムが無い曲は動かさない (ファイル名だけ付け直すときは曲名があれば十分なので false)。</summary>
    public bool RequireArtistOrAlbum { get; set; } = true;
    /// <summary>ジャンルの表記ゆれ (Hip Hop / Hip-Hop など) をまとめる対応。null なら Plan で対象の曲から作る。</summary>
    public IReadOnlyDictionary<string, string>? GenreSpellings { get; set; }
}

public static class OrganizeTemplates
{
    /// <summary>親ジャンル\サブジャンル\アーティスト\アルバム\01 曲名 (既定。DB から取得した後の自動仕訳もこの形)。
    /// 例: Metal\Death Metal\…、Rock\AOR\…、Pops\J-Pop\…、Latin\Afro-Cuban\…</summary>
    public const string GenreTree = @"{GenreParent}\{SubGenre}\{AlbumArtist}\{Album}\[{Disc}-]{Track:00} {Title}";
    /// <summary>ジャンル\アーティスト\アルバム\01 曲名 (ジャンルを 1 段だけ。v0.3 の既定)。</summary>
    public const string GenreArtistAlbum = @"{Genre}\{AlbumArtist}\{Album}\[{Disc}-]{Track:00} {Title}";
    public const string ArtistAlbumYear = @"{AlbumArtist}\{Album}[ ({Year})]\[{Disc}-]{Track:00} {Title}";
    public const string Default = GenreTree;
    public static readonly (string Name, string Template)[] Presets =
    [
        ("親ジャンル\\サブジャンル\\アーティスト\\アルバム\\01 曲名", GenreTree),
        ("ジャンル\\アーティスト\\アルバム\\01 曲名", GenreArtistAlbum),
        ("アーティスト\\アルバム (年)\\01 曲名", ArtistAlbumYear),
        ("アーティスト\\年 - アルバム\\01 曲名", @"{AlbumArtist}\[{Year} - ]{Album}\[{Disc}-]{Track:00} {Title}"),
        ("ジャンル\\アーティスト - アルバム\\01 アーティスト - 曲名", @"{Genre}\{AlbumArtist} - {Album}\[{Disc}-]{Track:00} {Artist} - {Title}"),
        ("アルバム\\01 曲名 (アーティストなし)", @"{Album}\[{Disc}-]{Track:00} {Title}"),
    ];

    public const string Help =
        "{Title} 曲名  {Artist} アーティスト  {AlbumArtist} アルバムアーティスト (空ならアーティスト、コンピは Various Artists。フォルダ名では「ft. 〇〇」以降を除く)\n" +
        "{GenreParent} 親ジャンル (Death Metal→Metal, AOR→Rock, J-Pop→Pops)  {SubGenre} サブジャンル (タグのジャンル)\n" +
        "{Album} アルバム  {Genre} ジャンル  {Year} 年  {Track} / {Track:00} トラック番号  {Disc} ディスク番号 (2枚組以上のときだけ)\n" +
        "{Composer} 作曲者  {Ext} 拡張子 (通常は自動)  \\ フォルダの区切り  [ ... ] 中の項目が空なら [ ] ごと省略";
}

public enum PlanStatus { Move, Unchanged, Renamed, Conflict, Error }

public sealed class PlanItem
{
    public required string Source { get; init; }
    public string Target { get; set; } = "";
    public bool IsCompanion { get; init; }
    public PlanStatus Status { get; set; }
    public string Note { get; set; } = "";
    public bool Done { get; set; }
}

public static class Organizer
{
    private static readonly HashSet<string> CompanionExt = new(StringComparer.OrdinalIgnoreCase)
    { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".cue", ".log", ".m3u", ".m3u8", ".txt", ".nfo", ".pdf", ".accurip", ".md5", ".sfv", ".ffp" };
    private static readonly HashSet<string> JunkNames = new(StringComparer.OrdinalIgnoreCase)
    { "Thumbs.db", "desktop.ini", ".DS_Store", "AlbumArtSmall.jpg", "ehthumbs.db" };

    /// <summary>書式から相対パス (拡張子付き) を作る。</summary>
    public static string Render(string template, TrackTags t, string ext, OrganizeOptions o, string? originalName = null)
    {
        // フォルダ部分 (最後の \ より前) とファイル名部分を分けて展開する。
        // フォルダではアーティストの「ft. 〇〇」以降を外し、メインのアーティストのフォルダにまとめる
        var tpl = template.Replace('/', '\\');
        var cut = LastSeparatorOutsideBrackets(tpl);
        var text = cut < 0
            ? RenderPart(tpl, false)
            : RenderPart(tpl[..cut], o.FolderMainArtist) + "\\" + RenderPart(tpl[(cut + 1)..], false);

        var parts = text.Split('\\').Select(p => CleanComponent(p)).Where(p => p != "").ToList();
        if (parts.Count == 0) parts.Add("無題");
        parts[^1] = Truncate(parts[^1], 150) + ext.ToLowerInvariant();
        for (var k = 0; k < parts.Count - 1; k++) parts[k] = Truncate(parts[k], 100);
        return string.Join('\\', parts);

        string RenderPart(string part, bool folder)
        {
            string V(string name, string? fmt) => Value(name, fmt, folder);
            return Expand2(part, V);
        }

        string Value(string name, string? fmt, bool folder)
        {
            switch (name.ToLowerInvariant())
            {
                case "title": return t[TagField.Title];
                case "artist": return folder ? TagTools.MainArtist(t[TagField.Artist]) : t[TagField.Artist];
                case "albumartist":
                    var aa = t[TagField.AlbumArtist] != "" ? t[TagField.AlbumArtist]
                        : t[TagField.Compilation] == "1" ? o.VariousArtistsName : t[TagField.Artist];
                    return folder ? TagTools.MainArtist(aa) : aa;
                case "album": return t[TagField.Album];
                case "genre": return folder ? GenreTaxonomy.Canonical(t[TagField.Genre], o.GenreSpellings) : t[TagField.Genre];
                case "genreparent" or "parentgenre": return GenreTaxonomy.ParentOf(t[TagField.Genre]);
                case "subgenre": return GenreTaxonomy.SubOf(t[TagField.Genre], o.GenreSpellings);
                case "year": return t[TagField.Year];
                case "composer": return t[TagField.Composer];
                case "ext": return ext.TrimStart('.');
                case "track":
                    var n = t.Number(TagField.Track);
                    if (n == 0) return "";
                    if (fmt == null && t.Number(TagField.TrackCount) >= 100) fmt = "000";
                    return fmt != null ? n.ToString(fmt) : n.ToString();
                case "disc":
                    var d = t.Number(TagField.Disc); var dc = t.Number(TagField.DiscCount);
                    if (d == 0 || (dc <= 1 && d <= 1)) return "";
                    return fmt != null ? d.ToString(fmt) : d.ToString();
                default: return "";
            }
        }
        string Fallback(string name) => name.ToLowerInvariant() switch
        {
            "artist" or "albumartist" => "不明なアーティスト",
            "album" => "不明なアルバム",
            "genre" => "Other",
            "title" => Sanitize(originalName ?? "無題"), // 曲名が無ければ元のファイル名
            _ => "",
        };

        string Expand2(string template, Func<string, string?, string> V)
        {
            string Expand(string s, bool optional, out bool anyEmpty)
            {
                var empty = false;
                var r = TokenRx.Replace(s, m =>
                {
                    var v = Sanitize(V(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : null));
                    if (v == "") { empty = true; if (!optional) v = Fallback(m.Groups[1].Value); }
                    return v;
                });
                anyEmpty = empty;
                return r;
            }

            // [ ... ] の任意区間を先に処理
            var sb = new StringBuilder();
            var i = 0;
            while (i < template.Length)
            {
                if (template[i] == '[')
                {
                    var close = template.IndexOf(']', i + 1);
                    if (close > i)
                    {
                        var inner = Expand(template[(i + 1)..close], true, out var anyEmpty);
                        if (!anyEmpty) sb.Append(inner);
                        i = close + 1;
                        continue;
                    }
                }
                var next = template.IndexOf('[', i);
                if (next < 0) next = template.Length;
                sb.Append(Expand(template[i..next], false, out _));
                i = next;
            }
            return sb.ToString();
        }
    }

    private static readonly Regex TokenRx = new(@"\{(\w+)(?::([0#]+))?\}", RegexOptions.Compiled);

    /// <summary>[ ] の外にある最後の \ の位置 (フォルダとファイル名の境目)。</summary>
    private static int LastSeparatorOutsideBrackets(string tpl)
    {
        var depth = 0; var last = -1;
        for (var i = 0; i < tpl.Length; i++)
        {
            if (tpl[i] == '[') depth++;
            else if (tpl[i] == ']' && depth > 0) depth--;
            else if (tpl[i] == '\\' && depth == 0) last = i;
        }
        return last;
    }

    /// <summary>ファイル名に使えない文字を見た目の近い全角文字に置き換える。</summary>
    public static string Sanitize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            sb.Append(c switch
            {
                '\\' => '＼', '/' => '／', ':' => '：', '*' => '＊', '?' => '？', '"' => '”', '<' => '＜', '>' => '＞', '|' => '｜',
                _ when char.IsControl(c) => ' ',
                _ => c,
            });
        }
        return sb.ToString();
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    private static string CleanComponent(string p)
    {
        p = Regex.Replace(p, @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (Reserved.Contains(p)) p = "_" + p;
        return p;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd('.', ' ');

    /// <summary>整頓計画を作る (まだ何も動かさない)。</summary>
    public static List<PlanItem> Plan(IEnumerable<(string Path, TrackTags Tags)> tracks, OrganizeOptions o)
    {
        var items = new List<PlanItem>();
        var root = Path.GetFullPath(o.DestinationRoot);
        var taken = new Dictionary<string, PlanItem>(StringComparer.OrdinalIgnoreCase);
        var list = tracks.ToList();
        o.GenreSpellings ??= GenreTaxonomy.BuildSpellings(list.Select(x => x.Tags[TagField.Genre]));

        // 1 枚のアルバムが曲ごとに違うジャンルだと別々のフォルダに分かれてしまうので、フォルダ分けにはアルバム内で多いジャンルを使う
        string AlbumGroup(TrackTags t) => t[TagField.Album] == "" ? "" :
            TextUtil.Key(t[TagField.Album]) + "|" + TextUtil.Key(TagTools.MainArtist(t[TagField.AlbumArtist] != "" ? t[TagField.AlbumArtist] : t[TagField.Artist]));
        var albumGenre = list.Where(x => AlbumGroup(x.Tags) != "")
            .GroupBy(x => AlbumGroup(x.Tags))
            .ToDictionary(g => g.Key, g => g.Select(x => GenreTaxonomy.Canonical(x.Tags[TagField.Genre], o.GenreSpellings)).Where(x => x != "")
                .GroupBy(x => x).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key).FirstOrDefault() ?? "");
        list = list.Select(x =>
        {
            var k = AlbumGroup(x.Tags);
            if (k == "" || albumGenre[k] == "" || GenreTaxonomy.Canonical(x.Tags[TagField.Genre], o.GenreSpellings) == albumGenre[k]) return x;
            var t = x.Tags.Clone(); t[TagField.Genre] = albumGenre[k];
            return (x.Path, t);
        }).ToList();

        foreach (var (path, tags) in list)
        {
            var item = new PlanItem { Source = path };
            if (o.RequireArtistOrAlbum && tags[TagField.Album] == "" && tags[TagField.Artist] == "" && tags[TagField.AlbumArtist] == "")
            {
                // 何の曲か分からないものは動かさない (先にタグを付けてもらう)
                item.Target = path; item.Status = PlanStatus.Conflict; item.Note = "アーティスト・アルバムが無いため移動しません";
                items.Add(item); continue;
            }
            try
            {
                var rel = Render(o.Template, tags, Path.GetExtension(path), o, Path.GetFileNameWithoutExtension(path));
                item.Target = Path.Combine(root, rel);
            }
            catch (Exception ex) { item.Status = PlanStatus.Error; item.Note = ex.Message; items.Add(item); continue; }
            items.Add(item);
        }

        // 衝突の解決
        var sources = new HashSet<string>(list.Select(x => Path.GetFullPath(x.Path)), StringComparer.OrdinalIgnoreCase);
        // 先に「今の場所のままのファイル」を確定させる。処理順によって、残るファイルの上に別のファイルを移そうとしないように
        foreach (var it in items.Where(i => i.Status is not (PlanStatus.Error or PlanStatus.Conflict)))
            if (string.Equals(Path.GetFullPath(it.Source), it.Target, StringComparison.Ordinal))
            {
                it.Status = PlanStatus.Unchanged; taken[it.Target] = it;
            }
        // 今回動かないファイル (そのまま・スキップ・エラー) の場所は空かない
        var staying = new HashSet<string>(items.Where(i => o.Mode != OrganizeMode.Move || i.Status is PlanStatus.Unchanged or PlanStatus.Error or PlanStatus.Conflict)
            .Select(i => Path.GetFullPath(i.Source)), StringComparer.OrdinalIgnoreCase);
        foreach (var it in items.Where(i => i.Status is not (PlanStatus.Error or PlanStatus.Conflict or PlanStatus.Unchanged)))
        {
            var src = Path.GetFullPath(it.Source);
            var target = it.Target;
            var n = 2;
            // 既存ファイル (今回よそへ動かすもの以外) や計画内の重複を避ける。大文字小文字だけの違いは同一扱い
            while (!string.Equals(target, src, StringComparison.OrdinalIgnoreCase) &&
                   ((taken.TryGetValue(target, out var other) && other != it) ||
                    (File.Exists(target) && (!sources.Contains(target) || staying.Contains(target)))))
            {
                target = Path.Combine(Path.GetDirectoryName(it.Target)!, $"{Path.GetFileNameWithoutExtension(it.Target)} ({n++}){Path.GetExtension(it.Target)}");
            }
            if (string.Equals(target, src, StringComparison.Ordinal))
            {
                // 番号付きの名前が今の名前と同じ (例: 「01 曲名 (2).mp3」がすでにその名前) なら動かさない
                it.Status = PlanStatus.Unchanged; it.Target = target;
                it.Note = "同名の曲がすでにあるため、今の名前のまま残します (重複の可能性)";
                taken[target] = it; continue;
            }
            if (target != it.Target) { it.Status = PlanStatus.Renamed; it.Note = "同名ファイルがあるため番号を付けます (重複の可能性)"; it.Target = target; }
            else it.Status = PlanStatus.Move;
            if (string.Equals(Path.GetFullPath(it.Source), target, StringComparison.OrdinalIgnoreCase) && it.Status == PlanStatus.Move)
                it.Note = "大文字・小文字のみ変更";
            taken[target] = it;
        }

        // 付属ファイル: 元フォルダの音源がすべて同じ移動先フォルダへ行く場合のみ一緒に移す
        if (o.MoveCompanionFiles)
        {
            var moving = new HashSet<string>(items.Where(i => i.Status is not (PlanStatus.Error or PlanStatus.Conflict)).Select(i => Path.GetFullPath(i.Source)), StringComparer.OrdinalIgnoreCase);
            foreach (var g in items.Where(i => i.Status is not (PlanStatus.Error or PlanStatus.Conflict)).GroupBy(i => Path.GetDirectoryName(Path.GetFullPath(i.Source))!, StringComparer.OrdinalIgnoreCase))
            {
                var dests = g.Select(i => Path.GetDirectoryName(i.Target)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (dests.Count != 1) continue;
                var srcDir = g.Key; var dstDir = dests[0];
                if (string.Equals(srcDir, dstDir, StringComparison.OrdinalIgnoreCase)) continue;
                // 元フォルダに、今回対象外の音源が残るなら付属ファイルは動かさない
                string[] files;
                try { files = Directory.GetFiles(srcDir); } catch { continue; }
                if (files.Any(f => TagIO.IsAudio(f) && !moving.Contains(Path.GetFullPath(f)))) continue;
                foreach (var f in files.Where(f => CompanionExt.Contains(Path.GetExtension(f)) && !JunkNames.Contains(Path.GetFileName(f))))
                {
                    var t = Path.Combine(dstDir, Path.GetFileName(f));
                    var ci = new PlanItem { Source = f, Target = t, IsCompanion = true, Status = PlanStatus.Move, Note = "付属ファイル" };
                    if (File.Exists(t) || taken.ContainsKey(t)) { ci.Status = PlanStatus.Conflict; ci.Note = "移動先に同名の付属ファイルがあるため残します"; }
                    else taken[t] = ci;
                    items.Add(ci);
                }
            }
        }
        return items;
    }

    public sealed record ExecuteResult(int Done, int Failed, string? JournalPath, List<string> Errors);

    /// <summary>計画を実行する。移動はジャーナルに記録して後で元に戻せる。</summary>
    public static ExecuteResult Execute(List<PlanItem> plan, OrganizeOptions o, string journalDir, IProgress<(int Done, int Total, string Current)>? progress, CancellationToken ct)
    {
        var work = plan.Where(p => p.Status is PlanStatus.Move or PlanStatus.Renamed).ToList();
        var journal = new List<JournalEntry>();
        var errors = new List<string>();
        int done = 0, failed = 0;
        var sourceDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 移動先が「これからよそへ動く別の曲」の今の場所なら、いったん一時名へ逃がして後で移す (入れ替わりにも対応)
        var pendingSources = new HashSet<string>(work.Select(w => Path.GetFullPath(w.Source)), StringComparer.OrdinalIgnoreCase);
        var parked = new Dictionary<PlanItem, string>();
        var deferred = new List<PlanItem>();
        var queue = new List<PlanItem>(work);
        for (var pass = 0; pass < 2 && queue.Count > 0; pass++, queue = deferred, deferred = [])
        for (var i = 0; i < queue.Count; i++)
        {
            if (ct.IsCancellationRequested) break;
            var it = queue[i];
            progress?.Report((done + failed, work.Count, it.Source));
            if (pass == 0 && o.Mode == OrganizeMode.Move && !string.Equals(it.Source, it.Target, StringComparison.OrdinalIgnoreCase) &&
                pendingSources.Contains(Path.GetFullPath(it.Target)) && File.Exists(it.Target))
            {
                try
                {
                    var tmp = it.Source + ".tsmove";
                    File.Move(it.Source, tmp);
                    parked[it] = tmp;
                    deferred.Add(it);
                }
                catch (Exception ex) { failed++; it.Status = PlanStatus.Error; it.Note = ex.Message; errors.Add($"{it.Source}: {ex.Message}"); }
                continue;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(it.Target)!);
                if (o.Mode == OrganizeMode.Move && parked.TryGetValue(it, out var from))
                {
                    try { File.Move(from, it.Target, overwrite: false); }
                    catch { try { File.Move(from, it.Source); } catch { } throw; }
                    sourceDirs.Add(Path.GetDirectoryName(it.Source)!);
                }
                else if (o.Mode == OrganizeMode.Move)
                {
                    if (string.Equals(it.Source, it.Target, StringComparison.OrdinalIgnoreCase))
                    {
                        // 大文字小文字だけの変更は一時名を経由
                        var tmp = it.Target + ".tsmove";
                        File.Move(it.Source, tmp);
                        File.Move(tmp, it.Target);
                    }
                    else File.Move(it.Source, it.Target, overwrite: false);
                    sourceDirs.Add(Path.GetDirectoryName(it.Source)!);
                }
                else File.Copy(it.Source, it.Target, overwrite: false);
                journal.Add(new JournalEntry(it.Source, it.Target));
                it.Done = true; done++;
            }
            catch (Exception ex)
            {
                failed++; it.Status = PlanStatus.Error; it.Note = ex.Message;
                errors.Add($"{it.Source}: {ex.Message}");
            }
        }
        progress?.Report((work.Count, work.Count, ""));

        if (o.Mode == OrganizeMode.Move && o.RemoveEmptyFolders)
            foreach (var d in sourceDirs.OrderByDescending(d => d.Length)) RemoveEmptyUp(d, o.SourceRoot ?? o.DestinationRoot);

        string? jp = null;
        if (journal.Count > 0)
        {
            Directory.CreateDirectory(journalDir);
            jp = Path.Combine(journalDir, $"organize-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            for (var k = 2; File.Exists(jp); k++) jp = Path.Combine(journalDir, $"organize-{DateTime.Now:yyyyMMdd-HHmmss}-{k}.json");
            File.WriteAllText(jp, JsonSerializer.Serialize(new Journal(o.Mode, DateTime.Now, journal, o.DestinationRoot), new JsonSerializerOptions { WriteIndented = true }));
        }
        return new ExecuteResult(done, failed, jp, errors);
    }

    public sealed record JournalEntry(string From, string To);
    public sealed record Journal(OrganizeMode Mode, DateTime When, List<JournalEntry> Entries, string? DestinationRoot = null);

    /// <summary>直前の整頓を元に戻す (移動のみ。コピーはコピーしたファイルを消すかユーザーに任せる)。</summary>
    public static ExecuteResult Undo(string journalPath)
    {
        var j = JsonSerializer.Deserialize<Journal>(File.ReadAllText(journalPath)) ?? throw new InvalidDataException("記録ファイルが読めません");
        int done = 0, failed = 0; var errors = new List<string>();
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 元の場所が「戻すほかのファイル」の今の場所なら (入れ替わり)、いったん一時名へ逃がして後で戻す
        var pendingTo = new HashSet<string>(j.Entries.Select(e => Path.GetFullPath(e.To)), StringComparer.OrdinalIgnoreCase);
        var parked = new List<(JournalEntry E, string Tmp)>();
        foreach (var e in Enumerable.Reverse(j.Entries))
        {
            try
            {
                if (!File.Exists(e.To)) throw new FileNotFoundException("整頓後のファイルが見つかりません");
                if (j.Mode == OrganizeMode.Move)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(e.From)!);
                    var sameName = string.Equals(e.From, e.To, StringComparison.OrdinalIgnoreCase);
                    if (!sameName && File.Exists(e.From) && pendingTo.Contains(Path.GetFullPath(e.From)))
                    {
                        var tmp = e.To + ".tsundo";
                        File.Move(e.To, tmp);
                        pendingTo.Remove(Path.GetFullPath(e.To));
                        parked.Add((e, tmp));
                        continue;
                    }
                    if (File.Exists(e.From) && !sameName) throw new IOException("元の場所に同名ファイルがあります");
                    if (sameName) { var tmp = e.To + ".tsundo"; File.Move(e.To, tmp); File.Move(tmp, e.From); } // 大文字小文字だけの違い
                    else File.Move(e.To, e.From);
                    pendingTo.Remove(Path.GetFullPath(e.To));
                }
                else File.Delete(e.To);
                touched.Add(Path.GetDirectoryName(e.To)!);
                done++;
            }
            catch (Exception ex) { failed++; errors.Add($"{e.To}: {ex.Message}"); }
        }
        foreach (var (e, tmp) in parked)
        {
            try
            {
                if (File.Exists(e.From)) throw new IOException("元の場所に同名ファイルがあります");
                File.Move(tmp, e.From);
                touched.Add(Path.GetDirectoryName(e.To)!);
                done++;
            }
            catch (Exception ex) { try { File.Move(tmp, e.To); } catch { } failed++; errors.Add($"{e.To}: {ex.Message}"); }
        }
        foreach (var d in touched.OrderByDescending(d => d.Length)) RemoveEmptyUp(d, j.DestinationRoot);
        if (failed == 0) File.Move(journalPath, journalPath + ".undone", true);
        return new ExecuteResult(done, failed, null, errors);
    }

    /// <summary>整頓後も残っている、音源が 1 つも無くなったフォルダ (画像やテキストなどが残っているもの)。</summary>
    public static List<string> LeftoverFolders(IEnumerable<string> sourceDirs)
    {
        var result = new List<string>();
        foreach (var d in sourceDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                if (!TagIO.EnumerateAudio(d).Any()) result.Add(d);
            }
            catch { }
        }
        return result;
    }

    /// <summary>親ジャンルに分けられないもの (タグの無い曲・読めない曲・音源以外のファイル) を種類別のフォルダ (Zip・Jpg・Mp3 …) にまとめる場所。</summary>
    public const string UnsortedFolder = "_未整理";

    /// <summary>Windows Media Player などが自動で作る隠しファイル (消してよいもの)。</summary>
    private static bool IsJunk(FileSystemInfo e) =>
        e is FileInfo && (JunkNames.Contains(e.Name) ||
        (e.Attributes.HasFlag(FileAttributes.Hidden) && e.Attributes.HasFlag(FileAttributes.System) &&
         (e.Name.StartsWith("AlbumArt", StringComparison.OrdinalIgnoreCase) || e.Name.Equals("Folder.jpg", StringComparison.OrdinalIgnoreCase))));

    private static bool IsSpecialDir(DirectoryInfo d) =>
        d.Attributes.HasFlag(FileAttributes.Hidden) && d.Attributes.HasFlag(FileAttributes.System) || d.Name.StartsWith('$') ||
        d.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase);

    /// <summary>種類別にまとめる計画。</summary>
    public sealed record GatherPlan(List<PlanItem> Items, List<string> Folders, int UntaggedAudio)
    {
        /// <summary>まとめ先のフォルダ名 (Zip / Jpg / Mp3 …) ごとのファイル数。</summary>
        public List<(string Folder, int Count)> ByType => Items.GroupBy(i => Path.GetFileName(Path.GetDirectoryName(i.Target)!))
            .Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key).ToList();
    }

    /// <summary>
    /// ドラッグ＆ドロップで渡すパス。フォルダの中の曲がすべて含まれていればフォルダごと (cover.jpg などの付属ファイルも一緒に)、
    /// ほかの曲も入っているフォルダなら曲のファイルだけ。stopAt (登録フォルダ・ドライブ) 自体はフォルダとしては渡さない。
    /// </summary>
    public static List<string> PathsForDrag(IEnumerable<string> files, IEnumerable<string>? stopAt = null)
    {
        var roots = new HashSet<string>((stopAt ?? []).Select(r => Path.GetFullPath(r).TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
        var set = new HashSet<string>(files.Where(File.Exists).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var g in set.GroupBy(f => Path.GetDirectoryName(f)!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var dir = g.Key;
            bool whole;
            try
            {
                whole = !roots.Contains(dir.TrimEnd('\\')) && Path.GetPathRoot(dir)?.TrimEnd('\\') != dir.TrimEnd('\\') &&
                        Directory.EnumerateFiles(dir).Where(TagIO.IsAudio).All(set.Contains) &&
                        !TagIO.EnumerateAudio(dir).Any(a => !set.Contains(a)); // サブフォルダにほかの曲が無い
            }
            catch { whole = false; }
            if (whole) result.Add(dir);
            else result.AddRange(g.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        }
        return result;
    }

    /// <summary>ファイル名の付け直し (フォルダはそのまま) の書式。</summary>
    public static readonly (string Name, string Template)[] RenamePresets =
    [
        ("01 曲名", "[{Disc}-][{Track:00} ]{Title}"),
        ("01 アーティスト - 曲名", "[{Disc}-][{Track:00} ][{Artist} - ]{Title}"),
        ("アーティスト - 曲名", "[{Artist} - ]{Title}"),
        ("曲名", "{Title}"),
    ];

    /// <summary>
    /// タグからファイル名を付け直す計画 (フォルダは動かさない)。同じ名前になる曲には (2) などの番号を付け、
    /// 入れ替わり (A の名前を B に、B の名前を A に) にも対応する。曲名の無い曲は変えない。
    /// 実行は <see cref="Execute"/>。整頓の記録に残るので元に戻せる。
    /// </summary>
    public static List<PlanItem> PlanRename(IEnumerable<(string Path, TrackTags Tags)> tracks, string fileTemplate)
    {
        var all = new List<PlanItem>();
        foreach (var g in tracks.GroupBy(t => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(t.Path))!, StringComparer.OrdinalIgnoreCase))
        {
            var withTitle = g.Where(t => t.Tags[TagField.Title] != "").ToList();
            foreach (var t in g.Where(t => t.Tags[TagField.Title] == ""))
                all.Add(new PlanItem { Source = t.Path, Target = t.Path, Status = PlanStatus.Conflict, Note = "曲名が無いため変えません" });
            if (withTitle.Count == 0) continue;
            var o = new OrganizeOptions
            {
                DestinationRoot = g.Key, SourceRoot = g.Key, Template = fileTemplate, Mode = OrganizeMode.Move,
                MoveCompanionFiles = false, RemoveEmptyFolders = false, RequireArtistOrAlbum = false, FolderMainArtist = false,
            };
            all.AddRange(Plan(withTitle, o));
        }
        return all;
    }

    /// <summary>GatherPlan.Folders の中で「ライブラリ直下のファイル」を表す名前。</summary>
    public const string RootFilesLabel = "(ライブラリ直下のファイル)";

    /// <summary>拡張子ごとのまとめ先フォルダの名前 (.zip → Zip、.jpeg → Jpg、拡張子なし → 拡張子なし)。</summary>
    public static string TypeFolderName(string path)
    {
        var e = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        e = e switch { "jpeg" or "jpe" => "jpg", "tif" => "tiff", "htm" => "html", "aif" => "aiff", "" => "", _ => e };
        if (e == "" || e.Any(c => !char.IsLetterOrDigit(c))) return "拡張子なし";
        return char.ToUpperInvariant(e[0]) + e[1..];
    }

    /// <summary>
    /// 仕訳しきれずに残ったファイルを、ファイルの種類 (拡張子) ごとに「_未整理\Zip」「_未整理\Jpg」「_未整理\Mp3」… へまとめる計画。
    /// ・音源以外 (Zip・Jpg・テキストなど) だけが残ったフォルダ: 中のファイルを種類別のフォルダへ移し、元のフォルダは空になって削除される
    /// ・untaggedAudio に入っている曲 (タグが無い・読めない曲): どこにあっても、拡張子のフォルダ (Mp3・Wav …) へ移す
    /// ・タグのある曲が入っているフォルダと、アルバムの中の「Scans」のように曲と同じ階層にある付属フォルダ・cover.jpg などはそのまま
    /// ・すでに「_未整理」の中で種類別のフォルダに入っているものはそのまま。以前に元の構成のまままとめたもの (「_未整理\Downloads\…」) も種類別に直す
    /// ファイル名は、元の場所が分かるように「アーティスト - アルバム - cover.jpg」のように元のフォルダ名を前に付ける。
    /// 整頓の記録に残るので元に戻せる。
    /// </summary>
    /// <param name="untaggedAudio">種類別にまとめる曲 (タグが無い・読めない曲) のフルパス。null または含まれない曲は「タグのある曲」として扱い、動かさない。</param>
    /// <param name="includeLeftoverFolders">音源以外だけが残ったフォルダもまとめる。</param>
    /// <param name="includeRootFiles">
    /// ライブラリ直下 (ルート) に置かれたファイルもまとめる: 音源以外 (Zip・Jpg など) はすべて、曲は untaggedAudio に入っているもの (タグの無い曲) だけ。
    /// タグのある曲は親ジャンルへの仕訳で動かすのでここでは動かさない。隠し・システムファイル (desktop.ini など) は除く。
    /// </param>
    public static GatherPlan PlanGatherByType(string root, ICollection<string>? untaggedAudio, bool includeLeftoverFolders = true, bool includeRootFiles = true)
    {
        var rootDir = Path.GetFullPath(root).TrimEnd('\\');
        if (rootDir.EndsWith(':')) rootDir += "\\"; // R:\ のようなドライブ直下
        var rootPrefix = rootDir.TrimEnd('\\') + "\\";
        var dest = Path.Combine(rootDir, UnsortedFolder);
        var untagged = new HashSet<string>(untaggedAudio ?? [], StringComparer.OrdinalIgnoreCase);
        var items = new List<PlanItem>();
        var folders = new List<string>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enumAll = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var untaggedCount = 0;

        // すでに「_未整理\<種類>」に入っているファイル
        bool InTypeFolder(string f)
        {
            var d = Path.GetDirectoryName(f)!;
            return string.Equals(Path.GetDirectoryName(d), dest, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(Path.GetFileName(d), TypeFolderName(f), StringComparison.OrdinalIgnoreCase);
        }

        // 元の場所が分かる名前: 直近 2 つのフォルダ名 + ファイル名 (「_未整理」は除く)
        string NameFor(string f)
        {
            var relDir = Path.GetRelativePath(rootDir, Path.GetDirectoryName(f)!);
            var parts = relDir == "." ? [] : relDir.Split('\\').Where(p => !p.Equals(UnsortedFolder, StringComparison.OrdinalIgnoreCase)).ToArray();
            var stem = string.Join(" - ", parts.TakeLast(2).Append(Path.GetFileNameWithoutExtension(f)));
            if (stem.Length > 150) stem = stem[..150].TrimEnd(' ', '.', '-');
            return stem + Path.GetExtension(f);
        }

        void Add(string f, string note)
        {
            if (!added.Add(f) || InTypeFolder(f)) return;
            var dir = Path.Combine(dest, TypeFolderName(f));
            var name = NameFor(f);
            var t = Path.Combine(dir, name);
            for (var n = 2; File.Exists(t) || !taken.Add(t); n++)
                t = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
            items.Add(new PlanItem { Source = f, Target = t, Status = PlanStatus.Move, Note = note });
        }

        // タグのある曲が入っているフォルダ (とその上のフォルダ)
        var audioDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tops = new DirectoryInfo(rootDir).EnumerateDirectories().Where(d => !IsSpecialDir(d)).ToList();
        foreach (var top in tops)
            foreach (var a in TagIO.EnumerateAudio(top.FullName))
            {
                if (untagged.Contains(a))
                {
                    if (!InTypeFolder(a)) { Add(a, "タグの無い曲を「" + UnsortedFolder + "\\" + TypeFolderName(a) + "」へ"); untaggedCount++; }
                    continue;
                }
                if (InTypeFolder(a)) continue;
                string? d = Path.GetDirectoryName(a)!;
                directDirs.Add(d);
                while (d != null && d.Length >= rootPrefix.Length && audioDirs.Add(d)) d = Path.GetDirectoryName(d);
            }

        if (includeLeftoverFolders)
        {
            void AddTree(DirectoryInfo dir)
            {
                var before = items.Count;
                foreach (var f in dir.EnumerateFiles("*", enumAll))
                {
                    if (IsJunk(f) || InTypeFolder(f.FullName)) continue; // 隠しファイルは空フォルダと一緒に消える
                    if (TagIO.IsAudio(f.FullName) && !untagged.Contains(f.FullName)) continue; // (念のため) タグのある曲は動かさない
                    Add(f.FullName, "音源以外だけが残ったフォルダを「" + UnsortedFolder + "\\" + TypeFolderName(f.FullName) + "」へ");
                }
                if (items.Count > before) folders.Add(Path.GetRelativePath(rootDir, dir.FullName));
            }
            void Walk(DirectoryInfo dir, bool isRoot)
            {
                DirectoryInfo[] subs;
                try { subs = dir.GetDirectories(); } catch { return; }
                foreach (var s in subs)
                {
                    if (IsSpecialDir(s)) continue;
                    // 「_未整理」の中は、種類別のフォルダ以外 (以前に元の構成のまままとめたもの) を見る
                    if (isRoot && s.FullName.Equals(dest, StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var u in s.GetDirectories())
                        {
                            if (IsSpecialDir(u)) continue;
                            if (audioDirs.Contains(u.FullName)) Walk(u, false);
                            else AddTree(u); // 種類別のフォルダは InTypeFolder で除かれる
                        }
                        continue;
                    }
                    if (audioDirs.Contains(s.FullName)) Walk(s, false);
                    else if (isRoot || !directDirs.Contains(dir.FullName)) AddTree(s); // 曲と同じ階層の付属フォルダ (Scans など) は残す
                }
            }
            Walk(new DirectoryInfo(rootDir), true);
        }

        if (includeRootFiles)
        {
            // ライブラリ直下 (ルート) に置かれたファイル
            var before = items.Count;
            foreach (var f in new DirectoryInfo(rootDir).EnumerateFiles())
            {
                if (IsJunk(f) || f.Attributes.HasFlag(FileAttributes.Hidden) || f.Attributes.HasFlag(FileAttributes.System)) continue;
                if (TagIO.IsAudio(f.FullName))
                {
                    if (!untagged.Contains(f.FullName)) continue; // タグのある曲は親ジャンルへの仕訳で動かす
                    Add(f.FullName, "ライブラリ直下のタグの無い曲を「" + UnsortedFolder + "\\" + TypeFolderName(f.FullName) + "」へ");
                    untaggedCount++;
                }
                else Add(f.FullName, "ライブラリ直下のファイルを「" + UnsortedFolder + "\\" + TypeFolderName(f.FullName) + "」へ");
            }
            if (items.Count > before) folders.Add(RootFilesLabel);
        }
        return new GatherPlan(items, folders, untaggedCount);
    }

    /// <summary>root の中の空フォルダ (自動で作られる隠しファイルだけのものも) をすべて消す。root 自体は消さない。</summary>
    public static int RemoveEmptyFolders(string root)
    {
        var removed = 0;
        bool Sweep(DirectoryInfo d)
        {
            var empty = true;
            FileSystemInfo[] entries;
            try { entries = d.GetFileSystemInfos(); } catch { return false; }
            foreach (var e in entries)
            {
                if (e is DirectoryInfo sub) { if (IsSpecialDir(sub) || !Sweep(sub)) empty = false; }
                else if (!IsJunk(e)) empty = false;
            }
            if (!empty || string.Equals(d.FullName.TrimEnd('\\'), Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                foreach (var e in d.GetFileSystemInfos()) { e.Attributes = FileAttributes.Normal; e.Delete(); }
                d.Delete(); removed++;
                return true;
            }
            catch { return false; }
        }
        var r = new DirectoryInfo(root);
        foreach (var top in r.EnumerateDirectories().ToList()) if (!IsSpecialDir(top)) Sweep(top);
        return removed;
    }

    /// <summary>2 回に分けて実行した整頓の記録を 1 つにまとめる (「元に戻す」で両方とも戻るように)。</summary>
    public static string? CombineJournals(string? first, string? second)
    {
        if (first == null) return second;
        if (second == null || first == second) return first;
        var a = JsonSerializer.Deserialize<Journal>(File.ReadAllText(first))!;
        var b = JsonSerializer.Deserialize<Journal>(File.ReadAllText(second))!;
        File.WriteAllText(first, JsonSerializer.Serialize(a with { Entries = [.. a.Entries, .. b.Entries] }, new JsonSerializerOptions { WriteIndented = true }));
        File.Delete(second);
        return first;
    }

    /// <summary>空 (またはゴミファイルだけ) のフォルダを上にたどって削除。stopAt (とその外側) は消さない。</summary>
    public static void RemoveEmptyUp(string dir, string? stopAt)
    {
        try
        {
            var d = new DirectoryInfo(dir);
            // stopAt の外側にあるフォルダは触らない
            if (stopAt != null && !d.FullName.StartsWith(Path.GetFullPath(stopAt).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return;
            while (d != null && d.Parent != null && d.Exists)
            {
                if (stopAt != null && string.Equals(d.FullName.TrimEnd('\\'), stopAt.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) break;
                var entries = d.GetFileSystemInfos();
                if (entries.Any(e => e is DirectoryInfo || !IsJunk(e))) break;
                foreach (var e in entries) { e.Attributes = FileAttributes.Normal; e.Delete(); }
                d.Delete();
                d = d.Parent;
            }
        }
        catch { }
    }
}
