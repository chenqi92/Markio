using Xunit;

namespace Markio.Tests.Model;

public class HoldingTests
{
    [Fact]
    public void 按住的回车_换了地方就不要了()
    {
        var (card, page, held) = (new object(), new object(), new Holding());
        Assert.False(held.Drops(isRepeat: false, card));
        Assert.False(held.Drops(isRepeat: true, card));
        // 换上以后焦点回到正文，还按着的不能把选着的字换成空行。
        Assert.True(held.Drops(isRepeat: true, page));
        Assert.True(held.Drops(isRepeat: true, page));
        // 松开再按，才是给正文的；在正文里按住照样一行一行地来。
        held.Rest();
        Assert.False(held.Drops(isRepeat: false, page));
        Assert.False(held.Drops(isRepeat: true, page));
    }

    [Fact]
    public void 在对话框里按下去的_关掉以后也不要()
    {
        var (page, held) = (new object(), new Holding());
        Assert.True(held.Drops(isRepeat: true, page));
        Assert.True(held.Drops(isRepeat: true, null));
        Assert.False(held.Drops(isRepeat: false, page));
    }
}
