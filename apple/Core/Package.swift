// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "MarkioCore",
    platforms: [.iOS(.v18), .macOS(.v15)],
    products: [.library(name: "MarkioCore", targets: ["MarkioText", "MarkioLibrary"])],
    targets: [
        // 文字：解析、样子、按键、链接。只算，不碰磁盘。
        .target(name: "MarkioText"),
        // 资料库：文件夹、目录、搜索、历史、同步。
        .target(name: "MarkioLibrary", dependencies: ["MarkioText", .target(name: "CSQLite", condition: .when(platforms: [.linux]))]),
        // 苹果系统自带 SQLite 模块，别处用这个。
        .systemLibrary(name: "CSQLite"),
        .testTarget(name: "MarkioTextTests", dependencies: ["MarkioText"]),
        .testTarget(name: "MarkioLibraryTests", dependencies: ["MarkioLibrary"]),
    ]
)
