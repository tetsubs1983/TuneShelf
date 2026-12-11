namespace TuneShelf.Core;

/// <summary>
/// アーティストの国・地域による「J-Pop」「K-Pop」「C-Pop」「British Pop」「French Pop」などのジャンル付け。
/// Pop / Rock / Hip-Hop / R&amp;B のような大まかなジャンルだけを地域のジャンルに付け替え、
/// Visual Kei・Shoegaze・City Pop・Chanson のような細かいジャンルやアニメ・ジャズ・クラシックなどはそのまま残す。
/// アメリカ・カナダ・オーストラリア・ニュージーランドのアーティストは基準として「Pop」「Rock」のまま。
/// </summary>
public static class RegionalGenre
{
    /// <summary>国 (ISO 3166-1 の 2 文字) → 日本語の国名と地域の名前 (1 文字なら「J-Pop」形式、それ以外は「French Pop」形式。null は付け替えない)。</summary>
    private static readonly Dictionary<string, (string Name, string? Region)> Countries = BuildCountries();

    private static Dictionary<string, (string, string?)> BuildCountries()
    {
        var d = new Dictionary<string, (string, string?)>(StringComparer.OrdinalIgnoreCase);
        void Add(string region, params string[] codeNames) { for (var i = 0; i < codeNames.Length; i += 2) d[codeNames[i]] = (codeNames[i + 1], region == "" ? null : region); }
        // 基準 (付け替えない)
        Add("", "US", "アメリカ", "CA", "カナダ", "AU", "オーストラリア", "NZ", "ニュージーランド", "XW", "", "XE", "ヨーロッパ", "XU", "");
        // 東アジア・東南アジア
        Add("J", "JP", "日本");
        Add("K", "KR", "韓国");
        Add("C", "CN", "中国", "TW", "台湾", "HK", "香港", "MO", "マカオ");
        Add("T", "TH", "タイ");
        Add("V", "VN", "ベトナム");
        Add("P", "PH", "フィリピン");
        Add("Indonesian", "ID", "インドネシア");
        Add("Malaysian", "MY", "マレーシア");
        Add("Singaporean", "SG", "シンガポール");
        // シンガポール・マレーシアの華人の歌手 (漢字の名前) は C-Pop (CountryFor で付ける内部用の記号)
        Add("C", "SG-C", "シンガポール", "MY-C", "マレーシア");
        Add("Mongolian", "MN", "モンゴル");
        Add("Cambodian", "KH", "カンボジア");
        Add("Lao", "LA", "ラオス");
        Add("Burmese", "MM", "ミャンマー");
        Add("North Korean", "KP", "北朝鮮");
        // 南アジア
        Add("Indian", "IN", "インド");
        Add("Pakistani", "PK", "パキスタン");
        Add("Bangladeshi", "BD", "バングラデシュ");
        Add("Sri Lankan", "LK", "スリランカ");
        Add("Nepali", "NP", "ネパール");
        // 中東・北アフリカ
        Add("Arabic", "SA", "サウジアラビア", "AE", "UAE", "EG", "エジプト", "LB", "レバノン", "SY", "シリア", "JO", "ヨルダン", "IQ", "イラク",
            "KW", "クウェート", "QA", "カタール", "BH", "バーレーン", "OM", "オマーン", "YE", "イエメン", "PS", "パレスチナ", "MA", "モロッコ",
            "DZ", "アルジェリア", "TN", "チュニジア", "LY", "リビア", "SD", "スーダン");
        Add("Persian", "IR", "イラン", "AF", "アフガニスタン", "TJ", "タジキスタン");
        Add("Turkish", "TR", "トルコ");
        Add("Israeli", "IL", "イスラエル");
        Add("Kosovar", "XK", "コソボ");
        // ヨーロッパ
        Add("British", "GB", "イギリス");
        Add("Irish", "IE", "アイルランド");
        Add("French", "FR", "フランス", "MC", "モナコ");
        Add("Belgian", "BE", "ベルギー");
        Add("Dutch", "NL", "オランダ");
        Add("Luxembourgish", "LU", "ルクセンブルク");
        Add("German", "DE", "ドイツ", "XG", "東ドイツ");
        Add("Austrian", "AT", "オーストリア");
        Add("Swiss", "CH", "スイス");
        Add("Italian", "IT", "イタリア", "SM", "サンマリノ");
        Add("Spanish", "ES", "スペイン", "AD", "アンドラ");
        Add("Portuguese", "PT", "ポルトガル");
        Add("Swedish", "SE", "スウェーデン");
        Add("Norwegian", "NO", "ノルウェー");
        Add("Danish", "DK", "デンマーク", "FO", "フェロー諸島", "GL", "グリーンランド");
        Add("Finnish", "FI", "フィンランド");
        Add("Icelandic", "IS", "アイスランド");
        Add("Estonian", "EE", "エストニア");
        Add("Latvian", "LV", "ラトビア");
        Add("Lithuanian", "LT", "リトアニア");
        Add("Polish", "PL", "ポーランド");
        Add("Czech", "CZ", "チェコ", "XC", "チェコスロバキア");
        Add("Slovak", "SK", "スロバキア");
        Add("Hungarian", "HU", "ハンガリー");
        Add("Romanian", "RO", "ルーマニア", "MD", "モルドバ");
        Add("Bulgarian", "BG", "ブルガリア");
        Add("Greek", "GR", "ギリシャ", "CY", "キプロス");
        Add("Serbian", "RS", "セルビア", "ME", "モンテネグロ", "YU", "ユーゴスラビア", "CS", "セルビア・モンテネグロ");
        Add("Croatian", "HR", "クロアチア");
        Add("Slovenian", "SI", "スロベニア");
        Add("Bosnian", "BA", "ボスニア");
        Add("Macedonian", "MK", "北マケドニア");
        Add("Albanian", "AL", "アルバニア");
        Add("Maltese", "MT", "マルタ");
        Add("Russian", "RU", "ロシア", "SU", "ソ連");
        Add("Ukrainian", "UA", "ウクライナ");
        Add("Belarusian", "BY", "ベラルーシ");
        Add("Georgian", "GE", "ジョージア");
        Add("Armenian", "AM", "アルメニア");
        Add("Azerbaijani", "AZ", "アゼルバイジャン");
        Add("Kazakh", "KZ", "カザフスタン");
        Add("Uzbek", "UZ", "ウズベキスタン");
        // 中南米 (スペイン語・ポルトガル語圏はまとめて Latin。ブラジルは別)
        Add("Latin", "MX", "メキシコ", "AR", "アルゼンチン", "CO", "コロンビア", "CL", "チリ", "PE", "ペルー", "VE", "ベネズエラ", "CU", "キューバ",
            "PR", "プエルトリコ", "DO", "ドミニカ共和国", "UY", "ウルグアイ", "PY", "パラグアイ", "BO", "ボリビア", "EC", "エクアドル",
            "GT", "グアテマラ", "CR", "コスタリカ", "PA", "パナマ", "HN", "ホンジュラス", "SV", "エルサルバドル", "NI", "ニカラグア");
        Add("Brazilian", "BR", "ブラジル");
        // カリブ・アフリカ
        Add("Jamaican", "JM", "ジャマイカ");
        Add("Nigerian", "NG", "ナイジェリア");
        Add("Ghanaian", "GH", "ガーナ");
        Add("South African", "ZA", "南アフリカ");
        Add("Kenyan", "KE", "ケニア");
        Add("Congolese", "CD", "コンゴ");
        Add("Senegalese", "SN", "セネガル");
        Add("Malian", "ML", "マリ");
        Add("Ethiopian", "ET", "エチオピア");
        return d;
    }

