using System.Numerics;
using System.Runtime.InteropServices;

namespace Markio.Chat;

/// <summary>每一段的意思算成的一串数，存在 <c>home/vectors.db</c>。都能重新算，坏了就扔掉重来。</summary>
/// <remarks>照内容记，不照哪一篇：改名、挪地方、撤销回来的都不用再算。</remarks>
internal sealed class Vectors(string file) : IDisposable
{
    private const int Layout = 1;

    private const string Schema = """
        CREATE TABLE about (key TEXT);
        CREATE TABLE vectors (hash INTEGER PRIMARY KEY, seen INTEGER, data BLOB)
        """;

    /// <summary>不在了的留几天，回收站里拿回来的、撤销回来的还用得上。</summary>
    private const int Days = 7;

    private readonly Lock gate = new();
    private Database? db;

    private static int Today => (int)(DateTimeOffset.UtcNow.UtcTicks / TimeSpan.TicksPerDay);

    private T Use<T>(Func<Database, T> work)
    {
        lock (gate)
        {
            try
            {
                return work(db ??= Database.Disposable(file, Layout, Schema));
            }
            catch (DatabaseFailure failure) when (!failure.IsPassing)
            {
                db?.Dispose();
                Database.Delete(file);
                db = null;
                return work(db = Database.Disposable(file, Layout, Schema));
            }
        }
    }

    private void Do(Action<Database> work) => Use(db =>
    {
        db.Transaction(() => work(db));
        return 0;
    });

    public void Dispose()
    {
        lock (gate)
        {
            db?.Dispose();
            db = null;
        }
    }

    /// <summary>全扔掉，文件也不留。</summary>
    public void Clear()
    {
        lock (gate)
        {
            Dispose();
            Database.Delete(file);
        }
    }

    /// <summary>这些数是谁算的。换了模型，以前的和现在的没法比，全都不要了。</summary>
    public void Belong(string key) => Do(db =>
    {
        if (db.Rows("SELECT key FROM about", row => row.Text(0)) is [var old] && old == key) return;
        db.Run("DELETE FROM vectors");
        db.Run("DELETE FROM about");
        db.Run("INSERT INTO about VALUES (?1)", key);
    });

    /// <summary>现在一共有这些段，哪些还没算过。顺手把很久不在了的扔掉。</summary>
    public HashSet<long> Missing(IReadOnlyCollection<long> now) => Use(db =>
    {
        var (missing, today) = (now.ToHashSet(), Today);
        db.Transaction(() =>
        {
            foreach (var (hash, seen) in db.Rows("SELECT hash, seen FROM vectors", row => (row.Long(0), row.Int(1))))
            {
                if (missing.Remove(hash))
                {
                    if (seen != today) db.Run("UPDATE vectors SET seen = ?2 WHERE hash = ?1", hash, today);
                }
                else if (today - seen > Days) db.Run("DELETE FROM vectors WHERE hash = ?1", hash);
            }
        });
        return missing;
    });

    /// <summary>有几段还没算过，只数一数。别的模型算的不作数，也不动它。</summary>
    public int Lacks(string key, IReadOnlyCollection<long> now) => Use(db =>
    {
        if (db.Rows("SELECT key FROM about", row => row.Text(0)) is not [var own] || own != key) return now.Count;
        var missing = now.ToHashSet();
        missing.ExceptWith(db.Rows("SELECT hash FROM vectors", row => row.Long(0)));
        return missing.Count;
    });

    /// <summary>一段都还没算成过。</summary>
    public bool IsBlank => Use(db => db.Rows("SELECT 1 FROM vectors WHERE length(data) > 0 LIMIT 1", _ => 0).Count == 0);

    /// <param name="all">空的一串是对面不肯算的那一段，记着，不一直去问。</param>
    public void Put(IEnumerable<(long Hash, float[] Vector)> all) => Do(db =>
    {
        foreach (var (hash, vector) in all) db.Run("INSERT OR REPLACE INTO vectors VALUES (?1, ?2, ?3)", hash, Today, Small(vector));
    });

    /// <summary>
    /// 和这一串最像的几段，像几成。都不怎么像的不给：总有一段是最像的，可是没写过就是没写过。
    /// </summary>
    /// <param name="key">这一串是谁算的。和存着的不是同一个就没法比。</param>
    public Dictionary<long, double> Near(string key, float[] vector, int most) => Use(db =>
    {
        if (db.Rows("SELECT key FROM about", row => row.Text(0)) is not [var own] || own != key) return [];
        var goal = Large(Small(vector));
        var all = db.Rows("SELECT hash, data FROM vectors", row => (Hash: row.Long(0), Like: Like(goal, row.Data(1)))).FindAll(one => one.Like is not null);
        if (all.Count == 0) return [];
        var middle = all.Average(one => one.Like!.Value);
        var spread = Math.Sqrt(all.Average(one => Math.Pow(one.Like!.Value - middle, 2)));
        // 各家算出来的高低不一样，和别的段比才看得出来；段太少的没得比，只看高低。
        var least = all.Count >= 30 ? Math.Max(0.25, middle + 2 * spread) : 0.45;
        return all.Where(one => one.Like >= least).OrderByDescending(one => one.Like).Take(most).ToDictionary(one => one.Hash, one => one.Like!.Value);
    });

    // 四个字节一个数压成一个字节，盘上、读的时候都省四分之三，先后几乎不变。

    internal static byte[] Small(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(one => (double)one * one));
        if (vector.Length == 0 || length is 0 or double.NaN or double.PositiveInfinity) return [];
        var step = vector.Max(Math.Abs) / length / 127;
        var data = new byte[4 + vector.Length];
        BitConverter.TryWriteBytes(data, (float)step);
        for (var at = 0; at < vector.Length; at++) data[4 + at] = (byte)(sbyte)Math.Round(vector[at] / length / step);
        return data;
    }

    private static float[] Large(byte[] data)
    {
        if (data.Length < 4) return [];
        var step = BitConverter.ToSingle(data);
        return [.. MemoryMarshal.Cast<byte, sbyte>(data.AsSpan(4)).ToArray().Select(one => one * step)];
    }

    /// <summary>空的是没法比。</summary>
    internal static double? Like(float[] goal, byte[] data)
    {
        if (goal.Length == 0 || data.Length != goal.Length + 4) return null;
        var own = MemoryMarshal.Cast<byte, sbyte>(data.AsSpan(4));
        var (sum, at) = (Vector<float>.Zero, 0);
        for (; at + Vector<sbyte>.Count <= own.Length; at += Vector<sbyte>.Count)
        {
            Vector.Widen(new Vector<sbyte>(own[at..]), out var low, out var high);
            Vector.Widen(low, out var one, out var two);
            Vector.Widen(high, out var three, out var four);
            var from = goal.AsSpan(at);
            sum += Vector.ConvertToSingle(one) * new Vector<float>(from) + Vector.ConvertToSingle(two) * new Vector<float>(from[Vector<float>.Count..])
                + Vector.ConvertToSingle(three) * new Vector<float>(from[(2 * Vector<float>.Count)..]) + Vector.ConvertToSingle(four) * new Vector<float>(from[(3 * Vector<float>.Count)..]);
        }
        var total = (double)Vector.Sum(sum);
        for (; at < own.Length; at++) total += own[at] * goal[at];
        return total * BitConverter.ToSingle(data);
    }
}
