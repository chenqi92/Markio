import MarkioLibrary

/// 每一种文件用什么图标。
enum TreeSymbol {
    static func of(_ path: String) -> String { of(FileNode.Kind.of(path.split(separator: "/").last.map(String.init) ?? path)) }

    static func of(_ kind: FileNode.Kind) -> String {
        switch kind {
        case .folder: "folder"
        case .doc: "doc.text"
        case .text: "chevron.left.forwardslash.chevron.right"
        case .picture: "photo"
        case .other: "doc"
        }
    }
}
