using System.Buffers.Binary;
using System.Net;
using System.Net.Http;

namespace TuneShelf.Core.Online;

/// <summary>AccurateRip のデータベースにある、ある CD の各トラックのチェックサム (プレス違いごと)。</summary>
public sealed class ArData
{
    /// <summary>プレス違いごとの (信頼度, CRC, フレーム 450 の CRC) をトラック順に並べたもの。</summary>
    public List<(int Confidence, uint Crc, uint Crc450)[]> Pressings { get; } = [];

    /// <summary>このトラックで一致した件数 (信頼度の合計) と、DB にある全件数。</summary>
    public (int Matched, int Total) Match(int trackIndex, uint v1, uint v2)
    {
        int matched = 0, total = 0;
        foreach (var p in Pressings)
        {
            if (trackIndex >= p.Length) continue;
            var e = p[trackIndex];
            total += e.Confidence;
            if (e.Crc != 0 && (e.Crc == v1 || e.Crc == v2)) matched += e.Confidence;
        }
        return (matched, total);
    }

    /// <summary>このトラックの DB にある CRC (オフセットの検出用)。</summary>
    public IEnumerable<(uint Crc, int Confidence)> CrcsOf(int trackIndex) =>
        Pressings.Where(p => trackIndex < p.Length && p[trackIndex].Crc != 0).Select(p => (p[trackIndex].Crc, p[trackIndex].Confidence));
}

/// <summary>
/// AccurateRip: 世界中の取り込み結果のチェックサムと照合して、取り込みが正確かを確かめる。
/// ドライブごとの読み取り位置のずれ (オフセット) を補正したデータでないと一致しない。
/// </summary>
public static class AccurateRip
{
    public const int SamplesPerSector = 588;
    private const int SkipSamples = 5 * SamplesPerSector; // 最初と最後の曲は端の 5 セクターを計算に入れない

    public sealed record DiscIds(uint Id1, uint Id2, uint Cddb, int TrackCount)
    {
        public string Url =>
            $"http://www.accuraterip.com/accuraterip/{Id1 & 0xF:x}/{(Id1 >> 4) & 0xF:x}/{(Id1 >> 8) & 0xF:x}/dBAR-{TrackCount:000}-{Id1:x8}-{Id2:x8}-{Cddb:x8}.bin";
    }

    /// <summary>音楽トラックの位置からディスク ID を計算する。</summary>
    public static DiscIds Ids(IReadOnlyList<CdTrack> audio, uint cddb)
    {
        uint id1 = 0, id2 = 0;
        for (var i = 0; i < audio.Count; i++)
        {
            var off = (uint)audio[i].StartLba;
            id1 += off;
            id2 += Math.Max(off, 1u) * (uint)(i + 1);
        }
        var leadOut = (uint)audio[^1].EndLba;
        id1 += leadOut;
        id2 += leadOut * (uint)(audio.Count + 1);
        return new DiscIds(id1, id2, cddb, audio.Count);
    }

    /// <summary>DB から取得する。この CD が登録されていなければ null。</summary>
    public static async Task<ArData?> FetchAsync(DiscIds ids, CancellationToken ct)
    {
        byte[] bytes;
        try { bytes = await Http.GetBytesAsync(ids.Url, ct); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
        return Parse(bytes, ids);
    }

    public static ArData? Parse(ReadOnlySpan<byte> b, DiscIds ids)
    {
        var data = new ArData();
        var pos = 0;
        while (pos + 13 <= b.Length)
        {
            int n = b[pos];
            var id1 = BinaryPrimitives.ReadUInt32LittleEndian(b[(pos + 1)..]);
            var id2 = BinaryPrimitives.ReadUInt32LittleEndian(b[(pos + 5)..]);
            pos += 13;
            if (pos + n * 9 > b.Length) break;
            var tracks = new (int, uint, uint)[n];
            for (var i = 0; i < n; i++, pos += 9)
                tracks[i] = (b[pos], BinaryPrimitives.ReadUInt32LittleEndian(b[(pos + 1)..]), BinaryPrimitives.ReadUInt32LittleEndian(b[(pos + 5)..]));
            if (id1 == ids.Id1 && id2 == ids.Id2) data.Pressings.Add(tracks);
        }
        return data.Pressings.Count > 0 ? data : null;
    }

    /// <summary>トラックのチェックサム (v1 と v2)。PCM は 44.1kHz 16bit ステレオ、オフセット補正済み。</summary>
    public static (uint V1, uint V2) Checksums(ReadOnlySpan<byte> pcm, bool firstTrack, bool lastTrack)
    {
        var n = pcm.Length / 4;
        var from = firstTrack ? (uint)SkipSamples : 0u;
        var to = lastTrack ? (uint)(n - SkipSamples) : (uint)n;
        uint v1 = 0, v2 = 0;
        for (var i = 0; i < n; i++)
        {
            var mult = (uint)(i + 1);
            if (mult < from || mult > to) continue;
            var s = BinaryPrimitives.ReadUInt32LittleEndian(pcm[(i * 4)..]);
            v1 += mult * s;
            var p = (ulong)mult * s;
            v2 += (uint)p + (uint)(p >> 32);
        }
        return (v1, v2);
    }

    /// <summary>
    /// 読み取りオフセットを探す。<paramref name="ext"/> はトラックの前後に <paramref name="margin"/> サンプルずつ余分に読んだデータ。
    /// オフセット o のときのトラックのデータは ext[(margin + o) サンプル目から] になる。
    /// 中間のトラック (端を省かないもの) で使う。一致したオフセットと信頼度を返す。
    /// </summary>
    public static List<(int Offset, int Confidence)> FindOffsets(byte[] ext, int margin, int trackSamples, IEnumerable<(uint Crc, int Confidence)> targets)
    {
        var want = new Dictionary<uint, int>();
        foreach (var (crc, conf) in targets) want[crc] = want.GetValueOrDefault(crc) + conf;
        var found = new List<(int, int)>();
        if (want.Count == 0) return found;
        uint X(int i) => BinaryPrimitives.ReadUInt32LittleEndian(ext.AsSpan(i * 4));
        var n = (uint)trackSamples;
        // o = -margin の窓から始めて、1 サンプルずつずらしながら v1 を更新する: C(o+1) = C(o) - S(o) + N·x[o+N]
        uint c = 0, s = 0;
        for (var k = 0; k < trackSamples; k++) { var x = X(k); c += (uint)(k + 1) * x; s += x; }
        for (var o = -margin; o <= margin; o++)
        {
            if (want.TryGetValue(c, out var conf)) found.Add((o, conf));
            if (o == margin) break;
            var start = o + margin;
            var next = X(start + trackSamples);
            c = c - s + n * next;
            s = s - X(start) + next;
        }
        return found;
    }
}
