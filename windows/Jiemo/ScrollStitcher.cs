using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Jiemo;

internal enum ScrollChange { First, Still, Moved, Grew, Lost, Limit }

// 所有位置均为原始像素。横向采集以列为行，直到输出时才恢复方向。
internal sealed class ScrollStitcher
{
    private readonly int width, height, limitOverride;
    private readonly float scale;
    private int[]? first;
    private Axis? vertical, lateral, chosen;
    private int[][] head = [], foot = [];
    private readonly Dictionary<int, int[]> rows = new();
    private readonly Dictionary<ulong, int> anchors = new();
    private readonly Dictionary<int, ulong> history = new();
    private int low, high, position, frontier;
    private readonly Dictionary<int, int> edgeVotes = new();
    private bool lost;
    internal bool Horizontal => chosen?.Horizontal == true;
    internal int Length => chosen == null ? height : head.Length + high - low + foot.Length;
    internal int Position => position;
    internal bool AtEnd => position >= frontier;
    private int Breadth => Horizontal ? height : width;
    private int Depth => Horizontal ? width : height;

    internal ScrollStitcher(int width, int height, float scale, int limit = 0)
    {
        this.width = width; this.height = height; this.scale = scale; limitOverride = limit;
    }

    private sealed class Axis
    {
        internal readonly bool Horizontal;
        private readonly int width, count, firstPixel, endPixel;
        private ulong[][] previous, current;
        internal ulong[] Full => current[0];
        internal ulong[] Accepted => previous[0];
        internal bool Identical => current[0].SequenceEqual(previous[0]);

        internal Axis(bool horizontal, int width, int height, float scale, int[] frame)
        {
            Horizontal = horizontal; this.width = width;
            int breadth = horizontal ? height : width;
            count = horizontal ? width : height;
            firstPixel = (int)(breadth * .06);
            endPixel = breadth - Math.Max(firstPixel, (int)(16 * scale));
            if (endPixel - firstPixel < 24) { firstPixel = 0; endPixel = breadth; }
            previous = Buffers(); current = Buffers();
            Hash(frame); Accept();
        }

        private ulong[][] Buffers() => Enumerable.Range(0, 4).Select(_ => new ulong[count]).ToArray();

        internal void Hash(int[] frame)
        {
            int stride = Horizontal ? width : 1;
            int step = Math.Max(1, (endPixel - firstPixel) / 192);
            for (int y = 0; y < count; y++)
            {
                int origin = Horizontal ? y : y * width;
                ulong full = 14695981039346656037UL;
                for (int band = 1; band <= 3; band++)
                {
                    int from = firstPixel + (endPixel - firstPixel) * (band - 1) / 3;
                    int end = firstPixel + (endPixel - firstPixel) * band / 3;
                    ulong hash = 14695981039346656037UL;
                    for (int x = from; x < end; x += step)
                        hash = unchecked((hash ^ (uint)(frame[origin + x * stride] & 0xffffff)) * 1099511628211UL);
                    current[band][y] = hash;
                    full = unchecked((full ^ hash) * 1099511628211UL);
                }
                current[0][y] = full;
            }
        }

        internal void Accept() => (previous, current) = (current, previous);

        private bool FixedRow(int y, int shift)
        {
            int fixedBands = 0;
            for (int band = 1; band <= 3; band++)
            {
                var old = previous[band]; var now = current[band];
                if (old[y] == now[y]) fixedBands++;
                else if ((y + shift >= 0 && y + shift < count && now[y] == old[y + shift]) ||
                         (y - shift >= 0 && y - shift < count && old[y] == now[y - shift])) return false;
            }
            return fixedBands >= 2;
        }

