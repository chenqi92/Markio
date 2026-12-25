import Foundation
@testable import MarkioLibrary
import Testing

#if os(macOS) || os(Linux)
extension RealCloud {
    @Suite struct CloudTests {
        @Test(arguments: [true, false]) func 传上去再取下来一个字不差(_ isOne: Bool) async throws {
            let server = FakeCloud(isOne: isOne)
            let one = Rig(server), two = Rig(server, name: "手机")
            try one.put([
                "茶.md": "春茶\n",
                "读书/a & b # 100% c.md": "带怪字的\n",
                "读书/深/𠮷.md": "四个字节的\n",
                "空的.md": "",
            ])
            try one.disk.put(noise(70_000), "图/草图.bin")
            try await one.fine()
            try await two.fine()
            sameCloud(server, one, two)
            #expect(try Data(contentsOf: two.disk.file("图/草图.bin")) == noise(70_000))
            #expect(server.all.count == 5)

            try two.put(["茶.md": "春茶一两\n", "空的.md": "不空了\n"])
            try FileManager.default.removeItem(at: two.disk.file("读书/深/𠮷.md"))
            try await two.fine()
            try await one.fine()
            sameCloud(server, one, two)
            #expect(one.disk.text("茶.md") == "春茶一两\n" && one.disk.text("空的.md") == "不空了\n" && server.all.count == 4)

            try one.put(["茶.md": ""])
            try await one.fine()
            try await two.fine()
            #expect(two.disk.text("茶.md") == "")
            sameCloud(server, one, two)
        }

        @Test(arguments: [true, false]) func 两边本来就一样的附件不用取(_ isOne: Bool) async throws {
            let server = FakeCloud(isOne: isOne)
            let one = Rig(server), two = Rig(server, name: "手机")
            try await two.fine()
            for at in 0..<8 {
                let pic = noise(4_000, UInt64(at + 1))
                try one.disk.put(pic, "图/\(at).png")
                try two.disk.put(pic, "图/\(at).png")
            }
            try one.put(["茶.md": "春茶\n"])
            try two.put(["茶.md": "春茶\n"])
            try await one.fine()
            server.forgetRequests()
            try await two.fine()
            #expect(server.requests.count(where: FakeCloud.isRead) == (isOne ? 1 : 0))
            #expect(server.requests.count(where: FakeCloud.isWrite) == 0)
            sameCloud(server, one, two)
        }

        @Test(arguments: [true, false]) func 改名认得出来不用再传一遍(_ isOne: Bool) async throws {
            let (server, one, two) = try await fiveCloud(isOne)
            try one.disk.put(noise(5_000), "图.png")
            try await one.fine()
            try await two.fine()
            server.forgetRequests()

            try one.move("0.md", "读书/岩茶.md")
            try one.move("图.png", "读书/图.png")
            try two.put(["0.md": (two.disk.text("0.md") ?? "") + "手机上加的\n"])
            try await one.fine()
            #expect(server.requests.count(where: FakeCloud.isMove) == 2)
            #expect(server.requests.count(where: FakeCloud.isWrite) == 0)
            #expect(server.requests.count(where: FakeCloud.isRemoval) == 0)

            server.forgetRequests()
            try await two.fine()
            #expect(server.requests.count(where: FakeCloud.isRead) == 0)
            #expect(two.disk.text("读书/岩茶.md") == words(0..<6) + "手机上加的\n")
            #expect(try two.folder.trashed().isEmpty)
            try await one.fine()
            sameCloud(server, one, two)
            #expect(server.all.count == 6)
        }

        @Test(arguments: [true, false], [false, true]) func 对面给一夹改名里面的跟着走(_ isOne: Bool, _ isDeep: Bool) async throws {
            let server = FakeCloud(isOne: isOne)
            let one = Rig(server)
            for at in 0..<8 { try one.disk.put(words(at * 10..<(at * 10 + 6)), "旧/里面/\(at).md") }
            try one.disk.put("不动的\n", "别的.md")
            try await one.fine()

            try one.disk.put((one.disk.text("旧/里面/3.md") ?? "") + "还没传的\n", "旧/里面/3.md")
            server.move("旧", isDeep ? "归档/新" : "新")
            server.forgetRequests()
            try await one.fine()
            #expect(try one.folder.trashed().isEmpty)
            sameCloud(server, one)
            #expect(server.all.count == 9)
            #expect(server.all["\(isDeep ? "归档/" : "")新/里面/3.md"] == words(30..<36) + "还没传的\n")
        }

