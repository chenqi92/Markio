using System.Reflection;
using Xunit.Sdk;

namespace Markio.Tests.Library;

/// <summary>几样东西各种搭配都来一遍，给的是各有几种。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class CombinatorialDataAttribute(params int[] counts) : DataAttribute
{
    public override IEnumerable<object[]> GetData(MethodInfo test) =>
        counts.Aggregate((IEnumerable<object[]>)[[]], (all, count) => from one in all from next in Enumerable.Range(0, count) select (object[])[.. one, next]);
}