        internal int Match(out int top, out int bottom, out bool unchanged, int knownBody)
        {
            top = bottom = 0; unchanged = false;
            for (int band = 0; band < 4; band++)
            {
                var old = previous[band]; var now = current[band];
                int a = 0, b = count;
                while (a < b && now[a] == old[a]) a++;
                if (a == count) { if (band == 0) { unchanged = true; return 0; } continue; }
                while (b > a && now[b - 1] == old[b - 1]) b--;
                if (band == 0)
                    unchanged = b - a < count * .5 && (knownBody <= 0 || b - a < knownBody * .9);
                if (b - a < 24) continue;
                var unique = new Dictionary<ulong, int>();
                for (int i = a; i < b; i++)
                    unique[old[i]] = unique.ContainsKey(old[i]) ? int.MinValue : i;
                var votes = new Dictionary<int, int>();
                for (int i = a; i < b; i++)
                    if (unique.TryGetValue(now[i], out int j) && j != int.MinValue && j != i)
                        Vote(votes, j - i);
                int total = votes.Values.Sum();
                bool Fits(int offset, double ratio)
                {
                    int start = Math.Max(a, a - offset), stop = Math.Min(b, b - offset);
                    if (stop - start < 24) return false;
                    int misses = 0, different = 0;
                    int allowed = (int)Math.Floor((1 - ratio) * (stop - start) + 1e-8);
                    for (int i = start; i < stop; i++)
                    {
                        if (now[i] != old[i + offset] && ++misses > allowed) return false;
                        if (now[i] != old[i]) different++;
                    }
                    return different >= 4;
                }
                int shift = 0;
                foreach (var vote in votes.OrderByDescending(k => k.Value).Take(4))
                    if (Fits(vote.Key, vote.Value >= 32 && vote.Value * 2 >= total ? .6 : .9))
                    { shift = vote.Key; break; }
                if (shift == 0 && total < 16)
                {
                    // 重复行很多时，小位移优先；完全均匀的区域不能证明发生过滚动。
                    for (int d = 1; d <= b - a - 24 && shift == 0; d++)
                        if (Fits(d, .96)) shift = d;
                        else if (Fits(-d, .96)) shift = -d;
                }
                if (shift != 0)
                {
                    if (knownBody == 0)
                    {
                        // 点击吸顶栏里的控件可能改变一个子带；同时看另两个子带与已知位移。
                        while (top < count && FixedRow(top, shift)) top++;
                        while (bottom < count - top && FixedRow(count - 1 - bottom, shift)) bottom++;
                    }
                    return shift;
                }
            }
            return 0;
        }
    }

    private static void Vote(Dictionary<int, int> votes, int offset)
    {
        votes.TryGetValue(offset, out int value); votes[offset] = value + 1;
    }

    private int[] Row(int[] frame, int at)
    {
        var line = new int[Breadth];
        if (Horizontal)
            for (int i = 0; i < line.Length; i++) line[i] = frame[i * width + at];
        else Array.Copy(frame, at * width, line, 0, width);
        return line;
    }

    private void Store(int[] frame, int y, int coord, ulong hash)
    {
        rows.Add(coord, Row(frame, y)); history.Add(coord, hash);
        anchors[hash] = anchors.ContainsKey(hash) ? int.MinValue : coord;
    }

    private int? Relock(ulong[] hashes)
    {
        var votes = new Dictionary<int, int>();
        for (int i = head.Length; i < Depth - foot.Length; i++)
            if (anchors.TryGetValue(hashes[i], out int coord) && coord != int.MinValue)
                Vote(votes, coord - i);
        foreach (var vote in votes.Where(v => v.Value >= 8).OrderByDescending(k => k.Value).Take(4))
        {
            int hits = 0, n = 0;
            for (int i = head.Length; i < Depth - foot.Length; i++)
                if (history.TryGetValue(vote.Key + i, out ulong hash))
                { n++; if (hash == hashes[i]) hits++; }
            if (n >= 48 && hits >= n * .9) return vote.Key;
        }
        return null;
    }

