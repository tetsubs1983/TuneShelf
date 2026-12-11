namespace TuneShelf.Core;

/// <summary>
/// ジャンル名を英語 (アルファベット) 表記にそろえる。
/// iTunes Store (日本) が返す日本語のジャンル名と、よくある日本語のジャンル表記を Apple Music の英語名に対応付ける。
/// </summary>
public static class GenreNames
{
    private static readonly Dictionary<string, string> Map = Build();

    private static Dictionary<string, string> Build()
    {
        var pairs = new (string Ja, string En)[]
        {
            ("ポップ", "Pop"), ("ポップス", "Pop"), ("Jポップ", "J-Pop"), ("ジェイポップ", "J-Pop"), ("邦楽", "J-Pop"), ("Kポップ", "K-Pop"),
            ("ロック", "Rock"), ("Jロック", "J-Rock"), ("ハードロック", "Hard Rock"), ("ソフトロック", "Soft Rock"), ("プログレッシブ", "Prog-Rock/Art Rock"),
            ("プログレ", "Prog-Rock/Art Rock"), ("アダルト・オルタナティブ", "Adult Alternative"), ("サイケデリック", "Psychedelic"),
            ("ロックンロール", "Rock & Roll"), ("アメリカン・トラッド・ロック", "American Trad Rock"), ("アリーナ・ロック", "Arena Rock"),
            ("ブルース・ロック", "Blues-Rock"), ("ブリティッシュ・インヴェイジョン", "British Invasion"), ("フォーク・ロック", "Folk-Rock"),
            ("グラム・ロック", "Glam Rock"), ("ジャム・バンド", "Jam Bands"), ("ルーツ・ロック", "Roots Rock"), ("サザン・ロック", "Southern Rock"),
            ("サーフ", "Surf"), ("テックス・メックス", "Tex-Mex"),
            ("オルタナティブ", "Alternative"), ("オルタナティヴ", "Alternative"), ("オルタナ", "Alternative"), ("インディー・ロック", "Indie Rock"),
            ("インディーロック", "Indie Rock"), ("インディー・ポップ", "Indie Pop"), ("インディーポップ", "Indie Pop"), ("インディー", "Indie"),
            ("パンク", "Punk"), ("ニュー・ウェーブ", "New Wave"), ("ニューウェーブ", "New Wave"), ("ニュー・ウェイヴ", "New Wave"),
            ("グランジ", "Grunge"), ("ゴス", "Goth Rock"), ("エモ", "EMO"), ("カレッジ・ロック", "College Rock"),
            ("メタル", "Metal"), ("デスメタル", "Death Metal"), ("ブラックメタル", "Black Metal"), ("スラッシュメタル", "Thrash Metal"),
            ("パワーメタル", "Power Metal"), ("ドゥームメタル", "Doom Metal"), ("メタルコア", "Metalcore"), ("ジャズロック", "Jazz Rock"),
            ("プログレッシブ・ロック", "Progressive Rock"), ("プログレッシブロック", "Progressive Rock"), ("ポストロック", "Post-Rock"),
            ("シューゲイザー", "Shoegaze"), ("ゴシック", "Gothic"), ("ダークウェーブ", "Dark Wave"), ("実験音楽", "Experimental"), ("ノイズ", "Noise"),
            ("カラオケ", "Karaoke"), ("ゲームミュージック", "Video Game"), ("ヘヴィメタル", "Metal"), ("ヘビーメタル", "Metal"), ("ヘヴィ・メタル", "Metal"), ("ハードコア", "Hardcore"),
            ("ダンス", "Dance"), ("エレクトロニック", "Electronic"), ("エレクトロニカ", "Electronica"), ("エレクトロ", "Electronica"),
            ("ハウス", "House"), ("テクノ", "Techno"), ("トランス", "Trance"), ("アンビエント", "Ambient"), ("ダブステップ", "Dubstep"),
            ("ドラムンベース", "Drum & Bass"), ("ドラム&ベース", "Drum & Bass"), ("ドラム＆ベース", "Drum & Bass"), ("ブレイクビーツ", "Breakbeat"),
            ("ダウンテンポ", "Downtempo"), ("ハードダンス", "Hardcore"), ("ジャングル", "Jungle"), ("インダストリアル", "Industrial"), ("ガラージ", "Garage"),
            ("ヒップホップ/ラップ", "Hip-Hop/Rap"), ("ヒップホップ／ラップ", "Hip-Hop/Rap"), ("ヒップホップ", "Hip-Hop"), ("ラップ", "Rap"),
            ("R&B/ソウル", "R&B/Soul"), ("R&B／ソウル", "R&B/Soul"), ("R&B", "R&B/Soul"), ("ソウル", "Soul"), ("ファンク", "Funk"),
            ("ディスコ", "Disco"), ("コンテンポラリーR&B", "Contemporary R&B"), ("ネオソウル", "Neo-Soul"), ("モータウン", "Motown"),
            ("ジャズ", "Jazz"), ("フュージョン", "Fusion"), ("スムース・ジャズ", "Smooth Jazz"), ("スムースジャズ", "Smooth Jazz"),
            ("ビッグ・バンド", "Big Band"), ("ビッグバンド", "Big Band"), ("ビバップ", "Bop"), ("ラテン・ジャズ", "Latin Jazz"),
            ("ヴォーカル・ジャズ", "Vocal Jazz"), ("ボーカル・ジャズ", "Vocal Jazz"), ("アヴァンギャルド・ジャズ", "Avant-Garde Jazz"),
            ("クラシック", "Classical"), ("クラシカル", "Classical"), ("オペラ", "Opera"), ("室内楽", "Chamber Music"), ("交響曲", "Orchestral"),
            ("管弦楽", "Orchestral"), ("オーケストラ", "Orchestral"), ("合唱", "Choral"), ("声楽", "Art Song"), ("バロック", "Baroque Era"),
            ("現代音楽", "Modern Era"), ("ピアノ", "Solo Instrumental"), ("クロスオーバー", "Crossover"),
            ("アニメ", "Anime"), ("アニメソング", "Anime"), ("アニソン", "Anime"),
            ("サウンドトラック", "Soundtrack"), ("サントラ", "Soundtrack"), ("映画", "Soundtrack"), ("映画音楽", "Soundtrack"),
            ("オリジナル・スコア", "Original Score"), ("オリジナルスコア", "Original Score"), ("テレビ・サウンドトラック", "TV Soundtrack"),
            ("テレビサウンドトラック", "TV Soundtrack"), ("テレビ", "TV Soundtrack"), ("ドラマ", "TV Soundtrack"), ("ミュージカル", "Musicals"),
            ("サウンド・エフェクト", "Sound Effects"), ("効果音", "Sound Effects"), ("ゲーム", "Video Game"), ("ゲーム音楽", "Video Game"),
            ("ビデオゲーム", "Video Game"), ("ヴィデオ・ゲーム", "Video Game"), ("ビデオ・ゲーム", "Video Game"), ("外国映画", "Foreign Cinema"),
            ("歌謡曲", "Kayokyoku"), ("歌謡", "Kayokyoku"), ("演歌", "Enka"), ("民謡", "Japanese Folk"), ("日本の伝統音楽", "Traditional"),
            ("ワールド", "World"), ("ワールドミュージック", "World"), ("ワールド・ミュージック", "World"), ("アジア", "Asia"), ("アフリカ", "Africa"),
            ("ヨーロッパ", "Europe"), ("ケルト", "Celtic"), ("ハワイアン", "Hawaii"), ("ハワイ", "Hawaii"), ("中東", "Middle East"),
            ("中国", "Chinese"), ("台湾", "Taiwanese"), ("韓国", "Korean"), ("インド", "Indian"), ("沖縄", "Okinawa"), ("オキナワ", "Okinawa"),
            ("レゲエ", "Reggae"), ("ダンスホール", "Dancehall"), ("ダブ", "Dub"), ("スカ", "Ska"), ("ブルース", "Blues"), ("カントリー", "Country"),
            ("ブルーグラス", "Bluegrass"), ("フォーク", "Folk"), ("フォークソング", "Folk"), ("シンガーソングライター", "Singer/Songwriter"),
            ("シンガー・ソングライター", "Singer/Songwriter"), ("イージーリスニング", "Easy Listening"), ("イージー・リスニング", "Easy Listening"),
            ("ラウンジ", "Lounge"), ("ニューエイジ", "New Age"), ("ニュー・エイジ", "New Age"), ("ヒーリング", "Healing"),
            ("リラクゼーション", "Relaxation"), ("瞑想", "Meditation"), ("ヴォーカル", "Vocal"), ("ボーカル", "Vocal"), ("ヴォーカル・ポップ", "Vocal Pop"),
            ("トラディショナル・ポップ", "Traditional Pop"), ("スタンダード", "Standards"), ("インストゥルメンタル", "Instrumental"),
            ("インスト", "Instrumental"), ("キッズ", "Children's Music"), ("子供向け", "Children's Music"), ("子ども向け", "Children's Music"),
            ("童謡", "Children's Music"), ("こども", "Children's Music"), ("ララバイ", "Lullabies"), ("子守唄", "Lullabies"),
            ("クリスマス", "Christmas"), ("ホリデー", "Holiday"), ("ゴスペル", "Gospel"), ("クリスチャン", "Christian"),
            ("クリスチャン&ゴスペル", "Christian & Gospel"), ("宗教音楽", "Christian & Gospel"), ("ラテン", "Latin"), ("ラテン・ポップ", "Latin Pop"),
            ("サルサ", "Salsa y Tropical"), ("タンゴ", "Tango"), ("ボサノヴァ", "Bossa Nova"), ("ボサノバ", "Bossa Nova"), ("ブラジル", "Brazilian"),
            ("サンバ", "Samba"), ("フラメンコ", "Flamenco"), ("シャンソン", "Chanson"), ("フレンチ・ポップ", "French Pop"),
            ("コメディ", "Comedy"), ("コメディー", "Comedy"), ("お笑い", "Comedy"), ("落語", "Comedy"), ("スポークン・ワード", "Spoken Word"),
            ("スポークンワード", "Spoken Word"), ("朗読", "Spoken Word"), ("オーディオブック", "Audiobooks"), ("フィットネス/エクササイズ", "Fitness & Workout"),
            ("フィットネス", "Fitness & Workout"), ("エクササイズ", "Fitness & Workout"), ("ワークアウト", "Fitness & Workout"),
            ("アイドル", "J-Pop"), ("ヴィジュアル系", "J-Rock"), ("ビジュアル系", "J-Rock"), ("シティポップ", "City Pop"), ("シティ・ポップ", "City Pop"),
            ("ボカロ", "Vocaloid"), ("ボーカロイド", "Vocaloid"), ("同人", "Doujin"), ("特撮", "Tokusatsu"), ("声優", "Anime"),
            ("その他", "Other"), ("不明", "Unknown"), ("ミュージック", "Music"), ("音楽", "Music"),
            ("オルタナティブ & パンク", "Alternative & Punk"), ("ポップ/ロック", "Pop/Rock"), ("ポップ／ロック", "Pop/Rock"),
        };
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ja, en) in pairs) d.TryAdd(Key(ja), en);
        return d;
    }

    private static string Key(string s) => TextUtil.ToHalfWidthAscii(s).Replace(" ", "").Replace("・", "").Replace("　", "").Trim();

    /// <summary>英数字と記号だけでできているか (英語表記か)。</summary>
    public static bool IsAlphabetic(string s) => s.All(c => c < 0x80);

    /// <summary>日本語のジャンル名を英語にする。分からないものはそのまま返す。</summary>
    public static string ToEnglish(string? genre)
    {
        if (string.IsNullOrWhiteSpace(genre)) return "";
        var g = TextUtil.ToHalfWidthAscii(genre).Trim();
        if (IsAlphabetic(g)) return g;
        if (Map.TryGetValue(Key(g), out var en)) return en;
        // 「J-Pop、ロック」「ロック/ポップ」のような複数指定
        var parts = g.Split(['/', '／', '、', ',', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length > 1)
        {
            var conv = parts.Select(p => IsAlphabetic(p) ? p : Map.TryGetValue(Key(p), out var e) ? e : null).ToList();
            if (conv.All(c => c != null)) return string.Join("/", conv.Distinct());
        }
        return g;
    }
}
