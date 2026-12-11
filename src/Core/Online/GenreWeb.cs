using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace TuneShelf.Core.Online;

/// <summary>
/// ジャンルの親子関係をネット (Wikidata) の情報で決める。
/// Wikidata の音楽ジャンル (約 1.5 万件) の名前・別名と「上位クラス (P279)」のつながりをまとめて取得してファイルに持ち、
/// 各ジャンルからつながりをたどって、いちばん近い広いジャンル (electronic music / metal music / rock music ...) を親ジャンルにする。
/// 例: drum and bass → electronic dance music ⇒ Electronic。
/// 取得は 1 回数秒 (古くなったら更新)。アプリにも取得済みのデータを同梱しているので、ネットに繋がらなくても使える。
/// </summary>
public static class GenreWeb
{
    public sealed class Result
    {
        public string Parent { get; set; } = "";        // 決まらなければ ""
        public string Path { get; set; } = "";          // 根拠 (drum and bass → electronic dance music)
        public string Qid { get; set; } = "";
        /// <summary>popular music のような広すぎる項目でしか決まらなかった (内蔵の対応表を優先する)。</summary>
        public bool Weak { get; set; }
        public bool Found { get; set; }                 // Wikidata にそのジャンルがあった
    }

    public sealed class Node
    {
        public string L { get; set; } = "";             // 英語名
        public List<string> P { get; set; } = [];       // 上位クラス (P279)
    }

    public sealed class Graph
    {
        public int Version { get; set; } = 1;
        public DateTime Fetched { get; set; }
        public Dictionary<string, Node> Nodes { get; set; } = [];
        /// <summary>名前・別名のキー (表記ゆれをそろえたもの) → ジャンルの項目。</summary>
        public Dictionary<string, List<string>> Names { get; set; } = [];
    }

    /// <summary>Wikidata の項目 → TuneShelf の親ジャンル。同じ距離なら上にあるものを優先 (Metal は Rock より先)。</summary>
    private static readonly (string Qid, string Parent)[] Anchors =
    [
        ("Q12326776", GenreTaxonomy.Metal), ("Q38848", GenreTaxonomy.Metal),           // metal music / heavy metal music
        ("Q11401", GenreTaxonomy.HipHop),                                               // hip-hop
        ("Q17191592", GenreTaxonomy.Anime), ("Q608862", GenreTaxonomy.Anime),           // anime music / anime song
        ("Q18345375", GenreTaxonomy.Latin), ("Q20999562", GenreTaxonomy.Latin),         // Latin music
        ("Q8341", GenreTaxonomy.Jazz),                                                  // jazz
        ("Q9778", GenreTaxonomy.Electronic), ("Q851213", GenreTaxonomy.Electronic), ("Q193207", GenreTaxonomy.Electronic), // electronic / EDM / ambient
        ("Q45981", GenreTaxonomy.RnB), ("Q131272", GenreTaxonomy.RnB), ("Q164444", GenreTaxonomy.RnB), ("Q58339", GenreTaxonomy.RnB), // R&B / soul / funk / disco
        ("Q9794", GenreTaxonomy.Reggae),                                                // reggae
        ("Q9759", GenreTaxonomy.Blues),                                                 // blues
        ("Q83440", GenreTaxonomy.Country),                                              // country music
        ("Q9730", GenreTaxonomy.Classical), ("Q1344", GenreTaxonomy.Classical),         // classical music / opera
        ("Q217199", GenreTaxonomy.Soundtrack), ("Q107736421", GenreTaxonomy.Soundtrack), ("Q492264", GenreTaxonomy.Soundtrack), ("Q1062702", GenreTaxonomy.Soundtrack), // soundtrack / film score / video game music
        ("Q1065742", GenreTaxonomy.Religious), ("Q6452410", GenreTaxonomy.Religious), ("Q180268", GenreTaxonomy.Religious), // religious / Christian / gospel
        ("Q1443316", GenreTaxonomy.Holiday),                                            // Christmas music
        ("Q2389651", GenreTaxonomy.Kids),                                               // children's music
        ("Q1640319", GenreTaxonomy.Experimental),                                       // experimental music
        ("Q848399", GenreTaxonomy.Easy), ("Q213121", GenreTaxonomy.Easy), ("Q1141081", GenreTaxonomy.Easy), // easy listening / new age / lounge
        ("Q43343", GenreTaxonomy.Folk), ("Q235858", GenreTaxonomy.Folk),                // folk music
        ("Q205049", GenreTaxonomy.World), ("Q104854947", GenreTaxonomy.World),          // world music
        ("Q11399", GenreTaxonomy.Rock), ("Q1695023", GenreTaxonomy.Rock),               // rock music / alternative music
        ("Q37073", GenreTaxonomy.Pops), ("Q1196752", GenreTaxonomy.Pops),               // pop music / traditional pop
        ("Q5151495", GenreTaxonomy.Comedy),                                             // comedy music
        ("Q1428637", GenreTaxonomy.Spoken),                                             // spoken word
    ];

