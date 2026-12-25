# 假的对面

几端的同步测试连它，不连真的服务。Git 由真的 `git http-backend` 接待，OneDrive 和 Dropbox 照官方文档写，文档说不收的它也不收。

```sh
go run . -at 127.0.0.1:8099
```

起来后在标准输出写一行 JSON，`at` 是地址。

| 请求 | 做什么 |
| --- | --- |
| `POST /new?kind=git&format=sha256` | 要一处新的，互不相干。`kind` 还有 `onedrive`、`dropbox`。回 `name` 和 `at`。后面还能写下面的开关。写错名字、写了别家的、开关写成 `1` 和 `0` 以外的，都回 400，不会悄悄当成没开 |
| `POST /{name}/fault` | 让下一次对得上的请求出错：`method`、`path`（地址里有这几个字）、`status`、`headers`、`body`、`lose`（做成了但不给回音）、`cut`（只给前几个字节）、`wait`、`skip`、`times` |
| `POST /{name}/lag?times=1` | 接下来几次拿着列完的标记问变了什么，都当成刚才那几下还没听说。从头列的、列到一半的不受影响，也不算次数 |
| `GET /{name}/asked` | 问过些什么，问完清掉 |
| `GET /{name}/leaks` | 令牌送错了地方的有哪几次，问完清掉。每条测试最后都该是空的 |

Git 的地址是 `{at}/notes.git`，密码是 `T1`；另两家的令牌也是 `T1`，续期的是 `R1`。

## 开关

| 开关 | 哪一家 | 做什么 |
| --- | --- | --- |
| `page=2000` | 两家网盘 | 列目录一页给几个，不写是 5。OneDrive 单独列一夹（`children`）的也照它，最多 200，不写就是 200 |
| `work=1` | OneDrive | 单位的盘：增量里不给 `cTag` |
| `mute=1` | OneDrive | 列一夹的时候也不给 `cTag`，单独问一个才给 |
| `host=chen-my.sharepoint.com` | OneDrive | 上传的地址在 `{at}/site/` 下面，不带那台主机的令牌回 401；盘的 `webUrl` 也在那里 |
| `content=direct` `graph` `host` | OneDrive | 取内容时直接给、转到接口自己的地址、转到 `{at}/site/`。不写是转到 `{at}/down/` |
| `rotate=1` | OneDrive | 用过的续期令牌当场作废 |
| `refuse=1` | OneDrive | 不给 `host` 的令牌，回 `invalid_grant`、`consent_required`、65001 |
| `busy=1` | Dropbox | 几个一起写的，后来的回 429 `too_many_write_operations` |
| `poll=200` | Dropbox | `longpoll` 最多真的等这么多毫秒，不写是照要的秒数等 |

## 怎么接

Core 里用的一直是真的网址，测试把主机换成这里的，回来的地址再换回去：

| 真的 | 这里 |
| --- | --- |
| `https://graph.microsoft.com` | `{at}` |
| 上传、下载的地址（自己就是凭据，带了令牌回 401） | `{at}/up/`、`{at}/down/` |
| `https://` 加 `host` 写的那台 | `{at}/site` |
| `https://login.microsoftonline.com`、`https://api.dropboxapi.com/oauth2/token` | `{at}`，Dropbox 的接在 `{at}/api` 上也行。续期令牌送到别的门口的回 404，在 `leaks` 里记一笔。微软登录的和接口的接在同一个门上，这里分不出来，换主机的时候自己比一下是不是登录的那个地址 |
| `https://api.dropboxapi.com`、`content`、`notify` | `{at}/api`、`{at}/content`、`{at}/notify`，送错主机回 404。直接接在 `{at}` 上的不查主机 |

## OneDrive

- `createUploadSession` 没写明 `@microsoft.graph.conflictBehavior` 的是 `fail`：照编号去换已经有的，最后一片回 409。带着 `If-Match` 开的，交的时候再核对一次；没带的不核对，会盖掉别人刚写的。
- 一片要是 320 KiB 的整数倍、小于 60 MiB。中间回 202 和 `nextExpectedRanges`；收过的、跳着来的回 416；交完的、停掉的回 404。
- 直接 `PUT` 内容的不认 `If-Match`，没写明撞了怎么办的会盖掉同名的。
- 不收的名字（`forms` 只有盘的最外面不收）、超过 255 和 400 的回 400；正文里不认识的字段、没写 `Content-Type: application/json` 的也回 400。
- 散列是真的 quickXorHash。
- `POST {at}/v1.0/me/drive/test/bump`：没有人动，eTag 自己长了，增量里也会再说一遍。
- `GET {at}/v1.0/me/drive/test/data/{编号}`：内容直接给，不管开着哪个开关，测试看最后剩什么用。
- `POST {at}/v1.0/me/drive/test/package`、`test/shortcut`，正文 `{"name":…,"parentReference":{"id":…}}`：放一个 OneNote 笔记本、一个别人共享进来的。笔记本里面照样能放东西。

## Dropbox

- 参数里不认识的字段、写错的类型、不对的 `Content-Type`、头里不是 ASCII 的、最外面写成 `/` 的，都回 400。`download` 不能带表单的 `Content-Type`。
- 路径只认 `/` 开头的。真的还认 `id:`、`ns:`、`rev:`，这里不会，回 400。
- 分片：`upload_session/start`、`append_v2`、`finish`。位置对不上的回 `incorrect_offset` 和 `correct_offset`，`finish` 的包在 `lookup_failed` 里。`finish` 没交成的（名字被占），带来的那一片也已经收下了：再交要从后面接，正文是空的。
- `content_hash` 说的是这一次带来的内容，写在最外面，`commit` 里没有这一样。写了 `close` 的不能再 `append_v2`，还能 `finish`。
- 一次最多带 150 MiB，超过的回 `payload_too_large`；分片拼起来多大都行。
- 能挪一整夹；只改大小写的不改。删掉的文件夹又建起来，先说删了，再说新的。
- `longpoll` 真的等着，有动静马上回，上面哪一级文件夹删了、挪走了也算；带了令牌回 401。

自己的测试：`go test ./...`。
