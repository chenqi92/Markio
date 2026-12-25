# Markio Privacy Policy

Last updated: December 24, 2026

Markio is a local-first Markdown reader and writing app. Your notes, workspaces, history snapshots, local search indexes, and app preferences are stored on your device or in folders you choose.

## Data Markio Does Not Collect

Markio does not run advertising, tracking, telemetry, or analytics services. Markio does not operate a Markio cloud account, and the developer does not receive your notes, files, API keys, usage history, or search index.

## Data Stored On Your Device

Markio stores app settings, recently opened workspaces, UI state, document history snapshots, trash metadata, and local knowledge-base indexes on your device. API keys and service credentials are stored in the operating system keychain when possible.

## Optional Third-Party Services

Markio includes optional integrations that only run after you configure or invoke them:

- An AI provider that you choose and set up yourself: a hosted one such as OpenAI, Anthropic, Google Gemini or DeepSeek, Ollama on your own computer, or an address you enter. See "The Assistant" below.
- User-selected sync or storage providers such as WebDAV, S3-compatible storage, Dropbox, Google Drive, or Git remotes.
- Optional image upload or publishing workflows such as PicGo or WeChat-related tools.

When you use these integrations, the content you choose to send, plus the credentials needed for that provider, are transmitted directly to the selected third-party service according to that service's terms and privacy policy. The Markio developer does not receive or store that data.

## The Assistant

The assistant is off until you choose a provider and a model in settings. Until then nothing is sent to any AI provider. There is no Markio server in between: requests go from your device straight to the address you chose.

**When something is sent.** Only when you ask for it: you send a question, you pick one of the actions for selected text, you fetch the list of models, or you press the test button. Nothing is sent while you type, open, save, sync or search, unless you have turned on finding notes by meaning, described below. Before the first request with your text goes to an address, Markio names that address and waits for your confirmation. If you change the address, it asks again, and a key saved for the old address is not sent to the new one.

**What is sent, and to whom.** To the provider you chose, and to no one else:

- your question, and the earlier questions and answers of the same conversation;
- the text you selected, or the note, open tabs or notes you attached. The attached items are listed next to the question before you send it. When a note is too long, only part of it is sent and Markio tells you how much was left out;
- when you ask about a folder, a tag or the whole library: the passages that match your question best, with the names of the notes they come from;
- when you allow the assistant to look things up by itself: what it searches for and reads, limited to the folder, tag or library you attached. Each step is shown while it happens;
- only if you turn on finding notes by meaning, which is off by default: the text of all your notes, in small passages, and later the passages you change. This has its own confirmation; allowing questions to an address does not allow this. The provider returns numbers, and those are stored on your device. Sending stops when you press stop, or when you choose another provider or none; after a change of provider it does not start again until you have confirmed again. Turning the feature off deletes the numbers;
- the name of the model, and your API key for that provider, which the provider needs to accept the request;
- fetching the list of models sends only your key, and the test button sends only a short greeting.

As with any connection, the provider also sees your IP address. What it keeps and for how long is set by its own terms and privacy policy.

**What is never sent.** Account and password blocks in your notes are removed before anything leaves your device, and so are long strings that look like keys or tokens. Markio tells you how many places were left out. This check looks for known patterns, so a password written in the middle of an ordinary sentence may not be recognised. Handwriting, images and attachments, history snapshots, the recycle bin, the search index, your sync passwords and keys for other providers are not sent either.

**What is kept on your device.** Conversations are stored on this device until you delete them, together with the text that was sent with each question, so that you can ask again. The parts that were left out are not in that text, and passwords recognised in your own question are left out of what is stored too. Conversations are not synced and not sent anywhere except as described above. What you had typed but not yet sent, and what was attached, is kept the same way so that a window can come back as you left it. Conversations, those numbers and the addresses you confirmed are left out of cloud backups. API keys are stored in the operating system keychain or credential store, on this device only. Markio writes neither questions, answers nor keys to its logs.

**Changes to your notes.** The assistant cannot change a note by itself. It shows its suggestion, and nothing is written until you accept it. Accepted changes can be undone.

**Access for other AI apps on your computer.** On Mac and Windows you can let other AI apps on the same computer search and read your notes. This is off by default. When you turn it on, it only accepts connections from the same computer that present a secret token, it can only read, and account blocks and key-like strings are removed as above. What those apps then do with the text, including sending it to their own provider, is up to them. You can turn it off or replace the token at any time.

## Network Access

Markio uses network access only for features you enable, such as AI requests, sync/storage operations, update checks, OAuth flows, or image upload. A theme you choose may ask the operating system to download a font. Markio does not use network access for advertising or tracking.

## Your Controls

You can keep Markio fully local by not configuring network integrations. You can remove API keys or disconnect providers from Markio settings, delete single conversations, and you can delete local app data from your device using standard macOS storage locations.

## Contact

For privacy or support questions, open an issue at:

https://github.com/chenqi92/Markio-Support/issues

---

# Markio 隐私政策

最后更新：2026 年 12 月 24 日

Markio 是一款本地优先的 Markdown 阅读与写作应用。你的笔记、工作区、历史快照、本地搜索索引和应用偏好设置会保存在你的设备或你选择的文件夹中。

