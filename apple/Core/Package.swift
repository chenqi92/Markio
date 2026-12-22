// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "MarkioCore",
    platforms: [.iOS(.v18), .macOS(.v15)],
    products: [.library(name: "MarkioCore", targets: ["MarkioCore"])],
    targets: [
        // 由 apple/scripts/build-core.sh 生成，不进版本库。
        .binaryTarget(name: "MarkioFFI", path: "MarkioFFI.xcframework"),
        .target(
            name: "MarkioCore",
            dependencies: ["MarkioFFI"],
            // 生成的代码还没有跟上 Swift 6 的并发检查。
            swiftSettings: [.swiftLanguageMode(.v5)],
            linkerSettings: [.linkedLibrary("c++")]
        ),
    ]
)
