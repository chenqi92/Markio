namespace Markio;

public enum FileKind : byte { Folder, Doc, Text, Picture, Other }

/// <summary>文件树里的一行：一个文件夹，或者一个文件。</summary>
/// <param name="Path">在来源里的位置，用 <c>/</c> 隔开。</param>
public sealed record FileNode(string Path, FileKind Kind)
{
    public long Size { get; init; }

    /// <summary>文件夹的说不准，都是很久以前。</summary>
    public DateTimeOffset Modified { get; init; }

    /// <summary>是哪一篇文档。文件夹、别的文件、还没读到的没有。</summary>
    public DocId? Doc { get; init; }

    /// <summary>云盘里的，还没下载到这台电脑上。</summary>
    public bool IsAway { get; init; }

    /// <summary>同步的来源里有、还没取到这台设备上的附件，用 <see cref="ILibrary.Fetch(string, PlaceId, IProgress{Fetched}?, CancellationToken)"/> 取。大小说不上来的是负的。</summary>
    public bool IsLater { get; init; }

    /// <summary>代码工程里的依赖和产物：在树里，不进书架和搜索。</summary>
    internal bool IsAside { get; init; }

    /// <summary>显示的名字。<c>.md</c> 不带扩展名，别的带。</summary>
    public string Name { get; } = Kind == FileKind.Doc ? ShownName(Path) : Paths.Name(Path);

    public string Folder => Paths.Folder(Path);

    public string File => Paths.Name(Path);

    internal static FileNode Of(Folder.Item item) => new(item.Path, KindOf(item.Path)) { Size = item.Size, Modified = item.Modified, IsAway = item.IsAway, IsLater = item.IsLater };

    internal static string ShownName(string path) => Paths.IsDoc(path) && Paths.Extension(path).Length == 2 ? Paths.Stem(path) : Paths.Name(path);

    /// <summary>叫这个名字的文件是哪一种，还没有文件的时候也能问。规则和用例在 <c>dialect/tree.json</c>，几端一样。</summary>
    public static FileKind KindOf(string path)
    {
        var extension = Paths.Extension(path);
        if (Paths.IsDoc(path)) return FileKind.Doc;
        if (Pictures.Contains(extension)) return FileKind.Picture;
        return Words.Contains(extension) || Files.Contains(Paths.Name(path)) ? FileKind.Text : FileKind.Other;
    }

    private static HashSet<string> Listed(string names) => new(names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Pictures = Listed("png jpg jpeg jpe gif webp heic heif avif bmp tif tiff svg ico icns jxl");

    private static readonly HashSet<string> Words = Listed("""
        txt text log json jsonc json5 jsonl ndjson yaml yml toml ini cfg conf config cnf properties env csv tsv xml xsd xsl xslt html htm xhtml css scss
        sass less js mjs cjs jsx ts mts cts tsx vue svelte astro py pyi ipynb rb php go mod sum swift kt kts cs java scala groovy gradle c h cc cpp cxx hh
        hpp hxx inl m mm rs zig sh bash zsh fish bat cmd ps1 psm1 sql r jl lua pl pm dart ex exs erl hrl hs ml mli fs fsx vb clj cljs lisp el scm vim asm
        s tex sty cls bib rst adoc asciidoc org textile opml srt vtt ass lrc diff patch proto graphql gql tf tfvars hcl nix cmake mk make dockerfile
        example sample template tmpl lock plist strings entitlements storyboard xib pbxproj xcconfig sln csproj props targets resx xaml reg inf desktop
        service ics vcf po pot
        """);

    private static readonly HashSet<string> Files = Listed("""
        makefile dockerfile containerfile jenkinsfile vagrantfile procfile rakefile gemfile podfile cartfile fastfile appfile brewfile justfile caddyfile
        license licence copying notice readme changelog authors contributors todo news install version codeowners hosts
        """);
}
