using Markio.Text;

namespace Markio.Writing;

/// <summary>
/// 源码那一面的键盘和输入法。字是自己画的，打字靠光标那里一个看不见的系统输入框：它里面多了什么，这里就写进原文什么。
/// 输入法、听写、表情面板都只认系统的输入框，所以不自己接。只在界面线程上用。
/// </summary>
public sealed class CodeInput(Editor editor)
{
    /// <summary>框里已经看过的字。</summary>
    private string seen = "";

    /// <summary>这一阵从框里第几个字开始，前面的早写过了、还没来得及清掉；它对着原文哪里。</summary>
    private int basis, start;

    /// <summary>几个光标时，没打完的字先不写，定下来再一起写到每个光标那里。</summary>
    private bool isWaiting;

    /// <summary>没打完的字在原文哪里，底下画一条线。</summary>
    public Span? Composing { get; private set; }

    /// <summary>几个光标时没打完的字，画在主光标那里。</summary>
    public string? Floating { get; private set; }

    /// <summary>输入法开始拼了。</summary>
    public void Begin()
    {
        if (editor.IsLocked) return;
        isWaiting = editor.Carets.All.Count > 1;
        editor.IsComposing = true;
        (basis, start) = (seen.Length, editor.Selected.Start);
        if (isWaiting) Floating = "";
        else Composing = Span.At(start);
    }

    /// <summary>框里现在是这些字。</summary>
    public void Heard(string now)
    {
        if (now == seen) return;
        if (editor.IsLocked)
        {
            seen = now;
            return;
        }
        if (isWaiting)
        {
            (seen, Floating) = (now, Rest(now));
            return;
        }
        var head = seen.AsSpan().CommonPrefixLength(now);
        if (head > 0 && char.IsHighSurrogate(seen[head - 1])) head--;
        if (editor.IsComposing)
        {
            // 开头那几个是早写过的，输入法不会去动；真动了也不跟，免得改到别处。
            head = Math.Clamp(head, Math.Min(basis, now.Length), now.Length);
            // 头一下连选中的一起换掉。
            var range = seen.Length <= basis ? editor.Selected : new Span(start + head - basis, start + seen.Length - basis);
            editor.Wrote(range, now[head..]);
            (seen, Composing) = (now, new Span(start, start + Math.Max(0, now.Length - basis)));
            return;
        }
        if (seen.Length == 0) (basis, start) = (0, editor.Selected.Start);
        // 平常打的只会往后添；框自己改了这一阵里前面的，照改的换。
        if (head == seen.Length) editor.Act(new CaretAction.Type(now[head..]));
        else if (head >= basis) editor.Wrote(new Span(start + head - basis, start + seen.Length - basis), now[head..]);
        seen = now;
    }

    private string Rest(string now) => now[Math.Min(basis, now.Length)..];

    /// <summary>输入法拼完了，或者不要了。框里最后的字可能随后才来，等到 <see cref="Settle"/> 才算数。</summary>
    public void End()
    {
        editor.IsComposing = false;
        Composing = null;
    }

    /// <summary>这一阵打完了，框要清空。返回要不要清。</summary>
    public bool Settle(string last)
    {
        if (editor.IsComposing) return false;
        if (isWaiting)
        {
            (isWaiting, Floating) = (false, null);
            if (Rest(last) is { Length: > 0 } words) editor.Act(new CaretAction.Type(words));
        }
        else if (last != seen) Heard(last);
        (seen, basis) = ("", 0);
        return last.Length > 0;
    }

    /// <summary>光标挪到别处去了，没拼完的不要了。</summary>
    public void Forget() => (isWaiting, Floating, Composing) = (false, null, null);
}
