using System.Globalization;

namespace Markio;

/// <summary>同步记录：每趟一行，下面是一个个文件。</summary>
internal sealed partial class Ledger
{
    private const string Diary = """
        CREATE TABLE IF NOT EXISTS passes (id INTEGER PRIMARY KEY, at INTEGER NOT NULL, until INTEGER, taken INTEGER, sent INTEGER, removed INTEGER, moved INTEGER, failed INTEGER, why TEXT);
        CREATE TABLE IF NOT EXISTS steps (pass INTEGER NOT NULL, kind INTEGER NOT NULL, path TEXT NOT NULL, why TEXT);
        CREATE INDEX IF NOT EXISTS steps_pass ON steps (pass);
        """;

    /// <summary>留这么久、这么多趟。</summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromDays(30);
    public const int MostPasses = 2_000;

    /// <summary>另起一行，顺手把太老的清掉。</summary>
    public long Begin(DateTimeOffset at) => db.Transaction(() =>
    {
        db.Run("INSERT INTO passes (at, taken, sent, removed, moved, failed) VALUES (?1, 0, 0, 0, 0, 0)", at);
        var id = db.LastId;
        db.Run("DELETE FROM steps WHERE pass IN (SELECT id FROM passes WHERE at < ?1 OR id <= ?2)", at - Remembered, id - MostPasses);
        db.Run("DELETE FROM passes WHERE at < ?1 OR id <= ?2", at - Remembered, id - MostPasses);
        return id;
    });

    public void Note(long pass, IEnumerable<SyncStep> steps)
    {
        foreach (var step in steps) db.Run("INSERT INTO steps VALUES (?1, ?2, ?3, ?4)", pass, (long)step.Kind, step.Path, step.Why);
    }

    public void Tally(SyncPass pass) => db.Run("UPDATE passes SET until = ?2, taken = ?3, sent = ?4, removed = ?5, moved = ?6, failed = ?7, why = ?8 WHERE id = ?1",
        pass.Id, pass.Until, pass.Taken, pass.Sent, pass.Removed, pass.Moved, pass.Failed, pass.Why);

    public void Until(long pass, DateTimeOffset date) => db.Run("UPDATE passes SET until = ?2 WHERE id = ?1", pass, date);

    private const string PassColumns = "id, at, until, taken, sent, removed, moved, failed, why";

    /// <summary>新的在前。</summary>
    /// <param name="before">只要比这一趟早的。</param>
    public List<SyncPass> Passes(int most, long? before = null) =>
        db.Rows($"SELECT {PassColumns} FROM passes WHERE id < ?1 ORDER BY id DESC LIMIT ?2", ReadPass, before ?? long.MaxValue, (long)most);

    private static SyncPass ReadPass(Database.Row row) => new(row.Long(0), row.Date(1) ?? DateTimeOffset.MinValue)
    {
        Until = row.Date(2), Taken = row.Int(3), Sent = row.Int(4), Removed = row.Int(5), Moved = row.Int(6), Failed = row.Int(7), Why = row.Maybe(8),
    };

    public List<SyncStep> Steps(long pass) => db.Rows("SELECT kind, path, why FROM steps WHERE pass = ?1 ORDER BY rowid", row => new SyncStep((StepKind)row.Int(0), row.Text(1), row.Maybe(2)), pass);
}

/// <summary>对一个文件做了什么。</summary>
public enum StepKind : byte
{
    /// <summary>收进来了。</summary>
    Taken,

    /// <summary>传过去了。</summary>
    Sent,

    /// <summary>对面删了，这里的进了回收站。</summary>
    Trashed,

    /// <summary>这里删了，对面跟着删了。</summary>
    Removed,

    /// <summary>改了名、挪了地方。</summary>
    Moved,

    /// <summary>合不上，这里的另存了一份。</summary>
    Split,

    /// <summary>没同步成。</summary>
    Failed,

    /// <summary>只发的时候，对面多出来、改过的，没有拿也没有盖。</summary>
    Left,

    /// <summary>附件先没有取。</summary>
    Later,

    /// <summary>说一声的别的事。</summary>
    Said,
}

