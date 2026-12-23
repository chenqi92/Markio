<img src="design/brand/icon-light-256.png" width="96" alt="Markio">

# Markio

本地优先的 Markdown 知识库。每一篇都是你自己文件夹里的一个 `.md` 文件，换别的软件也打得开。

这里是 2.0，还没有发布：每个平台都用它自己的语言和控件来写，不套网页，也没有共用的底层库。1.x（Tauri）不再往下做，发布过的最后一版是 [v1.2.0](https://github.com/chenqi92/Markio/tree/v1.2.0)，后来没发布的改动停在 [7b2ae4e](https://github.com/chenqi92/Markio/tree/7b2ae4e)。

## 进度

| 平台 | 用什么写 | 现在 |
| --- | --- | --- |
| iPhone、iPad、iPhone Duo、Mac | Swift，SwiftUI + TextKit 2 | 写作、书架、搜索、待办、同步、手写、导出都有了，Mac 上直接测，手机和平板在模拟器上测 |
| Android | Kotlin，Compose | 同样这些都有了，还没上真机 |
| Windows | C#，WinUI 3 | 同样这些都有了，能编译，还没在真的 Windows 上走过 |
| 服务端 | Go，一个文件 | 公开文集、访客搜索和提问、几台设备同步都有了 |

## 要做成什么样

- **边写边排**：记号写完就收起来，光标移回去又露出来，存下来的始终是原文
- **能当编辑器用**：双击 `.md` 就开，公式、流程图、代码都排好，能看源码、能专注写，导出 PDF 和网页（先在苹果上）
- **几处文档一个书架**：文件夹、iCloud 云盘、WebDAV、S3 放在一起看、一起搜，写回各自原来的地方
- **多台设备一起改**：能合的自动合，合不上的两份都留着，由你来选
- **手写**：Apple Pencil 和各种触控笔写在页面里，存成普通的 SVG，别处也看得到，回来还能接着写；在 iPhone、iPad 上写的字搜得到
- **不怕改错删错**：以前的版本挑一版放回来，删掉的在回收站里，几个平台放在同一个地方
- **选几本给别人看**：挑好的文集变成网页，访客能搜、能问，答案带着出处；没写到的记下来，等你补一篇
- **八套主题**：原生、纸墨、稿纸、青瓷、蓝晒、器材、书衣、高对比，书架上的封面跟着主题换画法，公开的网页也用同一套

## 目录

```
apple/     iPhone、iPad、Mac 客户端
  App/       界面
  Core/      文字引擎和资料库，纯 Swift，可以在 Linux 上测试
android/   安卓客户端
  app/       界面
  core/      文字引擎和资料库，纯 Kotlin
windows/   Windows 客户端
  App/       界面
  Core/      文字引擎、资料库和排版，在哪个系统上都能测
  Preview/   用 Uno 把同一份界面在 Linux、Mac 上开起来看
server/    服务端，纯 Go，编出来只有一个文件
design/    各平台读同一份主题、封面、字体和图标
dialect/   Markdown 写法用例，各平台的实现都要通过
```

## 编译

### 苹果

需要 Xcode 27 和 [XcodeGen](https://github.com/yonaskolb/XcodeGen)，最低支持 iOS 18、macOS 15。

```sh
cd apple
xcodegen generate
open Markio.xcodeproj
```

```sh
swift test --package-path apple/Core    # 文字引擎和资料库
xcodebuild test -project apple/Markio.xcodeproj -scheme Markio -destination 'platform=iOS Simulator,name=iPhone 17'
xcodebuild test -project apple/Markio.xcodeproj -scheme MarkioMac -destination 'platform=macOS'
```

### 安卓

需要 JDK 21 和安卓 SDK 37，最低支持 Android 8。

```sh
cd android
./gradlew :app:assembleDebug
```

### Windows

需要 .NET 10，最低支持 Windows 10 2004。

```sh
cd windows
dotnet test Tests
dotnet run --project App        # 在 Windows 上
dotnet run --project Preview    # 在 Linux、Mac 上看界面
```

### 服务端

需要 Go 1.26。怎么放到自己的服务器上，见 [server/README.md](server/README.md)。

```sh
cd server
go run . -docs ~/文档库 -data ~/markio-数据
go test ./...
```

## 其他

[隐私](docs/PRIVACY.md) · [反馈](docs/SUPPORT.md)
