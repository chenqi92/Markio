import MarkioLibrary

/// 第一次打开时放进去的一篇，写法都在里面，照着改就会了。
enum Welcome {
    static func write(to library: Library, in place: Place.ID) async throws {
        _ = try await library.create(in: place, folder: "", name: "从这里开始", text: text)
    }

    private static let text = """
    # 从这里开始

    写下来的每一篇，都是文件夹里的一个 Markdown 文件。换别的软件也能打开，不想用了，文件还在。

    ## 边写边排

    打 `#` 加空格是标题，`-` 加空格是列表。写完一行，记号自己收起来；光标移回去，它又露出来。**加粗**、==划重点==、`代码` 都是这样。

    - [ ] 点一下方框，这件事就做完了
    - [ ] 打 `[[` 可以连到另一篇，对方改了名，这里跟着改

    > [!tip] 贴一张图
    > 复制图片，在这里粘贴，图会放进旁边的“附件”文件夹。

    ## 你的文档在哪里，就从哪里看

    | 来源 | 怎么加 |
    | --- | --- |
    | 这台设备、iCloud 云盘 | 打开文件夹 |
    | NAS、坚果云 | WebDAV |
    | 对象存储 | S3 |

    几处放在同一个书架上，一起搜，写回各自原来的地方。
    """
}
