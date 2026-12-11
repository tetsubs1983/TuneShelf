using System.Text.RegularExpressions;

namespace TuneShelf.Core;

/// <summary>
/// 細かいジャンル (Death Metal, AOR, J-Pop, Afro-Cuban ...) を、広い「親ジャンル」(Metal, Rock, Pops, Latin ...) にまとめる。
/// フォルダの仕訳と左のツリーで「親ジャンル\サブジャンル」の 2 段にするために使う。
/// </summary>
public static class GenreTaxonomy
{
    public const string Pops = "Pops", Rock = "Rock", Metal = "Metal", Electronic = "Electronic", HipHop = "Hip-Hop", RnB = "R&B & Soul",
        Jazz = "Jazz", Classical = "Classical", Latin = "Latin", Soundtrack = "Soundtrack", Anime = "Anime", Country = "Country", Folk = "Folk",
        Blues = "Blues", Reggae = "Reggae", World = "World", Easy = "Easy Listening", Kids = "Children's Music", Holiday = "Holiday",
        Religious = "Religious", Comedy = "Comedy", Spoken = "Spoken Word", Fitness = "Fitness & Workout", Experimental = "Experimental", Other = "Other";

    /// <summary>親ジャンルの一覧 (表示・説明用)。</summary>
    public static readonly string[] Parents =
        [Pops, Rock, Metal, Electronic, HipHop, RnB, Jazz, Classical, Latin, Soundtrack, Anime, Country, Folk, Blues, Reggae, World, Easy, Kids, Holiday, Religious, Comedy, Spoken, Fitness, Experimental, Other];

    /// <summary>表記ゆれをまとめるためのキー (Hip-Hop / Hip Hop / hiphop → "hiphop"、Drum and Bass / Drum'n'Bass → "drum&bass")。</summary>
    public static string SpellingKey(string s)
    {
        var t = " " + TextUtil.ToHalfWidthAscii(s).ToLowerInvariant().Replace('＆', '&') + " ";
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+and\s+|\s*'n'\s*|\s+n\s+|\s*\+\s*", "&");
        var sb = new System.Text.StringBuilder();
        foreach (var c in t) if (char.IsLetterOrDigit(c) || c == '&') sb.Append(c);
        var k = sb.ToString();
        // 「J-Pops」「French Pops」のような複数形 (Pops そのものは親ジャンル名なので残す)
        if (k.Length > 4 && k.EndsWith("pops")) k = k[..^1];
        // 複数形・よくある別名
        return k switch
        {
            // 国・地域のポップスの別名 (Mandopop / Cantopop / Chinese Pop → C-Pop など)
            "mandopop" or "cantopop" or "chinesepop" or "hongkongpop" or "hkpop" or "taiwanesepop" or "taiwanpop" or "cpop" => "cpop",
            "japanesepop" or "jpop" => "jpop", "koreanpop" or "kpop" => "kpop", "thaipop" or "tpop" => "tpop",
            "vietnamesepop" or "vpop" => "vpop", "filipinopop" or "pinoypop" or "ppop" => "ppop",
            "ukpop" => "britishpop", "ukrock" => "britishrock", "ukhiphop" => "britishhiphop", "ukr&b" => "britishr&b",
            "japaneserock" or "jrock" => "jrock", "koreanrock" or "krock" => "krock", "chineserock" or "crock" => "crock",
            "japanesehiphop" or "jhiphop" => "jhiphop", "japaneser&b" or "jr&b" => "jr&b",
            "soundtracks" or "ost" => "soundtrack", "videogames" or "game" or "games" or "gamemusic" or "videogamemusic" => "videogame", "musical" => "musicals",
            "progrock" or "progressiverock" or "progrockartrock" or "progressive" => "progressiverock",
            "raphiphop" or "rap&hiphop" or "hiphoprap" or "hiphop&rap" or "hiphap" => "hiphop",
            "rb" or "rnb" or "rhythm&blues" or "r&bsoul" or "rbsoul" or "r&b&soul" => "r&b", "dnb" or "drum&bass" or "drumbass" => "drum&bass",
            "electronics" => "electronic", "electronicdance" or "electronicdancemusic" => "edm", "lofi" or "lofihiphop" => "lofi",
            "synthpop" or "synthpop80s" => "synthpop", "triphop" => "triphop", "rock&roll" or "rocknroll" or "rockroll" => "rock&roll",
            _ => k,
        };
    }

