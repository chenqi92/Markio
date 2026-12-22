namespace Markio.Text;

/// <summary>Myers 的算法，省内存的那种：找出最短改法正中间的一处，两头剩下的各自再找，直到找完。</summary>
/// <remarks>
/// 一样短的改法有好几种，挑哪一种会影响合并的结果，每台设备必须挑得一样。这里的次序和比较（先走大的 <c>k</c>，一样远就算删）不能随手改，
/// 别的端是同一套。
/// </remarks>
internal sealed class Myers
{
    private readonly int[] a;
    private readonly int[] b;
    private readonly int middle;

    /// <summary>从左上往右下，斜线 <c>k</c> 上最远走到了 <c>a</c> 的第几项。</summary>
    private readonly int[] ahead;

    /// <summary>从右下往左上，斜线 <c>c</c> 上最远退到了 <c>b</c> 的第几项。</summary>
    private readonly int[] back;

    public bool[] IsGone { get; }
    public bool[] IsNew { get; }

    /// <summary>还没比的一块：<c>a</c> 的 <paramref name="Left"/> 到 <paramref name="Right"/>，对 <c>b</c> 的 <paramref name="Top"/> 到 <paramref name="Bottom"/>。</summary>
    private readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public int Delta => Right - Left - Bottom + Top;
    }

    public Myers(int[] a, int[] b)
    {
        (this.a, this.b, middle) = (a, b, a.Length + b.Length + 1);
        (IsGone, IsNew) = (new bool[a.Length], new bool[b.Length]);
        (ahead, back) = (new int[middle * 2 + 1], new int[middle * 2 + 1]);
        var boxes = new Stack<Box>([new Box(0, 0, a.Length, b.Length)]);
        while (boxes.TryPop(out var next))
        {
            var box = Trimmed(next);
            if (box.Left == box.Right || box.Top == box.Bottom)
            {
                IsGone.AsSpan(box.Left, box.Right - box.Left).Fill(true);
                IsNew.AsSpan(box.Top, box.Bottom - box.Top).Fill(true);
                continue;
            }
            var found = Search(box);
            boxes.Push(new Box(found.Right, found.Bottom, box.Right, box.Bottom));
            boxes.Push(new Box(box.Left, box.Top, found.Left, found.Top));
        }
    }

    private Box Trimmed(Box box)
    {
        var (left, top, right, bottom) = box;
        while (left < right && top < bottom && a[left] == b[top]) (left, top) = (left + 1, top + 1);
        while (left < right && top < bottom && a[right - 1] == b[bottom - 1]) (right, bottom) = (right - 1, bottom - 1);
        return new Box(left, top, right, bottom);
    }

    /// <summary>两头一起走，碰上的那一步记下来，返回这一步连同它后面一样的那些。</summary>
    private Box Search(Box box)
    {
        ahead[middle + 1] = box.Left;
        back[middle + 1] = box.Bottom;
        var isOdd = box.Delta % 2 != 0;
        for (var depth = 0; ; depth++)
        {
            if ((Forward(box, depth, isOdd) ?? Backward(box, depth, !isOdd)) is { } found) return found;
        }
    }

    private Box? Forward(Box box, int depth, bool canMeet)
    {
        for (var k = depth; k >= -depth; k -= 2)
        {
            var (low, high) = (ahead[middle + k - 1], ahead[middle + k + 1]);
            var isInsertion = k == -depth || k != depth && low < high;
            var left = isInsertion ? high : low;
            var x = isInsertion ? left : left + 1;
            var y = box.Top + x - box.Left - k;
            var top = isInsertion ? y - 1 : y;
            while (x < box.Right && y < box.Bottom && a[x] == b[y]) (x, y) = (x + 1, y + 1);
            ahead[middle + k] = x;
            var c = k - box.Delta;
            if (!canMeet || c <= -depth || c >= depth || y < back[middle + c]) continue;
            if (isInsertion) IsNew[top] = true;
            else IsGone[left] = true;
            return new Box(left, top, x, y);
        }
        return null;
    }

    private Box? Backward(Box box, int depth, bool canMeet)
    {
        for (var c = depth; c >= -depth; c -= 2)
        {
            var (low, high) = (back[middle + c - 1], back[middle + c + 1]);
            var isInsertion = c != -depth && (c == depth || low <= high);
            var bottom = isInsertion ? low : high;
            var k = c + box.Delta;
            var y = isInsertion ? bottom - 1 : bottom;
            var x = box.Left + y - box.Top + k;
            var right = isInsertion ? x : x + 1;
            var (row, column) = (y, x);
            while (x > box.Left && y > box.Top && a[x - 1] == b[y - 1]) (x, y) = (x - 1, y - 1);
            back[middle + c] = y;
            if (!canMeet || k < -depth || k > depth || x > ahead[middle + k]) continue;
            if (isInsertion) IsNew[row] = true;
            else IsGone[column] = true;
            return new Box(x, y, right, bottom);
        }
        return null;
    }
}