    internal ScrollChange Push(int[] frame)
    {
        if (frame.Length != checked(width * height)) throw new ArgumentException(nameof(frame));
        if (chosen == null && first == null)
        {
            first = (int[])frame.Clone();
            vertical = new Axis(false, width, height, scale, first);
            lateral = new Axis(true, width, height, scale, first);
            return ScrollChange.First;
        }
        int shift, top, bottom;
        bool still;
        if (chosen == null)
        {
            vertical!.Hash(frame);
            shift = vertical.Match(out top, out bottom, out still, 0);
            if (shift != 0) chosen = vertical;
            else
            {
                // 整帧未变化时，同样没有发生横向位移。
                if (vertical.Identical)
                {
                    if (!lost) return ScrollChange.Still;
                    lost = false;
                    return ScrollChange.Moved;
                }
                lateral!.Hash(frame);
                shift = lateral.Match(out top, out bottom, out bool stillSide, 0);
                if (shift == 0)
                {
                    if (still || stillSide) return ScrollChange.Still;
                    lost = true;
                    return ScrollChange.Lost;
                }
                chosen = lateral;
            }
            // 切开首帧。吸顶/吸底区域只占成品的两端。
            if (top > Depth / 2) top = 0;
            if (bottom > Depth / 2) bottom = 0;
            head = Enumerable.Range(0, top).Select(i => Row(first!, i)).ToArray();
            foot = Enumerable.Range(Depth - bottom, bottom).Select(i => Row(first!, i)).ToArray();
            low = top; high = Depth - bottom;
            chosen.Hash(first!);
            for (int y = low; y < high; y++) Store(first!, y, y, chosen.Full[y]);
            chosen.Hash(frame);
            first = null; vertical = lateral = null;
        }
        else
        {
            chosen.Hash(frame);
            shift = chosen.Match(out _, out _, out still, Depth - head.Length - foot.Length);
            if (shift == 0)
            {
                if (still && (!lost || chosen.Identical))
                {
                    RefreshEdge(frame, chosen.Full, true);
                    if (!lost) return ScrollChange.Still;
                    lost = false;
                    return ScrollChange.Moved;
                }
                int? found = Relock(chosen.Full);
                if (!found.HasValue) { lost = true; return ScrollChange.Lost; }
                shift = found.Value - position;
            }
        }
        lost = false;
        chosen.Accept();
        position += shift;
        int cap = limitOverride != 0 ? limitOverride : Math.Min(60000, (256 * 1024 * 1024) / (Breadth * 4));
        int remaining = Math.Max(0, cap - Length);
        int oldLow = low, oldHigh = high;
        int newLow = Math.Min(low, Math.Max(position + head.Length, low - remaining));
        int newHigh = Math.Max(high, Math.Min(position + Depth - foot.Length, high + remaining));
        // Accept 之后上一帧是当前帧，重新建立新增行的签名时使用已接受的一组。
        var accepted = chosen.Accepted;
        for (int i = newLow; i < low; i++) Store(frame, i - position, i, accepted[i - position]);
        for (int i = high; i < newHigh; i++) Store(frame, i - position, i, accepted[i - position]);
        if (position > frontier)
        {
            frontier = position;
            for (int i = 0; i < foot.Length; i++) foot[i] = Row(frame, Depth - foot.Length + i);
        }
        low = newLow; high = newHigh;
        RefreshEdge(frame, accepted, false);
        if (Length >= cap) return ScrollChange.Limit;
        return oldLow != low || oldHigh != high ? ScrollChange.Grew : ScrollChange.Moved;
    }

