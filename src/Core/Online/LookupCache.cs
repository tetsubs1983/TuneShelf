using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace TuneShelf.Core.Online;

/// <summary>
/// 一括取得の結果の記録。同じアルバム (アーティスト・アルバム名・曲数・曲の長さが同じ) をもう一度一括取得するときは、
/// ネットに問い合わせずに前回の結果を使う (中断後のやり直しや、ライブラリに少し足してから全体を取得し直すときに速い)。
/// 見つかった結果は 180 日、見つからなかった結果は 14 日で取り直す。
/// </summary>
public static class LookupCache
{
    public sealed class Entry
    {
        public DateTime When { get; set; }
        public int Threshold { get; set; }
        public ReleaseCandidate? Best { get; set; }
    }

    private static readonly object _lock = new();
    private static Dictionary<string, Entry> _map = new();
    private static string? _file;
    private static bool _dirty;

    public static void Load(string file)
    {
        lock (_lock)
        {
            _file = file;
            _map = new();
            try
            {
                if (!File.Exists(file)) return;
                using var fs = File.OpenRead(file);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                _map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(gz) ?? new();
            }
            catch { _map = new(); }
        }
    }

    public static void Save()
    {
        Dictionary<string, Entry> copy;
        string? file;
        lock (_lock)
        {
            if (!_dirty || _file == null) return;
            copy = new(_map); file = _file; _dirty = false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
                JsonSerializer.Serialize(gz, copy);
            File.Move(tmp, file, true);
        }
        catch { }
    }

    public static string Key(AlbumQuery q, AutoSource source, string country, bool toc) =>
        string.Join("|", source, country, toc ? "toc" : "", AutoMatch.Quick ? "quick" : "",TextUtil.Key(q.Artist), TextUtil.Key(q.Album), q.Local.Count,
            string.Join(",", q.Local.Select(l => (int)Math.Round(l.Duration.TotalSeconds / 2)).OrderBy(x => x)));

    /// <summary>前回の結果があれば true。result は見つからなかった場合 null。</summary>
    public static bool TryGet(string key, int threshold, out ReleaseCandidate? result)
    {
        result = null;
        lock (_lock)
        {
            if (!_map.TryGetValue(key, out var e)) return false;
            var age = DateTime.UtcNow - e.When;
            if (e.Best == null ? age > TimeSpan.FromDays(14) : age > TimeSpan.FromDays(180)) return false;
            // 前回より厳しい基準のときは、前回の結果が新しい基準を満たす場合だけ使う (前回は低い基準で検索を打ち切っている)
            if (threshold > e.Threshold && (e.Best == null || e.Best.Score < threshold)) return false;
            result = e.Best;
            return true;
        }
    }

    public static void Put(string key, int threshold, ReleaseCandidate? best)
    {
        lock (_lock)
        {
            _map[key] = new Entry { When = DateTime.UtcNow, Threshold = threshold, Best = best };
            _dirty = true;
        }
    }

    public static void Clear()
    {
        lock (_lock) { _map.Clear(); _dirty = true; }
        Save();
    }
}