/// <param name="Why">为什么，改名的是现在叫什么。</param>
public sealed record SyncStep(StepKind Kind, string Path, string? Why = null);

/// <summary>做过事、或者没做成的一趟。</summary>
/// <param name="Id">拿它去问里面的一个个文件。</param>
public sealed record SyncPass(long Id, DateTimeOffset Date)
{
    /// <summary>后来一直到这时候都是同一个原因没成。</summary>
    public DateTimeOffset? Until { get; init; }
    public int Taken { get; init; }
    public int Sent { get; init; }

    /// <summary>两边删掉的一共几个。</summary>
    public int Removed { get; init; }
    public int Moved { get; init; }
    public int Failed { get; init; }

    /// <summary>没成的原因。都成了的是空的。</summary>
    public string? Why { get; init; }

    public bool DidWork => Taken + Sent + Removed + Moved > 0;

    /// <summary>一句话：收 3，传 1，删 1。</summary>
    public string Summary
    {
        get
        {
            var parts = ((string, int)[])[("收", Taken), ("传", Sent), ("删", Removed), ("改名", Moved)];
            var words = string.Join("，", parts.Where(one => one.Item2 > 0).Select(one => $"{one.Item1} {one.Item2} 个"));
            return Why is null ? words : words.Length == 0 ? Why : $"{words}，{Why}";
        }
    }
}

/// <summary>
/// 一趟里做了什么，边做边记。攒一批才落一次盘，别的什么都没做、原因也和上次一样的，一个字都不写。
/// </summary>
/// <param name="hidden">不能写进记录的：账号、令牌。</param>
internal sealed class Journal(Ledger ledger, Func<DateTimeOffset> now, Func<IEnumerable<string>> hidden)
{
    private const string LastFact = "complaint";
    private const int Batch = 200;

    // 先拿账本的锁，再拿这一把，反过来会互相等着。
    private readonly Lock gate = new();
    private readonly List<SyncStep> waiting = [];
    private long since;

    /// <summary>正写着的这一趟，只在账本的事务里动。</summary>
    private SyncPass? current;

    public void Add(StepKind kind, string path, string? why = null)
    {
        why = why is null ? null : Clean(why);
        bool isDue;
        lock (gate)
        {
            if (waiting.Count == 0) since = System.Diagnostics.Stopwatch.GetTimestamp();
            waiting.Add(new SyncStep(kind, path, why));
            isDue = waiting.Count >= Batch || System.Diagnostics.Stopwatch.GetElapsedTime(since) > TimeSpan.FromSeconds(1);
        }
        if (isDue) Flush();
    }

    /// <summary>攒着的落盘。</summary>
    public void Flush()
    {
        lock (gate) if (waiting.Count == 0) return;
        // 记不上不能连累同步。
        Passing.Try(() => ledger.Together(Write));
    }

    /// <summary>单独取了一个，不在哪一趟里。</summary>
    public void Close()
    {
        Flush();
        Passing.Try(() => ledger.Together(() => current = null));
    }

    private void Write()
    {
        List<SyncStep> all;
        lock (gate)
        {
            all = [.. waiting];
            waiting.Clear();
        }
        if (all.Count == 0) return;
        Open();
        current = Counted(current!, all);
        ledger.Note(current.Id, all);
        ledger.Tally(current);
    }

    private void Open()
    {
        if (current is not null) return;
        var date = now();
        current = new SyncPass(ledger.Begin(date), date);
    }

    private static SyncPass Counted(SyncPass pass, List<SyncStep> all) => pass with
    {
        Taken = pass.Taken + all.Count(step => step.Kind == StepKind.Taken), Sent = pass.Sent + all.Count(step => step.Kind == StepKind.Sent),
        Removed = pass.Removed + all.Count(step => step.Kind is StepKind.Trashed or StepKind.Removed), Moved = pass.Moved + all.Count(step => step.Kind == StepKind.Moved),
        Failed = pass.Failed + all.Count(step => step.Kind == StepKind.Failed),
    };

