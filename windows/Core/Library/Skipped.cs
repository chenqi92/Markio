namespace Markio;

/// <summary>哪些文件不管。规则和用例在 <c>dialect/skipped.json</c>，几端一样，名字都不分大小写。</summary>
internal static class Skipped
{
    private static readonly HashSet<string> Hidden = Names(
        "@eaDir", "#recycle", "#snapshot", "@Recycle", "@Recently-Snapshot", "$RECYCLE.BIN", "System Volume Information", "Thumbs.db", "desktop.ini", "lost+found");
    private static readonly HashSet<string> Litter = Names(".DS_Store", "Thumbs.db", "desktop.ini");
    private static readonly HashSet<string> Packages = Names("node_modules", "__pycache__", "bower_components");
    private static readonly HashSet<string> Products = Names("build", "dist", "out", "target", "vendor", "Pods", "Carthage", "DerivedData", "venv", "env", "bin", "obj", "coverage");
    private static readonly HashSet<string> Projects = Names(
        "package.json", "Cargo.toml", "go.mod", "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts", "pyproject.toml",
        "requirements.txt", "setup.py", "CMakeLists.txt", "Gemfile", "composer.json", "Package.swift", "Podfile", "pubspec.yaml");

    private static HashSet<string> Names(params ReadOnlySpan<string> names) => new(names.ToArray(), StringComparer.OrdinalIgnoreCase);

    /// <summary>系统和 NAS 自己留下的：不列，也不同步。</summary>
    public static bool Hides(string name) => name.StartsWith('.') || Hidden.Contains(name);

    public static bool HidesPath(string path) => path.Split('/').Any(Hides);

    /// <summary>随手就能再有的小文件。文件夹里只剩它们，就算是空的。</summary>
    public static bool IsLitter(string name) => Litter.Contains(name);

    /// <summary>代码工程里的依赖和产物：照样同步，只是不进书架和搜索。</summary>
    /// <param name="paths">要是一处来源里的全部文件，旁边有没有工程文件才看得出来。</param>
    public static HashSet<string> Aside(IEnumerable<string> paths)
    {
        var folders = paths.ToLookup(Paths.Folder, Paths.It);
        var homes = Paths.Set();
        foreach (var files in folders)
        {
            if (files.Any(path => IsProject(Paths.Name(path)))) homes.Add(files.Key);
            // Xcode 的工程是个文件夹。
            foreach (var level in Levels(files.Key)) if (EndsWith(level, ".xcodeproj")) homes.Add(Paths.Folder(level));
        }
        return Paths.Set(folders.Where(files => Levels(files.Key).Any(IsAside)).SelectMany(files => files));

        bool IsAside(string folder) => Paths.Name(folder) is var name && (Packages.Contains(name) || Products.Contains(name) && homes.Contains(Paths.Folder(folder)));
    }

    private static bool IsProject(string name) => Projects.Contains(name) || EndsWith(name, ".csproj") || EndsWith(name, ".sln");

    private static bool EndsWith(string name, string end) => name.EndsWith(end, StringComparison.OrdinalIgnoreCase);

    /// <summary>这个文件夹和它上面的每一级。</summary>
    private static IEnumerable<string> Levels(string folder)
    {
        for (var at = folder; at.Length > 0; at = Paths.Folder(at)) yield return at;
    }
}