    /// <summary>上で決まらなかったときだけ使う、広すぎる項目 (J-pop / C-pop は pop music ではなく popular music につながっている)。</summary>
    private static readonly (string Qid, string Parent)[] FallbackAnchors =
    [
        ("Q373342", GenreTaxonomy.Pops),          // popular music
    ];

    private static Graph _graph = new();
    private static readonly Dictionary<string, Result> _memo = new(StringComparer.Ordinal);
    private static readonly object _lock = new();
    private static string? _file;

    public static DateTime Fetched => _graph.Fetched;
    public static int GenreCount => _graph.Names.Values.SelectMany(x => x).Distinct().Count();
    /// <summary>データが無いか、取得から 60 日以上たっている。</summary>
    public static bool IsStale => _graph.Nodes.Count == 0 || _graph.Fetched < DateTime.UtcNow.AddDays(-60);

    /// <summary>保存したデータ (無ければアプリ同梱のデータ) を読み込み、親ジャンルの判定 (GenreTaxonomy) で使えるようにする。</summary>
    public static void Load(string file)
    {
        _file = file;
        Graph? g = null;
        try { if (File.Exists(file)) { using var fs = File.OpenRead(file); g = Read(fs); } } catch { }
        if (g == null)
        {
            try
            {
                using var s = typeof(GenreWeb).Assembly.GetManifestResourceStream("TuneShelf.Core.wikidata-genres.json.gz");
                if (s != null) g = Read(s);
            }
            catch { }
        }
        SetGraph(g ?? new Graph());
        GenreTaxonomy.WebParent = genre => Get(genre) is { Parent.Length: > 0 } r ? (r.Parent, r.Weak) : null;
    }

    private static Graph? Read(Stream s)
    {
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        var g = JsonSerializer.Deserialize<Graph>(gz);
        return g?.Version == 1 && g.Nodes.Count > 0 ? g : null;
    }

    private static void SetGraph(Graph g) { lock (_lock) { _graph = g; _memo.Clear(); } }

