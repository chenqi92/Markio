import XCTest

/// 一篇文档里把各种写法都排一遍，改排版时对着看。
@MainActor
final class PageTests: XCTestCase {
    private static let sample = """
    # 数据库备份与恢复

    先停写，再找最近的一份**全量**，然后按时间补增量。恢复完要*核对行数*，再放流量进来，用 `pg_restore --jobs 4` 会快很多。相关的看[[值班表]]和 [官方说明](https://example.com/a)。

    - 全量在 NAS 的 `backup/full` 里，每天 02:00 一份
    - 增量每 10 分钟一段
      - 异地那份晚一天
      - ==先看校验值==再用
    1. 停掉写入
    2. 挂上备份盘

    - [x] 核对异地那份的校验值
    - [ ] 把恢复演练排进一月

    > 恢复不是把文件拷回去，是把业务带回来。

    > [!warning] 不要在原库上试
    > 新开一个实例，恢复完再切过去。

    ```sql
    select count(*) from orders
    where created_at > now() - interval '1 day';
    ```

    | 步骤 | 谁来做 | 用时 |
    | :-- | :-: | --: |
    | 停写 | 值班 | 2 分钟 |
    | 恢复全量 | 值班 | 40 分钟 |

    | 现象 | 多半是什么原因 | 先做什么，做完再看下一步 |
    | --- | --- | --- |
    | 连不上 | 端口没开，或者证书过期了 | 看防火墙，再看证书的日期 |

    结束。

    """

    func testEveryKind() throws {
        continueAfterFailure = false
        let home = URL(filePath: NSTemporaryDirectory()).appending(path: "markio-\(UUID().uuidString)")
        let environment = ProcessInfo.processInfo.environment
        let app = XCUIApplication()
        app.launchEnvironment["MARKIO_HOME"] = home.path(percentEncoded: false)
        app.launchArguments += ["-skin", environment["SKIN"] ?? "native", "-shade", environment["SHADE"] ?? "light"]
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 15))
        app.terminate()

        // 放在欢迎那篇旁边，像别的软件写进来的。
        let files = home.appending(path: "files")
        let welcome = try XCTUnwrap(FileManager.default.enumerator(at: files, includingPropertiesForKeys: nil)?.compactMap { $0 as? URL }.first { $0.pathExtension == "md" })
        try Self.sample.write(to: welcome.deletingLastPathComponent().appending(path: "写法.md"), atomically: true, encoding: .utf8)
        app.launch()
        let row = app.staticTexts["数据库备份与恢复"].firstMatch
        XCTAssertTrue(row.waitForExistence(timeout: 15))
        row.tap()
        let page = app.textViews["page"]
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        for part in ["上", "中", "下"] {
            let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
            (shot.name, shot.lifetime) = (part, .keepAlways)
            add(shot)
            page.swipeUp(velocity: .slow)
            sleep(1)
        }
    }
}
