namespace TuneShelf.Core;

/// <summary>
/// 検索欄の絞り込み用の文字列。大文字・小文字、全角・半角 (英数記号・空白)、ひらがな・カタカナ、アクセント記号 (é → e) を区別しないよう、
/// 曲ごとに 1 回だけ変換しておき、検索は単純な文字の比較 (高速) で行う。
/// </summary>
public static class SearchText
{
    /// <summary>比較用に変換する。</summary>
    public static string Fold(string s)
    {
        if (s.Length == 0) return s;
        return string.Create(s.Length, s, static (span, src) =>
        {
            for (var i = 0; i < src.Length; i++)
            {
                var c = src[i];
                if (c >= '！' && c <= '～') c = (char)(c - 0xFEE0);          // 全角英数記号 → 半角
                else if (c == '　') c = ' ';
                else if (c >= 'ァ' && c <= 'ヶ') c = (char)(c - 0x60);       // カタカナ → ひらがな
                else if (c > 0x7F && c < 0x250) c = StripAccent(c);          // é → e など
                span[i] = c < 0x80 ? (c is >= 'A' and <= 'Z' ? (char)(c + 32) : c) : char.ToLowerInvariant(c);
            }
        });
    }

    private static char StripAccent(char c)
    {
        var d = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
        return d.Length > 0 && d[0] < 0x250 ? d[0] : c;
    }

    /// <summary>検索語 (空白区切りの語をすべて含む曲を探す)。</summary>
    public static string[] Terms(string query) =>
        Fold(query).Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>曲の検索用文字列 (項目の間は改行で区切り、項目をまたいで一致しないようにする)。</summary>
    public static string Key(params string[] fields) => Fold(string.Join('\n', fields));

    public static bool Matches(string key, string[] terms)
    {
        foreach (var t in terms)
            if (!key.Contains(t, StringComparison.Ordinal)) return false;
        return true;
    }
}
