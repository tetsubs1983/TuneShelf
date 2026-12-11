using System.IO;
using System.Text.Json;

namespace TuneShelf.Core;

/// <summary>
/// 調べたアーティストの国の記録 (次からはネットに問い合わせない)。分からなかったものも記録し、30 日たったら調べ直す。
/// </summary>
public sealed class ArtistCountries
{
    private sealed record Entry(string C, DateTime T);

    private readonly Dictionary<string, Entry> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;
    private static readonly TimeSpan RetryUnknown = TimeSpan.FromDays(30);

    public ArtistCountries(string? path = null)
    {
        _path = path;
        if (path == null || !File.Exists(path)) return;
        try
        {
            var d = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path));
            if (d != null) foreach (var (k, v) in d) _map[k] = v;
        }
        catch { /* 壊れていれば調べ直す */ }
    }

    private static string Key(string artist) => artist.Trim();

    /// <summary>記録してある国 ("" = 調べたが分からなかった)。記録がない・調べ直す時期なら null。</summary>
    public string? Get(string artist)
    {
        if (!_map.TryGetValue(Key(artist), out var e)) return null;
        if (e.C == "" && DateTime.UtcNow - e.T > RetryUnknown) return null;
        return e.C;
    }

    public void Set(string artist, string country) => _map[Key(artist)] = new Entry(country, DateTime.UtcNow);

    public void Save()
    {
        if (_path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_map));
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* 記録できなくても動作には影響しない */ }
    }
}