    /// <summary>这一趟完了。</summary>
    /// <param name="why">整处没成的原因。</param>
    /// <param name="troubles">一个个没成的。</param>
    public void End(string? why, IReadOnlyDictionary<string, string>? troubles = null) => Passing.Try(() =>
    {
        why = why is null ? null : Clean(why);
        List<SyncStep> failed = [.. (troubles ?? new Dictionary<string, string>()).OrderBy(one => one.Key, Paths.Sorting).Select(one => new SyncStep(StepKind.Failed, one.Key, Clean(one.Value)))];
        var complaint = why is null && failed.Count == 0 ? null : Digest.Hex(string.Join('\n', failed.Select(step => $"{step.Path}\t{step.Why}").Prepend(why ?? "")));
        var (last, isIdle) = (ledger.Fact(LastFact)?.Split(' '), current is null);
        lock (gate) isIdle &= waiting.Count == 0;
        var isSame = last is [var known, ..] ? known == complaint : complaint is null;
        // 什么都没做，原因也和上次一样：一个字都不写。
        if (isIdle && isSame) return;
        ledger.Together(() =>
        {
            if (!isSame) lock (gate) waiting.AddRange(failed);
            Write();
            if (complaint is not null)
            {
                Open();
                current = current! with { Why = why ?? $"{(failed.Count > 1 ? $"{failed.Count} 个" : $"“{Paths.Name(failed[0].Path)}”")}没同步成：{failed[0].Why}" };
                ledger.Tally(current);
            }
            if (isSame) return;
            // 上次说的那个原因，一直到这会儿。
            if (last is [_, var row] && long.TryParse(row, CultureInfo.InvariantCulture, out var id)) ledger.Until(id, now());
            ledger.SetFact(LastFact, complaint is null ? null : $"{complaint} {current!.Id.ToString(CultureInfo.InvariantCulture)}");
        });
        current = null;
    });

    /// <summary>服务器的原话、网址里也许带着账号，不能进记录。</summary>
    private string Clean(string text)
    {
        // 太短的换了反而把别的字弄花。
        foreach (var secret in hidden()) if (secret.Length > (secret.All(char.IsAscii) ? 2 : 1)) text = text.Replace(secret, "…", StringComparison.Ordinal);
        return Scrubbing.Clean(text);
    }
}

/// <summary>去掉一句话里像账号、令牌的。</summary>
internal static partial class Scrubbing
{
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=://)[^/@\s]+@|(?<=\b(?:bearer|basic|token)\s+)[A-Za-z0-9._~+/=-]{8,}|(?<=[?&](?:access_token|token|sig|signature|key|x-amz-[a-z-]+)=)[^&\s]+|\b(?:gh[pousr]_|github_pat_|glpat-|sl\.)[A-Za-z0-9_.-]+",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Marks();

    public static string Clean(string text) => Marks().Replace(text, "…");
}

/// <summary>整份记录写成文字。</summary>
internal static class SyncText
{
    public static string Of(string name, Ledger ledger)
    {
        var text = new System.Text.StringBuilder($"{name} 的同步记录\n");
        foreach (var pass in ledger.Passes(Ledger.MostPasses))
        {
            text.Append('\n').Append(At(pass.Date));
            if (pass.Until is { } until) text.Append(" 到 ").Append(At(until));
            text.Append("  ").Append(pass.Summary).Append('\n');
            foreach (var step in ledger.Steps(pass.Id)) text.Append("    ").Append(Of(step)).Append('\n');
        }
        return text.ToString();

        static string At(DateTimeOffset date) => date.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string Of(SyncStep step) => step.Kind switch
    {
        StepKind.Taken => $"收  {step.Path}",
        StepKind.Sent => $"传  {step.Path}",
        StepKind.Trashed => $"进回收站  {step.Path}",
        StepKind.Removed => $"对面也删了  {step.Path}",
        StepKind.Moved => $"改名  {step.Path} → {step.Why}",
        StepKind.Split => $"合不上，另存成  {step.Path}",
        StepKind.Failed => $"没成  {step.Path}：{step.Why}",
        StepKind.Left => $"没动  {step.Path}：{step.Why}",
        StepKind.Later => $"先没取  {step.Path}",
        _ => $"{step.Path}{(step.Why is null ? "" : $"：{step.Why}")}",
    };
}