    /// <summary>国 → 地域の名前 (J / K / C / T ... または British / French ...)。付け替えない国なら null。</summary>
    public static string? RegionOf(string? country) =>
        country != null && Countries.TryGetValue(country, out var c) ? c.Region : null;

    /// <summary>以前の版との互換: 1 文字の接頭辞 (J / K / C ...) の地域だけ返す。</summary>
    public static string? PrefixOf(string? country) => RegionOf(country) is { Length: 1 } p ? p : null;

    public static string CountryName(string? country) =>
        string.IsNullOrEmpty(country) ? "" : Countries.TryGetValue(country, out var c) ? (c.Name == "" ? country.ToUpperInvariant() : c.Name) : country.ToUpperInvariant();

    private enum Kind { Pop, Rock, HipHop, RnB }

    private static string Label(string region, Kind k)
    {
        var sep = region.Length == 1 ? "-" : " ";
        return region + sep + k switch { Kind.Pop => "Pop", Kind.Rock => "Rock", Kind.HipHop => "Hip Hop", _ => "R&B" };
    }

    /// <summary>付けうる地域のジャンル名すべて (種類ごと)。GenreTaxonomy の対応表に使う。</summary>
    public static IEnumerable<string> AllLabels(string kind) =>
        Countries.Values.Select(c => c.Region).OfType<string>().Distinct()
            .Select(r => Label(r, kind switch { "Pop" => Kind.Pop, "Rock" => Kind.Rock, "HipHop" => Kind.HipHop, _ => Kind.RnB }));

