namespace Markio;

/// <summary>网盘上的一个文件夹。往里看、选中了去连，用的都是 <paramref name="Origin"/>。</summary>
public sealed record CloudFolder(string Name, Origin Origin);

/// <summary>连上之前能一层一层点着挑文件夹的。</summary>
internal interface IBrowsing
{
    /// <summary>这一层里有哪些文件夹。</summary>
    Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel);

    Task<CloudFolder> MakeFolder(string name, CancellationToken cancel);
}

/// <summary>能挂着等它说变了的。</summary>
internal interface IListening
{
    /// <summary>列过一遍，有得等了。</summary>
    bool IsReady { get; }

    /// <summary>等到变了、等久了都会回来。</summary>
    /// <returns>变了没有；下次再问之前要歇多久。</returns>
    Task<(bool HasChanged, TimeSpan Pause)> Listen(CancellationToken cancel);
}
