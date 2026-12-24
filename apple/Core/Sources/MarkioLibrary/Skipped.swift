import Foundation

/// 哪些文件不管。规则和用例在 `dialect/skipped.json`，几端一样。
enum Skipped {
    private static let hidden: Set<String> = [
        "@eadir", "#recycle", "#snapshot", "@recycle", "@recently-snapshot", "$recycle.bin", "system volume information", "thumbs.db", "desktop.ini",
        "lost+found",
    ]
    private static let packages: Set<String> = ["node_modules", "__pycache__", "bower_components"]
    private static let products: Set<String> = [
        "build", "dist", "out", "target", "vendor", "pods", "carthage", "deriveddata", "venv", "env", "bin", "obj", "coverage",
    ]
    private static let projects: Set<String> = [
        "package.json", "cargo.toml", "go.mod", "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts", "pyproject.toml",
        "requirements.txt", "setup.py", "cmakelists.txt", "gemfile", "composer.json", "package.swift", "podfile", "pubspec.yaml",
    ]

    /// 系统和 NAS 自己留下的：不列，也不同步。
    static func hides(_ name: String) -> Bool { name.hasPrefix(".") || hidden.contains(name.lowercased()) }

    static func hides(path: String) -> Bool { path.split(separator: "/").contains { hides(String($0)) } }

    /// 随手就能再有的小文件。文件夹里只剩它们，就算是空的。
    static func isLitter(_ name: String) -> Bool { [".ds_store", "thumbs.db", "desktop.ini"].contains(name.lowercased()) }

    /// 代码工程里的依赖和产物：照样同步，只是不进书架和搜索。`paths` 要是一处来源里的全部文件，旁边有没有工程文件才看得出来。
    static func aside(_ paths: [String]) -> Set<String> {
        let folders = Dictionary(grouping: paths, by: Paths.folder)
        let above = folders.keys.map(steps)
        // 多数资料里没有叫这些名字的文件夹，那就不用一个个看是不是工程文件。
        var homes = Set<String>()
        for parent in Set(above.joined().filter { products.contains($0.name.lowercased()) }.map(\.parent)) {
            if folders[parent]?.contains(where: { isProject(Paths.name($0)) }) == true { homes.insert(parent) }
        }
        for (parent, name) in above.joined() where name.lowercased().hasSuffix(".xcodeproj") { homes.insert(parent) }
        return Set(folders.filter { folder, _ in
            steps(folder).contains { parent, name in
                let name = name.lowercased()
                return packages.contains(name) || products.contains(name) && homes.contains(parent)
            }
        }.flatMap(\.value))
    }

    private static func isProject(_ name: String) -> Bool {
        let name = name.lowercased()
        return projects.contains(name) || name.hasSuffix(".csproj") || name.hasSuffix(".sln")
    }

    /// 一级一级拆开：上面是哪个文件夹，这一级叫什么。
    private static func steps(_ folder: String) -> [(parent: String, name: String)] {
        var parent = ""
        return folder.split(separator: "/").map { part in
            defer { parent = Paths.join(parent, String(part)) }
            return (parent, String(part))
        }
    }
}
