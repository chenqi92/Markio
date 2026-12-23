using System.Reflection;
using Xunit.Sdk;

namespace Markio.Tests.Library;

/// <summary>两样东西两两搭配，给的是各有几种。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class CombinatorialDataAttribute(int first, int second) : DataAttribute
{
    public override IEnumerable<object[]> GetData(MethodInfo test) =>
        from one in Enumerable.Range(0, first) from other in Enumerable.Range(0, second) select (object[])[one, other];
}