    /// <summary>付け替えの対象になる大まかなジャンル (表記ゆれのキー → 種類)。地域付きのものも含む (C の歌手に J-Pop と付いていれば直す)。</summary>
    private static readonly Dictionary<string, Kind> Generic = Build();

    private static Dictionary<string, Kind> Build()
    {
        var d = new Dictionary<string, Kind>();
        void Add(Kind k, params string[] names) { foreach (var n in names) d[GenreTaxonomy.SpellingKey(n)] = k; }
        Add(Kind.Pop, "Pop", "Pops", "Mandopop", "Cantopop", "Vocal", "Pop Vocal", "Vocal Pop", "Dance Pop", "Dance-Pop",
            "Teen Pop", "Adult Contemporary", "Asian Pop", "Japanese Pop", "Korean Pop", "Chinese Pop", "Thai Pop", "UK Pop", "邦楽", "Jポップ");
        Add(Kind.Rock, "Rock", "Pop Rock", "Pop/Rock", "Alternative", "Alternative Rock", "Japanese Rock", "UK Rock");
        Add(Kind.HipHop, "Hip-Hop", "Rap", "Hip-Hop/Rap", "J-Rap", "Japanese Hip Hop", "K-Rap", "UK Hip Hop");
        Add(Kind.RnB, "R&B", "R&B/Soul", "Soul", "Contemporary R&B", "Japanese R&B", "UK R&B");
        // 地域のジャンル (French Pop を付けたベルギーの歌手は Belgian Pop に直す)。Latin Pop などは Latin の親ジャンルの既存の呼び名なので、
        // スペインの歌手などに付いていても直さない
        foreach (var r in Countries.Values.Select(c => c.Region).OfType<string>().Distinct().Where(r => r != "Latin"))
            foreach (var k in Enum.GetValues<Kind>()) d[GenreTaxonomy.SpellingKey(Label(r, k))] = k;
        return d;
    }

    /// <summary>
    /// アーティストの国 (記録した国、無ければ名前の文字から推定)。シンガポール・マレーシアで漢字の名前なら C-Pop 用の記号にする。
    /// </summary>
    public static string? CountryFor(string artist, string? known)
    {
        var c = string.IsNullOrEmpty(known) ? GuessFromName(artist) : known;
        if (c is "SG" or "MY" && artist.Any(ch => ch is >= '一' and <= '鿿')) return c + "-C";
        return c;
    }

    /// <summary>この国のアーティストならこのジャンルにする (対象外ならそのまま返す)。</summary>
    public static string Apply(string genre, string? country)
    {
        var r = RegionOf(country);
        if (r == null || string.IsNullOrWhiteSpace(genre)) return genre;
        // シンガポール・マレーシアの歌手は C-Pop などがすでに付いていればそのまま (華語の歌手が多いため)
        if (country is "SG" or "MY" && IsRegional(genre)) return genre;
        if (!Generic.TryGetValue(GenreTaxonomy.SpellingKey(GenreTaxonomy.Canonical(genre)), out var k)) return genre;
        return Label(r, k);
    }

    /// <summary>この国の Pop / Rock がどう付け替わるかの説明 (「J-Pop / J-Rock」「French Pop / French Rock」)。</summary>
    public static string Example(string? country) => RegionOf(country) is { } r ? $"{Label(r, Kind.Pop)} / {Label(r, Kind.Rock)}" : "";