    public static void SaveTo(string file, Graph g)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        using (var fs = File.Create(tmp))
        using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
            JsonSerializer.Serialize(gz, g);
        File.Move(tmp, file, true);
    }

    /// <summary>ネット (Wikidata) から最新のジャンル情報を取得して保存する (数秒〜数十秒)。</summary>
    public static async Task<Graph> UpdateAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var g = await DownloadAsync(progress, ct);
        if (_file != null) SaveTo(_file, g);
        SetGraph(g);
        return g;
    }

    public static async Task<Graph> DownloadAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var g = new Graph { Fetched = DateTime.UtcNow };
        static string Id(JsonElement b, string n) => b.Obj(n).Str("value") is { Length: > 0 } v ? v[(v.LastIndexOf('/') + 1)..] : "";
        Node N(string q) => g.Nodes.TryGetValue(q, out var n) ? n : g.Nodes[q] = new Node();

        // 1) 音楽ジャンル (instance of: music genre) の英語名・別名と、その上位クラス
        progress?.Report("Wikidata から音楽ジャンルの一覧を取得中...");
        var rows = await QueryAsync(
            "SELECT ?g ?label ?parent WHERE { ?g wdt:P31 wd:Q188451 . { ?g rdfs:label ?label } UNION { ?g skos:altLabel ?label } " +
            "FILTER(lang(?label) = \"en\") OPTIONAL { ?g wdt:P279 ?parent } }", ct);
        var isLabel = new HashSet<(string, string)>();
        foreach (var b in rows)
        {
            var q = Id(b, "g"); if (q == "") continue;
            var label = b.Obj("label").Str("value");
            var node = N(q);
            if (label != "")
            {
                var k = GenreTaxonomy.SpellingKey(label);
                if (k != "")
                {
                    if (!g.Names.TryGetValue(k, out var l)) g.Names[k] = l = [];
                    if (!l.Contains(q)) l.Add(q);
                }
            }
            var p = Id(b, "parent");
            if (p != "" && !node.P.Contains(p)) node.P.Add(p);
        }
        // 英語名 (別名ではなく本来の名前) は別に取る
        progress?.Report("Wikidata からジャンル名を取得中...");
        foreach (var b in await QueryAsync("SELECT ?g ?label WHERE { ?g wdt:P31 wd:Q188451 . ?g rdfs:label ?label FILTER(lang(?label) = \"en\") }", ct))
            if (Id(b, "g") is { Length: > 0 } q) N(q).L = b.Obj("label").Str("value");

        // 2) ジャンルではない途中の項目 (music of Cuba など) の上位クラスを、少しずつまとめて取る
        for (var round = 0; round < 8; round++)
        {
            var unknown = g.Nodes.Values.SelectMany(n => n.P).Distinct().Where(q => !g.Nodes.ContainsKey(q)).ToList();
            if (unknown.Count == 0) break;
            progress?.Report($"Wikidata からジャンルのつながりを取得中 ({round + 1})...");
            foreach (var q in unknown) N(q);
            foreach (var batch in unknown.Chunk(300))
            {
                var vals = string.Join(" ", batch.Select(q => "wd:" + q));
                foreach (var b in await QueryAsync(
                    $"SELECT ?x ?xl ?p WHERE {{ VALUES ?x {{ {vals} }} OPTIONAL {{ ?x rdfs:label ?xl FILTER(lang(?xl) = \"en\") }} OPTIONAL {{ ?x wdt:P279 ?p }} }}", ct))
                {
                    var x = Id(b, "x"); if (x == "") continue;
                    var n = N(x);
                    if (n.L == "") n.L = b.Obj("xl").Str("value");
                    var p = Id(b, "p");
                    if (p != "" && !n.P.Contains(p)) n.P.Add(p);
                }
            }
        }
        progress?.Report($"Wikidata のジャンル情報を取得しました ({g.Names.Values.SelectMany(x => x).Distinct().Count()} ジャンル)");
        return g;
    }

    private static async Task<List<JsonElement>> QueryAsync(string sparql, CancellationToken ct)
    {
        await Http.ThrottleAsync("wikidata", TimeSpan.FromMilliseconds(1000), ct);
        using var doc = await Http.GetJsonAsync("https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(sparql), ct);
        return doc.RootElement.Obj("results").Arr("bindings").Items().Select(e => e.Clone()).ToList();
    }

    /// <summary>ジャンルの親ジャンルと根拠 (ネットの情報から)。データに無ければ Found=false。</summary>
    public static Result? Get(string genre)
    {
        var c = GenreTaxonomy.Canonical(genre);
        if (c == "") return null;
        var key = GenreTaxonomy.SpellingKey(c);
        lock (_lock)
        {
            if (_memo.TryGetValue(key, out var m)) return m;
            if (_graph.Nodes.Count == 0) return null;
            var r = Resolve(c, key);
            _memo[key] = r;
            return r;
        }
    }

    private static Result Resolve(string canonical, string key)
    {
        var starts = new HashSet<string>();
        foreach (var k in new[] { key, key + "music", key.EndsWith("music") ? key[..^5] : "" }.Where(k => k != ""))
            if (_graph.Names.TryGetValue(k, out var l)) starts.UnionWith(l);
        // 「Rock/Pop」のような組み合わせは最初の要素で
        if (starts.Count == 0 && canonical.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 1 } parts &&
            _graph.Names.TryGetValue(GenreTaxonomy.SpellingKey(parts[0]), out var l2)) starts.UnionWith(l2);
        if (starts.Count == 0) return new Result { Path = "Wikidata にこのジャンルが見つかりません" };

        var r = new Result { Found = true };
        var hit = Search(starts, Anchors);
        if (hit == null) { hit = Search(starts, FallbackAnchors); r.Weak = hit != null; }
        if (hit == null) { r.Path = "Wikidata に親ジャンルの手がかりがありません"; return r; }
        r.Parent = hit.Value.Parent;
        r.Qid = hit.Value.Nodes[0];
        r.Path = string.Join(" → ", hit.Value.Nodes.Select(n => _graph.Nodes.GetValueOrDefault(n)?.L is { Length: > 0 } s ? s : n));
        return r;
    }

    /// <summary>幅優先でいちばん近い「広いジャンル」を探す (同じ距離なら anchors の順)。</summary>
    private static (string Parent, List<string> Nodes)? Search(HashSet<string> starts, (string Qid, string Parent)[] anchors)
    {
        var rank = anchors.Select((a, i) => (a.Qid, a.Parent, i)).ToDictionary(x => x.Qid, x => (x.Parent, x.i));
        var prev = new Dictionary<string, string?>();
        var frontier = starts.OrderBy(s => s, StringComparer.Ordinal).ToList();
        foreach (var s in frontier) prev[s] = null;
        for (var depth = 0; depth < 15 && frontier.Count > 0; depth++)
        {
            var hit = frontier.Where(rank.ContainsKey).OrderBy(q => rank[q].i).FirstOrDefault();
            if (hit != null)
            {
                var nodes = new List<string>();
                for (string? n = hit; n != null; n = prev[n]) nodes.Add(n);
                nodes.Reverse();
                return (rank[hit].Parent, nodes);
            }
            var next = new List<string>();
            foreach (var n in frontier)
                foreach (var p in _graph.Nodes.GetValueOrDefault(n)?.P ?? [])
                    if (prev.TryAdd(p, n)) next.Add(p);
            frontier = next;
        }
        return null;
    }
}
