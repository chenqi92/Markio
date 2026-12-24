using System.Globalization;
using System.Text;

namespace Markio;

/// <summary>git 说话用的分包：四位十六进制的长度，连这四个字节一起算，后面跟着内容。</summary>
internal static class Packets
{
    /// <summary>没有内容的三种：结束、分段、回应到此为止。</summary>
    public enum Mark { End, Split, Close }

    /// <param name="Mark">空的就是有内容的。</param>
    public readonly record struct Packet(Mark? Mark, ReadOnlyMemory<byte> Data)
    {
        /// <summary>当一行字看，末尾的换行不算内容。</summary>
        public string Line => Encoding.UTF8.GetString(Data.Span).TrimEnd('\n');
    }

    /// <summary>一包最多装这么多。</summary>
    public const int Most = 65_516;

    /// <summary>断在半截、长度不对的都要报错，不能当成到头了。</summary>
    public static List<Packet> Read(ReadOnlyMemory<byte> bytes) => Scan(bytes) is (var all, true) ? all : throw new Trouble(TroubleCode.BadServer, "服务器的回应不完整");

    /// <summary>读到哪里算哪里，说一声是不是都读通了。</summary>
    public static (List<Packet> All, bool IsWhole) Scan(ReadOnlyMemory<byte> bytes)
    {
        var all = new List<Packet>();
        for (var at = 0; at < bytes.Length;)
        {
            if (at + 4 > bytes.Length || !int.TryParse(bytes.Span.Slice(at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size)) return (all, false);
            if (size < 4)
            {
                if (size == 3) return (all, false);
                all.Add(new Packet((Mark)size, default));
                at += 4;
                continue;
            }
            if (at + size > bytes.Length) return (all, false);
            all.Add(new Packet(null, bytes.Slice(at + 4, size - 4)));
            at += size;
        }
        return (all, true);
    }

    /// <summary>一行一包，末尾带换行。</summary>
    public static void Line(this Stream output, string text) => output.Pack(Encoding.UTF8.GetBytes(text + "\n"));

    public static void Pack(this Stream output, ReadOnlySpan<byte> data)
    {
        output.Write(Encoding.ASCII.GetBytes((data.Length + 4).ToString("x4", CultureInfo.InvariantCulture)));
        output.Write(data);
    }

    public static void Put(this Stream output, Mark mark) => output.Write(Encoding.ASCII.GetBytes($"000{(int)mark}"));
}
