using Markio.Text;
using Markio.Writing;

namespace Markio.Tests.Writing;

/// <summary>假的源码那一面：自己照着改一份字，和编辑器手里的对得上才对。</summary>
internal sealed class CodePaper(Editor editor) : ICodeSurface
{
    public string Text { get; private set; } = "";
    public Carets Carets { get; private set; } = Carets.At(0);
    public Span? Shown { get; private set; }
    private int top;

    public int Top { get => top; set => (top, IsPut) = (value, false); }

    public bool IsPut { get; private set; }
    public int Most { get; init; } = int.MaxValue;
    public int Refolds { get; private set; }
    public (IReadOnlyList<Span> Ranges, int? Now) Marks { get; private set; } = ([], null);

    public void Renew() => Text = editor.Draft.Text;

    public void Rewrite(IReadOnlyList<TextEdit> edits, Carets carets)
    {
        foreach (var edit in edits) Text = Text[..edit.Range.Start] + edit.Text + Text[edit.Range.End..];
        Carets = carets;
    }

    public void Hold(Carets carets) => Carets = carets;

    public void Show(Span range) => Shown = range;

    public void Refold() => Refolds++;

    public void Mark(IReadOnlyList<Span> ranges, int? now) => Marks = (ranges, now);

    public void Turn(int goal) => (top, IsPut) = (Math.Min(goal, Most), true);

    /// <summary>一个字一个字地打。</summary>
    public void Type(string words)
    {
        foreach (var rune in words.EnumerateRunes()) editor.Act(rune.Value == '\n' ? CaretAction.Enter : new CaretAction.Type(rune.ToString()));
    }

    public void Choose(params Span[] ranges) => editor.Hold(new Carets(ranges));
}