    /// <summary>知っているジャンルの正しい表記 (キー → 表記)。対応表の最初に書いた表記を採用。</summary>
    private static Dictionary<string, string>? _known;
    private static Dictionary<string, string> KnownSpelling => _known ??= BuildKnownSpelling();

    private static Dictionary<string, string> BuildKnownSpelling()
    {
        var d = new Dictionary<string, string>();
        foreach (var name in AllNames) d.TryAdd(SpellingKey(name), name);
        // 好みの表記を優先
        foreach (var n in new[] { "Hip-Hop", "R&B", "Drum & Bass", "Synth-Pop", "Lo-Fi", "Trip Hop", "Post-Rock", "Post-Punk", "Rock & Roll",
                     "Soundtrack", "Video Game", "Progressive Rock", "Dark Wave", "Electronic", "Singer/Songwriter", "K-Pop", "J-Pop", "J-Rock", "Neo-Soul", "Nu Metal",
                     "C-Pop", "K-Rock", "C-Rock", "J-Hip Hop", "K-Hip Hop", "C-Hip Hop", "J-R&B", "K-R&B", "C-R&B" })
            d[SpellingKey(n)] = n;
        // 国・地域のジャンル (T-Pop、British Pop、French Rock ...) は RegionalGenre が付ける表記
        foreach (var kind in new[] { "Pop", "Rock", "HipHop", "RnB" })
            foreach (var n in RegionalGenre.AllLabels(kind)) d[SpellingKey(n)] = n;
        return d;
    }

    /// <summary>
    /// ライブラリ内のジャンルから、表記ゆれ (大文字小文字・ハイフン・空白の違い) をまとめる対応を作る。
    /// 知っているジャンルは決まった表記、知らないジャンルはライブラリでいちばん多い表記にそろえる。
    /// </summary>
    public static Dictionary<string, string> BuildSpellings(IEnumerable<string?> genres)
    {
        var counts = new Dictionary<string, Dictionary<string, int>>();
        foreach (var raw in genres)
        {
            var g = PrimaryGenre(raw);
            if (g == "") continue;
            var k = SpellingKey(g);
            if (KnownSpelling.ContainsKey(k)) continue;
            if (!counts.TryGetValue(k, out var m)) counts[k] = m = new Dictionary<string, int>(StringComparer.Ordinal);
            m[g] = m.GetValueOrDefault(g) + 1;
        }
        return counts.ToDictionary(kv => kv.Key, kv => kv.Value.OrderByDescending(x => x.Value).ThenBy(x => x.Key.Any(char.IsLower) ? 0 : 1).ThenBy(x => x.Key, StringComparer.Ordinal).First().Key);
    }

    /// <summary>表記をそろえたジャンル名 (Hip Hop → Hip-Hop、death metal → Death Metal)。</summary>
    public static string Canonical(string? genre, IReadOnlyDictionary<string, string>? spellings = null)
    {
        var g = PrimaryGenre(genre);
        if (g == "") return "";
        var k = SpellingKey(g);
        if (KnownSpelling.TryGetValue(k, out var known)) return known;
        if (spellings != null && spellings.TryGetValue(k, out var s)) return s;
        return System.Text.RegularExpressions.Regex.Replace(g, @"\s+", " ");
    }

    /// <summary>名前で決め打ちする対応 (キーは小文字・英数字のみ)。</summary>
    private static Dictionary<string, string>? _exact;
    private static Dictionary<string, string> Exact => _exact ??= BuildExact();
    private static readonly List<string> _allNames = [];
    private static List<string> AllNames { get { _ = Exact; return _allNames; } }