        @Test func 整夹挪进来挪出去() async throws {
            let server = FakeCloud(isOne: true)
            let one = Rig(server)
            try one.put(["茶.md": "春茶\n"])
            try await one.fine()
            for at in 0..<6 { server.putOutside("旅行", "\(at).md", "第 \(at) 天\n") }
            try await one.fine()
            #expect(one.disk.all().count == 1)

            server.move("旅行", "旅行", fromOutside: server.other)
            try await one.fine()
            sameCloud(server, one)
            #expect(one.disk.all().count == 7)

            server.move("旅行", "旅行", outside: server.other)
            let report = try await one.sync(approving: true)
            #expect(report.held.count == 6 && one.disk.all().count == 7)
            try await one.fine()
            sameCloud(server, one)
            #expect(try one.folder.trashed().count == 6)
        }

        @Test(arguments: [true, false]) func 删了进回收站空了的文件夹也不留(_ isOne: Bool) async throws {
            let (server, one, two) = try await fiveCloud(isOne)
            try one.put(["深/里/一.md": "一\n"])
            try await one.fine()
            try await two.fine()
            try FileManager.default.removeItem(at: one.disk.file("深/里/一.md"))
            try await one.fine()
            #expect(server.requests.count(where: FakeCloud.isRemoval) == 1)
            try await two.fine()
            #expect(try two.folder.trashed().map(\.path) == ["深/里/一.md"])
            #expect(!FileManager.default.fileExists(atPath: two.disk.file("深").path(percentEncoded: false)))
            sameCloud(server, one, two)
        }

        @Test(arguments: [true, false]) func 对面整夹删了改过的留下来(_ isOne: Bool) async throws {
            let (server, one, _) = try await fiveCloud(isOne)
            try one.put(["深/一.md": "一\n", "深/二.md": "二\n"])
            try await one.fine()
            try await one.fine()
            try one.put(["深/二.md": "二，改过了\n"])
            server.delete("深")
            try await one.fine()
            #expect(try one.folder.trashed().map(\.path) == ["深/一.md"])
            sameCloud(server, one)
            #expect(server.all["深/二.md"] == "二，改过了\n")

            try await one.fine()
            server.delete("深")
            try await one.sync(approving: true)
            try await one.fine()
            server.put("三\n", "深/三.md")
            server.forgetRequests()
            try await one.fine()
            sameCloud(server, one)
            #expect(server.all.count == 6 && server.requests.count(where: FakeCloud.isRead) == 1)
        }

        @Test(arguments: [true, false]) func 资料库挑文件夹新建与连接(_ isOne: Bool) async throws {
            let server = FakeCloud(isOne: isOne)
            let home = Scratch(), secrets = Secrets()
            let library = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
            let root: Place.Origin = isOne ? .onedrive(.init()) : .dropbox(.init())
            let topFolders = try await library.folders(in: root, secret: server.secret)
            #expect(topFolders.map(\.name).contains("笔记"))

            let created = try await library.makeFolder(" 新资料 ", in: root, secret: server.secret)
            #expect(created.name == "新资料")
            let place = try await library.addRemote(name: "云端", origin: created.origin, secret: server.secret)
            _ = try await library.create(in: place.id, folder: "", name: "首篇", text: "你好\n")
            try await library.refresh(place.id)
            #expect(await library.status(of: place.id).trouble == nil)

            let inside = try await library.makeFolder("子夹", in: place.origin, place: place.id)
            let listedInside = try await library.folders(in: place.origin, place: place.id)
            #expect(listedInside.contains(inside))
            await library.stop()
        }
    }
}
#endif
