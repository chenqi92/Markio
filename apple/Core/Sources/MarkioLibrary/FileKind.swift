extension FileNode.Kind {
    /// 叫这个名字的文件是哪一种，还没有文件的时候也能问。
    public static func of(_ name: String) -> Self { Self(file: name) }
}
