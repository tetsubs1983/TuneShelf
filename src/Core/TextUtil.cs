using System.Globalization;
using System.Text;

namespace TuneShelf.Core;

public static class TextUtil
{
    /// <summary>全角英数字・記号・スペースを半角にする (カナはそのまま)。</summary>
    public static string ToHalfWidthAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c >= '！' && c <= '～') sb.Append((char)(c - 0xFEE0));
            else if (c == '　') sb.Append(' ');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>タグ値の整形: 前後空白、連続空白、全角英数字を半角に。</summary>
    public static string Tidy(string s)
    {
        s = ToHalfWidthAscii(s.Normalize(NormalizationForm.FormC)).Trim();
        var sb = new StringBuilder(s.Length);
        var prevSpace = false;
        foreach (var c in s)
        {
            var sp = char.IsWhiteSpace(c);
            if (sp && prevSpace) continue;
            sb.Append(sp ? ' ' : c);
            prevSpace = sp;
        }
        return sb.ToString();
    }

    /// <summary>比較用キー (大小・全半角・空白・記号の違いを無視)。</summary>
    public static string Key(string s)
    {
        s = ToHalfWidthAscii(s.Normalize(NormalizationForm.FormKC)).ToLowerInvariant();
        var sb = new StringBuilder();
        foreach (var c in s) if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>2 文字列の類似度 (0..1)。Levenshtein ベース。</summary>
    public static double Similarity(string a, string b)
    {
        a = Key(a); b = Key(b);
        if (a.Length == 0 && b.Length == 0) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        var d = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) d[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = d[0]; d[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return 1.0 - (double)d[b.Length] / Math.Max(a.Length, b.Length);
    }

    public static string FormatDuration(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
                          : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    public static string FormatSize(long bytes)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes; var i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : $"{v:0.##} {u[i]}";
    }
}