    private static Dictionary<string, string> BuildExact()
    {
        var d = new Dictionary<string, string>();
        void Add(string parent, params string[] names) { foreach (var n in names) { d[SpellingKey(n)] = parent; _allNames.Add(n); } }

        Add(Pops, "Pop", "Pops", "J-Pop", "K-Pop", "C-Pop", "Mandopop", "Cantopop", "Thai Pop", "Thai Pops", "T-Pop", "V-Pop", "P-Pop", "OPM", "Indie Pop",
            "Synth-Pop", "Synthpop", "Electropop", "Dream Pop", "Dance-Pop", "Dance Pop", "Teen Pop", "Europop", "Euro Pop", "French Pop", "German Pop",
            "Britpop Pop", "Vocal Pop", "Traditional Pop", "Adult Contemporary", "Kayokyoku", "Showa Kayo", "City Pop", "Idol", "J-Idol", "Shibuya-kei",
            "Vocaloid", "Bubblegum", "Baroque Pop", "Chamber Pop", "Art Pop", "Hyperpop", "Bedroom Pop", "Sunshine Pop", "Easy Pop", "Vocal",
            "Standards", "Singer/Songwriter", "Singer Songwriter", "Pop Vocal", "Chanson", "Schlager", "Doujin");
        Add(Rock, "Rock", "J-Rock", "AOR", "Adult Oriented Rock", "Soft Rock", "Hard Rock", "Arena Rock", "Classic Rock", "Prog-Rock/Art Rock", "Progressive Rock",
            "Prog Rock", "Art Rock", "Psychedelic", "Psychedelic Rock", "Alternative", "Alternative Rock", "Alternative & Punk", "Indie", "Indie Rock",
            "College Rock", "Punk", "Punk Rock", "Pop Punk", "Post-Punk", "Hardcore", "Hardcore Punk", "Emo", "EMO", "Screamo", "Grunge", "New Wave",
            "Post-Rock", "Shoegaze", "Britpop", "Garage Rock", "Garage", "Rock & Roll", "Rock and Roll", "Rockabilly", "Blues-Rock", "Blues Rock",
            "Folk-Rock", "Folk Rock", "Glam Rock", "Glam", "Southern Rock", "Surf", "Surf Rock", "Jam Bands", "Roots Rock", "American Trad Rock",
            "Tex-Mex", "Goth Rock", "Gothic Rock", "Visual Kei", "Math Rock", "Krautrock", "Stoner Rock", "Pop Rock", "Pop/Rock", "Power Pop",
            "Adult Alternative", "Noise Rock", "Space Rock", "Instrumental Rock", "Japanese Rock", "British Invasion", "Mod", "Ska Punk");
        Add(Metal, "Metal", "Heavy Metal", "Grindcore", "Metalcore", "Deathcore", "Djent", "Nu Metal", "Nu-Metal", "Hair Metal", "Glam Metal");
        Add(Electronic, "Electronic", "Electronica", "Dance", "EDM", "House", "Deep House", "Tech House", "Progressive House", "Techno", "Minimal Techno",
            "Trance", "Psytrance", "Dubstep", "Brostep", "Drum & Bass", "Drum and Bass", "Drum'n'bass", "Jungle", "Breakbeat", "Breaks", "Big Beat",
            "Ambient", "Downtempo", "Chillout", "Chill-out", "Lo-Fi", "Lofi", "IDM", "Trip Hop", "Trip-Hop", "Industrial", "Electro", "Synthwave",
            "Vaporwave", "Future Bass", "Hardstyle", "Gabber", "Happy Hardcore", "UK Garage", "2-Step", "Eurodance", "Eurobeat", "Electroclash",
            "Chiptune", "Glitch", "Bass Music", "Moombahton", "Witch House", "Club", "Electronic Dance Music");
        Add(HipHop, "Hip-Hop", "Hip Hop", "Hip-Hop/Rap", "Rap", "J-Rap", "J-Hip Hop", "Japanese Hip Hop", "Trap", "Drill", "Grime", "Gangsta Rap",
            "Boom Bap", "Conscious Hip Hop", "Alternative Rap", "Underground Rap", "UK Hip Hop", "K-Hip Hop", "Dirty South", "East Coast Rap", "West Coast Rap",
            "Hardcore Rap", "Old School Rap", "Turntablism", "Crunk", "Cloud Rap", "Emo Rap");
        Add(RnB, "R&B/Soul", "R&B", "RnB", "Rhythm and Blues", "Soul", "Neo-Soul", "Neo Soul", "Contemporary R&B", "Funk", "Disco", "Motown",
            "Quiet Storm", "New Jack Swing", "Doo Wop", "Northern Soul", "Southern Soul", "Philly Soul", "J-R&B", "Japanese R&B", "Boogie", "Go-Go");
        Add(Jazz, "Jazz", "Fusion", "Jazz Fusion", "Smooth Jazz", "Big Band", "Swing", "Bop", "Bebop", "Hard Bop", "Cool Jazz", "Free Jazz", "Acid Jazz",
            "Avant-Garde Jazz", "Vocal Jazz", "Contemporary Jazz", "Dixieland", "Ragtime", "Jazz Funk", "Crossover Jazz", "Modal Jazz", "Gypsy Jazz",
            "Nu Jazz", "Third Stream", "Mainstream Jazz", "Trad Jazz", "Soul Jazz");
        Add(Classical, "Classical", "Classic", "Opera", "Chamber Music", "Orchestral", "Symphony", "Choral", "Art Song", "Baroque", "Baroque Era",
            "Classical Era", "Romantic Era", "Medieval Era", "Renaissance", "Modern Era", "Contemporary Classical", "Minimalism", "Solo Instrumental",
            "Crossover", "Classical Crossover", "Piano", "Early Music", "Neoclassical", "Neo-Classical", "Impressionist", "Cantata", "Concerto", "Sonata");
        Add(Latin, "Latin", "Latino", "Afro-Cuban", "Afro Cuban", "Afro-Cuban Jazz", "Cuban", "Son Cubano", "Salsa", "Salsa y Tropical", "Tropical",
            "Bossa Nova", "Samba", "MPB", "Brazilian", "Tango", "Reggaeton", "Reggaetón", "Urbano Latino", "Cumbia", "Bachata", "Merengue", "Mambo",
            "Cha-Cha", "Rumba", "Bolero", "Ranchera", "Mariachi", "Regional Mexicano", "Norteño", "Banda", "Latin Pop", "Pop Latino", "Latin Rock",
            "Rock en Español", "Latin Jazz", "Latin Urban", "Flamenco", "Nueva Canción", "Forró", "Axé", "Baile Funk", "Pagode", "Choro", "Timba", "Vallenato");
        Add(Soundtrack, "Soundtrack", "Soundtracks", "Original Score", "Score", "Film Score", "Film Soundtrack", "Movie Soundtrack", "TV Soundtrack",
            "Musicals", "Musical", "Show Tunes", "Broadway", "Video Game", "Video Games", "Game", "Game Music", "Foreign Cinema", "Sound Effects", "Stage & Screen",
            "Soundtrack/Score", "OST", "Drama");
        Add(Anime, "Anime", "Anison", "Anime Song", "Tokusatsu", "Seiyuu", "Voice Actor", "Anime Soundtrack");
        Add(Country, "Country", "Americana", "Bluegrass", "Honky Tonk", "Alt-Country", "Alternative Country", "Country Pop", "Outlaw Country",
            "Contemporary Country", "Traditional Country", "Western Swing", "Cowboy", "Nashville Sound", "Urban Cowboy", "Contemporary Bluegrass");
        Add(Folk, "Folk", "Contemporary Folk", "Traditional Folk", "Indie Folk", "Folk Music", "Acoustic", "Anti-Folk", "Freak Folk", "Japanese Folk", "Minyo");
        Add(Blues, "Blues", "Delta Blues", "Chicago Blues", "Electric Blues", "Acoustic Blues", "Country Blues", "Contemporary Blues", "Classic Blues",
            "Texas Blues", "Jump Blues", "Piedmont Blues");
        Add(Reggae, "Reggae", "Dancehall", "Dub", "Ska", "Rocksteady", "Roots Reggae", "Lovers Rock", "Modern Dancehall", "Ragga");
        Add(World, "World", "Worldwide", "World Music", "Asia", "Africa", "Afrobeat", "Afrobeats", "Afro-Pop", "Afro Pop", "Highlife", "Celtic", "Hawaii",
            "Hawaiian", "Middle East", "Indian", "Bollywood", "Indian Classical", "Okinawa", "Enka", "Traditional", "Japan", "Japanese", "Korean", "Chinese",
            "Taiwanese", "Europe", "Polka", "Klezmer", "Fado", "Gamelan", "Qawwali", "Mbalax", "Soukous", "Zouk", "Calypso", "Soca", "Caribbean",
            "South Africa", "Throat Singing", "Indonesian", "Thai", "Arabic", "Turkish", "Greek", "Balkan", "Russian", "French");
        Add(Easy, "Easy Listening", "Lounge", "New Age", "Healing", "Relaxation", "Meditation", "Environmental", "Instrumental", "Mood Music", "Space Age Pop",
            "Exotica", "Elevator Music", "Background Music", "BGM", "Nature", "Music Box", "Orgel", "Muzak");
        Add(Kids, "Children's Music", "Children", "Kids", "Lullabies", "Lullaby", "Nursery Rhymes", "Children's Songs", "Kids Music");
        Add(Holiday, "Holiday", "Christmas", "Christmas: Pop", "Christmas: Classic", "Xmas", "Halloween", "Thanksgiving", "Holiday Music");
        Add(Religious, "Christian", "Gospel", "Christian & Gospel", "Christian Music", "CCM", "Contemporary Christian", "Praise & Worship", "Worship",
            "Inspirational", "Religious", "Spiritual", "Christian Rock", "Christian Pop", "Christian Rap", "Southern Gospel", "Hymns", "Buddhist", "Sutra");
        Add(Comedy, "Comedy", "Novelty", "Stand-Up Comedy", "Rakugo", "Parody");
        Add(Spoken, "Spoken Word", "Audiobooks", "Audiobook", "Poetry", "Speech", "Interview", "Podcast", "Drama CD", "Radio Drama", "Reading");
        Add(Fitness, "Fitness & Workout", "Fitness", "Workout");
        Add(Experimental, "Experimental", "Avant-Garde", "Avantgarde", "Avant Garde", "Noise", "Harsh Noise", "Power Electronics", "Musique Concrète",
            "Musique Concrete", "Sound Art", "Drone", "Field Recording", "Field Recordings", "Sound Collage", "Plunderphonics", "Lowercase", "Non-Music", "Electroacoustic");
        // 追加の対応 (ライブラリでよく見かけるもの)
        Add(Rock, "Dark Wave", "Darkwave", "Coldwave", "Cold Wave", "Minimal Wave", "Gothic", "Goth", "Deathrock", "New Romantic", "Experimental Rock",
            "Post-Hardcore", "Sludge", "Crust", "Crust Punk", "D-Beat", "Oi!", "Riot Grrrl", "Neue Deutsche Welle", "Stoner", "Desert Rock", "Midwest Emo");
        Add(Metal, "Mathcore", "Sludge Metal", "Gothic Metal", "Symphonic Metal", "Power Metal", "Speed Metal", "Thrash Metal", "Death Metal", "Black Metal",
            "Doom Metal", "Progressive Metal", "Industrial Metal", "Melodic Death Metal", "Technical Death Metal", "Post-Metal", "Folk Metal", "Viking Metal");
        Add(Electronic, "EBM", "Electronic Body Music", "Aggrotech", "Futurepop", "Electro-Industrial", "Dark Electro", "Breakcore", "Speedcore", "Bitpop",
            "8-Bit", "Dark Ambient", "Drone Ambient", "Ambient Techno", "Acid House", "Acid", "Big Room", "Nu Disco", "Italo Disco", "Hi-NRG", "Footwork", "Juke");
        Add(Jazz, "Free Improvisation", "Improvisation", "Jazz Rock", "Jazz-Rock", "Spiritual Jazz", "Post-Bop", "Latin Jazz Fusion");
        Add(Religious, "Devotional & Spiritual", "Devotional", "Spiritual", "Chant", "Gregorian Chant");
        Add(Soundtrack, "General Sound Effects", "Sound Effect", "SFX", "Library Music");
        Add(Pops, "Karaoke", "Ballad", "Ballads");
        // 国・地域のジャンル (RegionalGenre で付ける)
        Add(Pops, "Japanese Pop", "Korean Pop", "Chinese Pop", "Asian Pop");
        Add(Rock, "K-Rock", "C-Rock");
        Add(HipHop, "C-Hip Hop", "K-Rap");
        Add(RnB, "K-R&B", "C-R&B");
        // 中南米 (Latin ...) とブラジル (Brazilian ...) は Latin の親ジャンル (語からの推定) にまかせる
        static IEnumerable<string> Regional(string kind) =>
            RegionalGenre.AllLabels(kind).Where(n => !n.StartsWith("Latin ") && !n.StartsWith("Brazilian "));
        Add(Pops, Regional("Pop").ToArray());
        Add(Rock, Regional("Rock").ToArray());
        Add(HipHop, Regional("HipHop").ToArray());
        Add(RnB, Regional("RnB").ToArray());
        Add(Easy, "Keyboard", "Electone", "Organ", "Guitar", "Instrumental Pop");
        Add(Other, "Other", "Others", "Unknown", "Misc", "Miscellaneous", "Music", "Genre", "None", "Livetake", "Live", "Demo", "Test");
        return d;
    }

