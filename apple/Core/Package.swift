// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "MarkioCore",
    platforms: [.iOS(.v18), .macOS(.v15)],
    products: [.library(name: "MarkioCore", targets: ["MarkioText", "MarkioLibrary", "MarkioAssist"])],
    targets: [
        // 文字：解析、样子、按键、链接。只算，不碰磁盘。
        .target(name: "MarkioText"),
        // 资料库：文件夹、目录、搜索、历史、同步。
        .target(name: "MarkioLibrary", dependencies: ["MarkioText", "CZlib", .target(name: "CSQLite", condition: .when(platforms: [.linux]))]),
        // 接模型：清洗、收发、打分找段落、对话、工具。没有界面。
        .target(name: "MarkioAssist", dependencies: ["MarkioText", "MarkioLibrary"]),
        // 苹果系统自带 SQLite 模块，别处用这个。
        .systemLibrary(name: "CSQLite"),
        // 系统的 zlib，解 git 的包要知道一段压缩的在哪里结束。
        .systemLibrary(name: "CZlib"),
        .testTarget(name: "MarkioTextTests", dependencies: ["MarkioText"]),
        .testTarget(name: "MarkioLibraryTests", dependencies: ["MarkioLibrary"]),
        .testTarget(name: "MarkioAssistTests", dependencies: ["MarkioAssist", "MarkioLibrary"]),
    ]
)