    /// <summary>付け替えの対象になりうるジャンルか (国を調べる必要があるか)。</summary>
    public static bool IsCandidate(string? genre) =>
        !string.IsNullOrWhiteSpace(genre) && Generic.ContainsKey(GenreTaxonomy.SpellingKey(GenreTaxonomy.Canonical(genre)));

    private static HashSet<string>? _regionalKeys;

    /// <summary>すでに国・地域のジャンル (J-Pop / French Pop など) か。</summary>
    public static bool IsRegional(string? genre)
    {
        if (string.IsNullOrWhiteSpace(genre)) return false;
        _regionalKeys ??= Countries.Values.Select(c => c.Region).OfType<string>().Distinct()
            .SelectMany(r => Enum.GetValues<Kind>().Select(k => GenreTaxonomy.SpellingKey(Label(r, k)))).ToHashSet();
        return _regionalKeys.Contains(GenreTaxonomy.SpellingKey(GenreTaxonomy.Canonical(genre)));
    }

    /// <summary>
    /// 名前の文字で国が分かる場合 (ひらがな、またはカタカナと漢字の組み合わせ → 日本、ハングル → 韓国、タイ文字 → タイ、
    /// ヘブライ文字 → イスラエル、ギリシャ文字 → ギリシャ、インドの文字 → インド、ベトナム語の文字 → ベトナム など)。
    /// カタカナだけの名前 (スティング など外国のアーティストの日本語表記)、漢字だけの名前 (日本・中国の両方がある)、
    /// アラビア文字・キリル文字 (多くの国で使う) は決めない。
    /// </summary>
    public static string? GuessFromName(string name)
    {
        bool hira = false, kata = false, kanji = false, hangul = false;
        int letters = 0, thai = 0, hebrew = 0, greek = 0, indic = 0, viet = 0, georgian = 0, armenian = 0, khmer = 0, lao = 0;
        foreach (var c in name)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c is >= 'ぁ' and <= 'ゟ') hira = true;
            else if (c is >= 'ァ' and <= 'ヺ') kata = true;
            else if (c is >= '一' and <= '鿿') kanji = true;
            else if (c is >= '가' and <= '힣' or >= 'ᄀ' and <= 'ᇿ' or >= '㄰' and <= '㆏') hangul = true;
            else if (c is >= '฀' and <= '๿') thai++;
            else if (c is >= '֐' and <= '׿') hebrew++;
            else if (c is >= 'Ͱ' and <= 'Ͽ' or >= 'ἀ' and <= '῿') greek++;
            else if (c is >= 'ऀ' and <= 'ॿ' or >= '਀' and <= '෿') indic++; // デーヴァナーガリー・グルムキー・タミルなど (ベンガル文字はバングラデシュもあるので除く)
            else if (c is >= 'Ạ' and <= 'ỹ' or 'ơ' or 'Ơ' or 'ư' or 'Ư') viet++;
            else if (c is >= 'Ⴀ' and <= 'ჿ') georgian++;
            else if (c is >= '԰' and <= '֏') armenian++;
            else if (c is >= 'ក' and <= '៿') khmer++;
            else if (c is >= '຀' and <= '໿') lao++;
        }
        if (hangul) return hira || kata ? null : "KR";
        if (hira || (kata && kanji)) return "JP";
        if (hira || kata || kanji) return null;
        // 飾りで 1 文字だけ使う名前 (ΛRCΛNGΣL など) で決めないよう、文字の半分以上のときだけ
        bool Most(int n) => n > 0 && n * 2 >= letters;
        if (Most(thai)) return "TH";
        if (Most(hebrew)) return "IL";
        if (Most(greek)) return "GR";
        if (Most(indic)) return "IN";
        if (Most(georgian)) return "GE";
        if (Most(armenian)) return "AM";
        if (Most(khmer)) return "KH";
        if (Most(lao)) return "LA";
        // ベトナム語: 声調の付いた文字 (ẹ ọ はヨルバ語にもあるので 2 文字以上) か、ơ / ư
        if (viet >= 2 || name.IndexOfAny(['ơ', 'Ơ', 'ư', 'Ư']) >= 0) return "VN";
        return null;
    }
}
