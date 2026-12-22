using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class SpanTests
{
    [Fact]
    public void 含头不含尾()
    {
        var span = new Span(2, 5);
        Assert.True(span.Contains(2));
        Assert.False(span.Contains(5));
        Assert.Equal(3, span.Length);
    }
}
