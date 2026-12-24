using Markio.Text;

namespace Markio.Chat;

public enum ContrastKind { Same, Gone, Fresh }

/// <summary>旧字新字对着标：没变的、去掉的、换上的，照读的先后排。</summary>
public static class Contrast
{
    public readonly record struct Piece(string Text, ContrastKind Kind);

    /// <summary>先一行行地比，变了的几行里再一个词一个词地比。</summary>
    public static IReadOnlyList<Piece> Of(string old, string now)
    {
        var (before, after) = (Lines(old), Lines(now));
        var (output, at) = (new List<Piece>(), 0);
        foreach (var change in Merge.Changes(before, after))
        {
            Put(string.Concat(before[at..change.Old.Start]), ContrastKind.Same);
            Closely(string.Concat(before[change.Old.Start..change.Old.End]), string.Concat(after[change.New.Start..change.New.End]));
            at = change.Old.End;
        }
        Put(string.Concat(before[at..]), ContrastKind.Same);
        return output;

        void Closely(string gone, string fresh)
        {
            var (one, two) = (Merge.Pieces(gone), Merge.Pieces(fresh));
            var changes = Merge.Changes(one, two);
            var kept = one.Sum(it => it.Length) - changes.Sum(change => one[change.Old.Start..change.Old.End].Sum(it => it.Length));
            // 变了一大半的，一句里夹着划掉的和新的反而看不清，旧的整段放前面，新的整段放后面。
            if (kept * 5 < Math.Max(gone.Length, fresh.Length) * 2)
            {
                Put(gone, ContrastKind.Gone);
                if (gone.Length > 0 && fresh.Length > 0 && !gone.EndsWith('\n')) Put("\n", ContrastKind.Gone);
                Put(fresh, ContrastKind.Fresh);
                return;
            }
            var from = 0;
            foreach (var change in changes)
            {
                Put(string.Concat(one[from..change.Old.Start]), ContrastKind.Same);
                Put(string.Concat(one[change.Old.Start..change.Old.End]), ContrastKind.Gone);
                Put(string.Concat(two[change.New.Start..change.New.End]), ContrastKind.Fresh);
                from = change.Old.End;
            }
            Put(string.Concat(one[from..]), ContrastKind.Same);
        }

        void Put(string text, ContrastKind kind)
        {
            if (text.Length == 0) return;
            if (output.Count > 0 && output[^1].Kind == kind) output[^1] = output[^1] with { Text = output[^1].Text + text };
            else output.Add(new Piece(text, kind));
        }
    }

    /// <summary>含换行符。</summary>
    private static List<string> Lines(string text)
    {
        var (lines, start) = (new List<string>(), 0);
        while (start < text.Length)
        {
            var end = text.IndexOf('\n', start) is >= 0 and var stop ? stop + 1 : text.Length;
            lines.Add(text[start..end]);
            start = end;
        }
        return lines;
    }
}
