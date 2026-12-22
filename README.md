<img src="design/brand/icon-light-256.png" width="96" alt="Markio">

# Markio

本地优先的 Markdown 知识库。每一篇都是你自己文件夹里的一个 `.md` 文件，换别的软件也打得开。

这个分支是 2.0：每个平台都用它自己的语言和控件来写，不套网页，也没有共用的底层库。1.x（Tauri）在 `main` 分支，照常发布。

## 进度

| 平台 | 用什么写 | 现在 |
| --- | --- | --- |
| iPhone、iPad、iPhone Duo、Mac | Swift，SwiftUI + TextKit 2 | 界面、主题、手写画布已有，文字引擎和资料库在写 |
| Android | Kotlin，Compose | 未开始 |
| Windows | C#，WinUI 3 | 未开始 |

## 要做成什么样

- **边写边排**：记号写完就收起来，光标移回去又露出来，存下来的始终是原文
- **几处文档一个书架**：文件夹、iCloud 云盘、WebDAV、S3 放在一起看、一起搜，写回各自原来的地方
- **多台设备一起改**：能合的自动合，合不上的两份都留着，由你来选
- **手写**：Apple Pencil 写在页面里，存成普通的 SVG，别处也看得到，回来还能接着写
- **八套主题**：原生、纸墨、稿纸、青瓷、蓝晒、器材、书衣、高对比，书架上的封面跟着主题换画法

## 目录

```
apple/     iPhone、iPad、Mac 客户端
  App/       界面
  Core/      文字引擎和资料库，纯 Swift，可以在 Linux 上测试
design/    各平台读同一份主题、封面和图标
dialect/   Markdown 写法用例，各平台的实现都要通过
```

## 编译

需要 Xcode 27 和 [XcodeGen](https://github.com/yonaskolb/XcodeGen)，最低支持 iOS 18、macOS 15。

```sh
cd apple
xcodegen generate
open Markio.xcodeproj
```

只测文字引擎和资料库：`swift test --package-path apple/Core`

## 其他

[隐私](docs/PRIVACY.md) · [反馈](docs/SUPPORT.md)
