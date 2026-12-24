using Markio.Writing;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Automation.Text;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Span = Markio.Text.Span;

namespace Markio.Ui;

internal static partial class Platform
{
    /// <summary>正文的文本框。</summary>
    public sealed partial class Box : RichEditBox
    {
        /// <summary>收着的账号块在哪几段。它们还在文本框里，只是不显示，念的时候要换掉。</summary>
        public Func<IReadOnlyList<Span>> Secrets { get; init; } = () => [];

        protected override AutomationPeer OnCreateAutomationPeer() => new Reader(this);
    }

    /// <summary>屏幕阅读器从这里读正文。没有账号块的时候，全是系统自己的那一套。</summary>
    private sealed partial class Reader(Box box) : RichEditBoxAutomationPeer(box)
    {
        protected override object GetPatternCore(PatternInterface pattern)
        {
            var own = base.GetPatternCore(pattern);
            return pattern is PatternInterface.Text or PatternInterface.Text2 && own is ITextProvider text && box.Secrets().Count > 0 ? new Covered(text, box.Secrets) : own;
        }
    }

    private sealed partial class Covered(ITextProvider own, Func<IReadOnlyList<Span>> secrets) : ITextProvider, ITextProvider2
    {
        private Range Wrap(ITextRangeProvider range) => new(range, own, secrets);

        private ITextRangeProvider[] Wrap(ITextRangeProvider[]? ranges) => [.. (ranges ?? []).Select(Wrap)];

        public ITextRangeProvider DocumentRange => Wrap(own.DocumentRange);
        public SupportedTextSelection SupportedTextSelection => own.SupportedTextSelection;

        public ITextRangeProvider[] GetSelection() => Wrap(own.GetSelection());

        public ITextRangeProvider[] GetVisibleRanges() => Wrap(own.GetVisibleRanges());

        public ITextRangeProvider RangeFromChild(IRawElementProviderSimple child) => Wrap(own.RangeFromChild(child));

        public ITextRangeProvider RangeFromPoint(Point place) => Wrap(own.RangeFromPoint(place));

        public ITextRangeProvider? RangeFromAnnotation(IRawElementProviderSimple annotation) => own is ITextProvider2 more ? Wrap(more.RangeFromAnnotation(annotation)) : null;

        public ITextRangeProvider? GetCaretRange(out bool isActive)
        {
            isActive = false;
            return own is ITextProvider2 more ? Wrap(more.GetCaretRange(out isActive)) : null;
        }
    }

    /// <summary>一段字。除了念出来的字，别的都问系统。</summary>
    private sealed partial class Range(ITextRangeProvider own, ITextProvider whole, Func<IReadOnlyList<Span>> secrets) : ITextRangeProvider
    {
        private static ITextRangeProvider Bare(ITextRangeProvider range) => range is Range mine ? mine.Inside : range;

        private ITextRangeProvider Inside => own;

        public string GetText(int most)
        {
            var words = own.GetText(-1);
            // 从开头到这里有几个字，就是它在第几个字。
            var before = whole.DocumentRange;
            before.MoveEndpointByRange(TextPatternRangeEndpoint.End, own, TextPatternRangeEndpoint.Start);
            var safe = Cloak.Cover(words, before.GetText(-1).Length, secrets());
            return most >= 0 && safe.Length > most ? safe[..most] : safe;
        }

        public ITextRangeProvider Clone() => new Range(own.Clone(), whole, secrets);

        public bool Compare(ITextRangeProvider other) => own.Compare(Bare(other));

        public int CompareEndpoints(TextPatternRangeEndpoint end, ITextRangeProvider other, TextPatternRangeEndpoint otherEnd) => own.CompareEndpoints(end, Bare(other), otherEnd);

        public void ExpandToEnclosingUnit(TextUnit unit) => own.ExpandToEnclosingUnit(unit);

        public ITextRangeProvider? FindAttribute(int id, object value, bool isBackward) => own.FindAttribute(id, value, isBackward) is { } found ? new Range(found, whole, secrets) : null;

        /// <summary>账号块里的找不到。</summary>
        public ITextRangeProvider? FindText(string words, bool isBackward, bool ignoresCase) =>
            own.FindText(words, isBackward, ignoresCase) is { } found && new Range(found, whole, secrets) is var range && !range.GetText(-1).Contains(Cloak.Mask, StringComparison.Ordinal) ? range : null;

        public object GetAttributeValue(int id) => own.GetAttributeValue(id);

        public void GetBoundingRectangles(out double[] boxes) => own.GetBoundingRectangles(out boxes);

        public IRawElementProviderSimple GetEnclosingElement() => own.GetEnclosingElement();

        public int Move(TextUnit unit, int count) => own.Move(unit, count);

        public int MoveEndpointByUnit(TextPatternRangeEndpoint end, TextUnit unit, int count) => own.MoveEndpointByUnit(end, unit, count);

        public void MoveEndpointByRange(TextPatternRangeEndpoint end, ITextRangeProvider other, TextPatternRangeEndpoint otherEnd) => own.MoveEndpointByRange(end, Bare(other), otherEnd);

        public void Select() => own.Select();

        public void AddToSelection() => own.AddToSelection();

        public void RemoveFromSelection() => own.RemoveFromSelection();

        public void ScrollIntoView(bool isAtTop) => own.ScrollIntoView(isAtTop);

        public IRawElementProviderSimple[] GetChildren() => own.GetChildren();
    }
}