## Markio 不收集的数据

Markio 不运行广告、跟踪、遥测或分析服务。Markio 不提供 Markio 云账号，开发者不会接收你的笔记、文件、API Key、使用历史或搜索索引。

## 保存在设备上的数据

Markio 会在你的设备上保存应用设置、最近打开的工作区、界面状态、文档历史快照、回收站元数据和本地知识库索引。API Key 和服务凭据会尽可能保存在操作系统钥匙串中。

## 可选第三方服务

Markio 包含一些可选集成，只有在你配置或主动使用时才会运行：

- 你自己选定并设置好的一家 AI 服务：OpenAI、Anthropic、Google Gemini、DeepSeek 这样的在线服务，你自己电脑上的 Ollama，或者你填的地址。见下面的“助手”。
- WebDAV、S3 兼容存储、Dropbox、Google Drive 或 Git 远端等用户选择的同步/存储服务。
- PicGo、微信公众号相关工具等可选图片上传或发布流程。

当你使用这些集成时，你选择发送的内容以及对应服务需要的凭据会直接传输到你选择的第三方服务，并受该第三方服务的条款和隐私政策约束。Markio 开发者不会接收或存储这些数据。

## 助手

在设置里选好服务和模型之前，助手是关着的，不会往任何 AI 服务发东西。中间没有 Markio 的服务器：请求从你的设备直接发到你选的地址。

**什么时候发。** 只在你要它做事的时候：你发出一个问题，对选中的字用了一项助手的功能，拉取模型名单，或者点了“试一下”。打字、打开、保存、同步、搜索的时候都不发，除非你打开了下面说的“意思相近的也找得到”。第一次把你的文字发往某个地址之前，Markio 会写明是哪个地址，等你点头。换了地址会再问一次，给原来那个地址存的密钥也不会发到新的地址。

**发什么，发给谁。** 只发给你选的那一家，不发给别人：

- 你的问题，以及同一段对话里前面的问答；
- 你选中的字，或者你带上的那一篇、开着的几篇、另外挑的笔记。带了什么，发之前就列在问题旁边。太长的只发一部分，没发多少会写明；
- 问的是一个文件夹、一个标签或者整个库时：和问题最相关的几段原文，以及它们出自哪几篇；
- 你允许助手自己查找时：它搜的词和读到的内容，不超出你带上的那个文件夹、标签或者库。每一步都写在界面上；
- 只有你打开了“意思相近的也找得到”（默认关着）：全部笔记的文字，一小段一小段地发，以后改了哪段再发哪段。这一项单独问你，答应过往那个地址提问的不算。对方回的是一串数，存在你的设备上。按了停、换了一家或者选了不用，就停止发送；换过一家的，要重新问过你才会再发；关掉这一项，那些数就删掉；
- 模型的名字，以及你在这一家的 API Key，对方要凭它才肯答；
- 拉取模型名单只带密钥，“试一下”只发一句问候。

和任何网络连接一样，对方也看得到你的 IP 地址。对方留下什么、留多久，由它自己的条款和隐私政策决定。

**什么永远不发。** 笔记里的账号和密码块在离开设备之前就去掉，像密钥、令牌的长串也去掉，去掉了几处会写明。这一步认的是固定的样子，混在普通句子里的密码不一定认得出来。手写、图片和附件、历史快照、回收站、搜索索引、同步用的密码、别家的密钥也都不发。

**留在设备上的。** 对话存在这台设备上，直到你删掉，每一句当时带着发出去的文字也一起存着，方便你再问一遍，那些文字里没发出去的几处不会存，你自己打在问题里、认得出来的密码也不会存；对话不同步，除了上面说的以外不发到任何地方。打了还没发的话、当时带着什么，也这样存着，窗口再打开时照原样放回来。对话、换算出来的那些数、你点过头的地址，都不进云备份。API Key 存在操作系统的钥匙串或凭据库里，只在这台设备上。问题、回答和密钥都不写进日志。

**改你的笔记。** 助手自己改不了笔记。它只给出建议，你点了才写进去，写进去的能撤销。

**让电脑上别的 AI 软件查笔记。** 在 Mac 和 Windows 上，你可以让同一台电脑上别的 AI 软件搜索和阅读你的笔记。默认关着。打开以后，只接受本机的、带着保密令牌的连接，只能看不能改，账号块和像密钥的长串同样去掉。那些软件拿到文字以后做什么，包括发给它们自己的服务，由它们决定。你随时可以关掉，或者换一个令牌。

## 网络访问

Markio 只会为你启用的功能使用网络访问，例如 AI 请求、同步/存储操作、更新检查、OAuth 流程或图片上传。你选的主题可能会让操作系统下载一种字体。Markio 不会将网络访问用于广告或跟踪。

## 你的控制权

如果不配置网络集成，你可以完全以本地方式使用 Markio。你可以在 Markio 设置中移除 API Key 或断开服务，可以逐段删除对话，也可以通过 macOS 标准存储位置删除本地应用数据。

## 联系方式

隐私或支持问题可在这里提交：

https://github.com/chenqi92/Markio-Support/issues
