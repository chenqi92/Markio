using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class DiffTests
{
    /// <summary>一样短的改法有好几种，每台设备要挑同一种，不然合出来的不一样。</summary>
    [Theory]
    [InlineData("aaba", "bba", "0-2:0-1"), InlineData("ba", "aaa", "0-1:0-2"), InlineData("b", "cbeab", "0-0:0-4"), InlineData("fcc", "bbc", "0-2:0-2")]
    [InlineData("bbea", "eea", "0-2:0-1")]
    public void 一样短的改法总挑同一种(string old, string now, string spots) =>
        Assert.Equal(spots, string.Join(' ', Difference.Between([.. old], [.. now], EqualityComparer<char>.Default)
            .Select(it => $"{it.Old.Start}-{it.Old.End}:{it.New.Start}-{it.New.End}")));

    [Fact]
    public void 照着改得到新的那一份()
    {
        var dice = new Dice(13);
        for (var round = 0; round < 3_000; round++)
        {
            var (old, now) = (Some(), Some());
            var (output, at) = (new List<int>(), 0);
            foreach (var change in Difference.Between(old, now, EqualityComparer<int>.Default))
            {
                output.AddRange(old[at..change.Old.Start]);
                output.AddRange(now[change.New.Start..change.New.End]);
                at = change.Old.End;
            }
            output.AddRange(old[at..]);
            Assert.Equal(now, output);
        }

        List<int> Some() => [.. Enumerable.Range(0, dice.Roll(0, 12)).Select(_ => dice.Roll(0, 3))];
    }
}
