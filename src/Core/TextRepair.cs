using System.Text;

namespace TuneShelf.Core;

/// <summary>
/// 文字化けしたタグの修復。古いソフトが日本語を Shift_JIS のまま「Latin-1 (西欧の文字)」として書いた ID3 タグは
/// 「¹Ì」「³³«¢³¨」のように化けて見える。元のバイト列に戻して Shift_JIS (CP932) として読み直す。
/// UTF-8 を Latin-1 として書いたもの (「Ã©」など) も同様に直す。
/// 「Händel」「Jimmy Ågren」のような本物の西欧文字は、日本語として不自然になるので触らない。
/// </summary>
public static class TextRepair
{
    private static readonly Lazy<Encoding?> Sjis = new(() =>
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch { return null; }
    });
    private static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);

    /// <summary>文字化けしていれば直した文字列、そうでなければ元の文字列。</summary>
    public static string FixMojibake(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        var high = false;
        foreach (var c in s)
        {
            if (c > 0xFF) return s;          // Latin-1 の範囲外の文字がある = 正しく読めている
            if (c >= 0x80) high = true;
        }
        if (!high) return s;                  // ASCII だけ
        var bytes = new byte[s.Length];
        for (var i = 0; i < s.Length; i++) bytes[i] = (byte)s[i];

        // UTF-8 を Latin-1 として読んだもの (「CafÃ©」→「Café」)
        try
        {
            var u = Utf8Strict.GetString(bytes);
            if (u != s && u.Any(c => c >= 0x80) && !u.Any(char.IsControl)) return u;
        }
        catch (DecoderFallbackException) { }

        // Shift_JIS を Latin-1 として読んだもの。ひらがな・カタカナ・ほとんどの漢字の 1 バイト目は 0x80～0x9F で、
        // これは Latin-1 では表示されない制御文字なので、本物の西欧の文字 (「Hélène」「Cachaça」) には現れない
        if (Sjis.Value is { } sjis && s.Any(c => c is >= '\u0080' and <= '\u009F'))
        {
            try
            {
                var j = sjis.GetString(bytes);
                if (LooksJapanese(j)) return j;
            }
            catch (DecoderFallbackException) { }
        }
        return s;
    }

    private static bool LooksJapanese(string s)
    {
        int kana = 0, kanji = 0;
        foreach (var c in s)
        {
            if (c is >= '｡' and <= 'ﾟ') return false;   // 半角カナ (「Å」「×」などが化けたもの)
            if (c is >= '' and <= '') return false;   // 外字
            if (char.IsControl(c)) return false;
            if (c is >= '぀' and <= 'ヿ') kana++;          // ひらがな・カタカナ
            else if (c is >= '一' and <= '鿿' or >= '　' and <= '〿' or >= '！' and <= '～') kanji++;
        }
        // 「Händel」→「H舅del」のように漢字が 1 文字だけ紛れ込むのは偶然。かなを含むか、漢字が 2 文字以上
        return kana > 0 || kanji >= 2;
    }

    /// <summary>タグ全体を調べ、直したところがあれば直したコピーを返す (無ければ null)。</summary>
    public static TrackTags? Repair(TrackTags tags)
    {
        TrackTags? res = null;
        foreach (var f in TrackTags.AllFields)
        {
            if (TrackTags.IsNumeric(f) || f == TagField.Compilation) continue;
            var v = tags[f];
            var fixedV = FixMojibake(v);
            if (fixedV == v) continue;
            res ??= tags.Clone();
            res[f] = fixedV;
        }
        return res;
    }
}