    private void RefreshEdge(int[] frame, ulong[] hashes, bool quiet)
    {
        int edge = Math.Min(Breadth / 12, (int)Math.Ceiling(16 * scale));
        int start = Math.Max(low, position + head.Length);
        int stop = Math.Min(high, position + Depth - foot.Length);
        // 只保留当前视口的投票。移动中以多数样本为准；静止后使用淡出的最终边缘。
        foreach (int key in edgeVotes.Keys.Where(k => k < start || k >= stop).ToArray())
            edgeVotes.Remove(key);
        for (int coord = start; coord < stop; coord++)
        {
            int y = coord - position;
            if (history[coord] != hashes[y]) continue;
            if (!quiet && coord >= head.Length && coord < Depth - foot.Length) continue;
            var line = rows[coord];
            int stride = Horizontal ? width : 1;
            int src = Horizontal ? (Breadth - edge) * width + y : y * width + Breadth - edge;
            int i = 0;
            while (i < edge && line[Breadth - edge + i] == frame[src + i * stride]) i++;
            edgeVotes.TryGetValue(coord, out int votes);
            if (i == edge) { edgeVotes[coord] = Math.Min(votes + 1, 1000); continue; }
            if (!quiet && votes > 0) { edgeVotes[coord] = votes - 1; continue; }
            for (; i < edge; i++) line[Breadth - edge + i] = frame[src + i * stride];
            edgeVotes[coord] = 1;
        }
    }

    private static bool IsSolid(int[] row)
    {
        int pixel = row[row.Length / 2];
        for (int i = 0; i < row.Length; i++)
            if (row[i] != pixel) return false;
        return true;
    }

    private (int Start, int End) VisibleBody()
    {
        int start = low, end = high;
        int firstVisible = position + head.Length, lastVisible = position + Depth - foot.Length;
        // 只裁首帧之外、回弹后刚好离开视口的一段纯色；仍在屏幕里的空行属于页面。
        if (firstVisible > low && firstVisible <= head.Length && IsSolid(rows[low]))
        {
            int at = low + 1;
            while (at < firstVisible && IsSolid(rows[at])) at++;
            if (at == firstVisible) start = at;
        }
        if (lastVisible < high && lastVisible >= Depth - foot.Length && IsSolid(rows[high - 1]))
        {
            int at = high - 1;
            while (at > lastVisible && IsSolid(rows[at - 1])) at--;
            if (at == lastVisible) end = at;
        }
        return (start, end);
    }

    internal Bitmap Render(int previewWidth = 0, int previewHeight = 0)
    {
        bool full = previewWidth == 0;
        var body = chosen != null && full ? VisibleBody() : (low, high);
        int length = chosen == null ? height : head.Length + body.Item2 - body.Item1 + foot.Length;
        int w = Horizontal ? length : width, h = Horizontal ? height : length;
        double factor = full ? 1 : Math.Min(1, Math.Min((double)previewWidth / w, (double)previewHeight / h));
        var image = new Bitmap(Math.Max(1, (int)(w * factor)), Math.Max(1, (int)(h * factor)), PixelFormat.Format32bppRgb);
        var bits = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            int[] GetLine(int at) => at < head.Length ? head[at] : at >= length - foot.Length ?
                foot[at - length + foot.Length] : rows[body.Item1 + at - head.Length];
            var xs = Enumerable.Range(0, image.Width).Select(x => (int)((long)x * w / image.Width)).ToArray();
            var columns = Horizontal ? xs.Select(GetLine).ToArray() : null;
            var buffer = new int[image.Width];
            for (int y = 0; y < image.Height; y++)
            {
                int sy = (int)((long)y * h / image.Height);
                int[] line = buffer;
                if (chosen == null && full) { Marshal.Copy(first!, sy * width, bits.Scan0 + y * bits.Stride, width); continue; }
                if (columns != null)
                    for (int x = 0; x < line.Length; x++) line[x] = columns[x][sy];
                else if (chosen == null)
                    for (int x = 0; x < line.Length; x++) line[x] = first![sy * width + xs[x]];
                else if (full) line = GetLine(sy);
                else
                {
                    var source = GetLine(sy);
                    for (int x = 0; x < line.Length; x++) line[x] = source[xs[x]];
                }
                Marshal.Copy(line, 0, bits.Scan0 + y * bits.Stride, line.Length);
            }
        }
        finally { image.UnlockBits(bits); }
        return image;
    }
}