    /// <summary>キーワードで推定 (上から順に判定。「Death Metal」→ Metal、「Latin Rock」→ Latin のように優先順位を付ける)。</summary>
    private static readonly (Regex Rx, string Parent)[] Keywords =
    [
        (R(@"metal|grind|djent|\bdoom\b|black ?gaze|thrash|deathcore|metalcore|メタル"), Metal),
        (R(@"ロック"), Rock),
        (R(@"ポップ"), Pops),
        (R(@"ジャズ"), Jazz),
        (R(@"anime|anison|tokusatsu|seiyuu"), Anime),
        (R(@"christmas|holiday|xmas"), Holiday),
        (R(@"gospel|christian|worship|praise|hymn"), Religious),
        (R(@"latin|cuban|salsa|bossa|samba|tango|reggaet|cumbia|bachata|merengue|mambo|brazil|mexican|flamenco|tropical|afro-?cuban"), Latin),
        (R(@"hip ?-?hop|\brap\b|trap\b|drill\b|grime"), HipHop),
        (R(@"\bjazz|bebop|\bbop\b|swing\b|big band|fusion"), Jazz),
        (R(@"soundtrack|\bscore\b|\bost\b|musical|video ?game|\bgame\b|cinema|film|movie"), Soundtrack),
        (R(@"reggae|dancehall|\bdub\b|\bska\b|rocksteady"), Reggae),
        (R(@"blues"), Blues),
        (R(@"country|bluegrass|americana|honky"), Country),
        (R(@"classical|symphon|orchestr|opera|baroque|chamber|choral|concerto|sonata|romantic era|renaissance"), Classical),
        (R(@"spiritual|devotional|religio|buddhis|sutra|chant"), Religious),
        (R(@"sound ?effect|\bsfx\b"), Soundtrack),
        (R(@"improvis"), Jazz),
        (R(@"r&b|rnb|rhythm ?& ?blues|\bsoul\b|funk|disco|motown"), RnB),
        (R(@"synthwave|vaporwave|\bebm\b|aggrotech|futurepop|breakcore|speedcore|gabber|bitpop|8-?bit|chiptune"), Electronic),
        (R(@"punk|grunge|shoegaze|emo\b|post-?rock|hardcore|\baor\b|\brock|britpop|garage|new wave|indie|alternative|goth|dark ?wave|cold ?wave|minimal wave"), Rock),
        (R(@"house|techno|trance|step\b|drum ?(&|and|n) ?bass|\bdnb\b|electro|edm|ambient|downtempo|chill|breakbeat|breaks|jungle|idm|trip ?-?hop|hardstyle|lo-?fi|dance|club|industrial|bass"), Electronic),
        (R(@"pop|idol|kayo|city ?pop|vocaloid|chanson|schlager|singer|karaoke|ballad"), Pops),
        (R(@"folk|acoustic"), Folk),
        (R(@"experiment|avant|noise|drone|musique|field record|sound art|collage"), Experimental),
        (R(@"world|afro|celtic|hawai|asia|africa|enka|traditional|ethnic"), World),
        (R(@"easy|lounge|new ?age|healing|relax|meditat|instrumental|ambient|bgm"), Easy),
        (R(@"child|kid|lullab|nursery"), Kids),
        (R(@"comedy|novelty"), Comedy),
        (R(@"spoken|audiobook|poetry|drama cd"), Spoken),
        (R(@"fitness|workout"), Fitness),
    ];

    private static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>ジャンル欄に複数入っている場合 (「Rock; Pop」など) は最初のものを使う。</summary>
    public static string PrimaryGenre(string? genre)
    {
        if (string.IsNullOrWhiteSpace(genre)) return "";
        var g = GenreNames.ToEnglish(genre.Split([';', '；', '、', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "");
        return g.Trim();
    }

    /// <summary>ネット (Wikidata) の情報による親ジャンル (Weak = popular music のような広すぎる項目でしか決まらなかった)。GenreWeb.Load で設定される。</summary>
    public static Func<string, (string Parent, bool Weak)?>? WebParent { get; set; }

    /// <summary>ユーザーが手で決めた親ジャンル (表記ゆれのキー → 親ジャンル)。いちばん優先。</summary>
    public static Dictionary<string, string> Overrides { get; set; } = [];

    public enum Source { Manual, Web, Table, Keyword, None }

    /// <summary>親ジャンルとその決め方 (手動 → ネット → 内蔵の対応表 → 語からの推定 → Other)。</summary>
    public static (string Parent, Source Source) Explain(string? genre)
    {
        var g = PrimaryGenre(genre);
        if (g == "") return (Other, Source.None);
        var c = Canonical(g);
        if (Overrides.TryGetValue(SpellingKey(c), out var m) && m != "") return (m, Source.Manual);
        var web = WebParent?.Invoke(c);
        if (web is { Weak: false } w) return (w.Parent, Source.Web);
        var p = BuiltInParent(g);
        if (p is { FromTable: true }) return (p.Value.Parent, Source.Table);
        // 名前からの推定 (「〜 Metal」など) と、ネットの広すぎる結果 (popular music → Pops) では、名前からの推定を優先
        if (p != null) return (p.Value.Parent, Source.Keyword);
        if (web is { } ww) return (ww.Parent, Source.Web);
        return (Other, Source.None);
    }

    /// <summary>親ジャンル (手動の指定 → ネットで調べた結果 → 内蔵の対応表 → 語からの推定)。どれでも決まらなければ Other。</summary>
    public static string ParentOf(string? genre) => Explain(genre).Parent;

    private static (string Parent, bool FromTable)? BuiltInParent(string g)
    {
        if (Exact.TryGetValue(SpellingKey(g), out var p)) return (p, true);
        var first = g.Split(['/', '／'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? g;
        if (first != g && Exact.TryGetValue(SpellingKey(first), out p)) return (p, true);
        foreach (var (rx, parent) in Keywords) if (rx.IsMatch(g)) return (parent, false);
        return null;
    }

    /// <summary>内蔵の対応表だけで決めた親ジャンル (旧来の判定。比較・テスト用)。</summary>
    public static string BuiltInParentOf(string? genre)
    {
        var g = PrimaryGenre(genre);
        if (g == "") return Other;
        if (Exact.TryGetValue(SpellingKey(g), out var p)) return p;
        // 「Rock/Pop」「Hip-Hop/Rap」のような組み合わせは最初の要素で判断
        var first = g.Split(['/', '／'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? g;
        if (first != g && Exact.TryGetValue(SpellingKey(first), out p)) return p;
        foreach (var (rx, parent) in Keywords) if (rx.IsMatch(g)) return parent;
        // どれにも当てはまらないジャンルは Other の中にまとめる (ルートにジャンルフォルダを増やさない)
        return Other;
    }

    /// <summary>サブジャンル (フォルダ名・ツリーの 2 段目)。タグのジャンルの表記ゆれをそろえたもの。空なら Other。</summary>
    public static string SubOf(string? genre, IReadOnlyDictionary<string, string>? spellings = null)
    {
        var g = Canonical(genre, spellings);
        return g == "" ? Other : g;
    }
}
