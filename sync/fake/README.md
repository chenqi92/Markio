# 假的对面

几端的同步测试连它，不连真的服务。Git 由真的 `git http-backend` 接待，OneDrive 和 Dropbox 照官方文档写。

```sh
go run . -at 127.0.0.1:8099
```

起来后在标准输出写一行 JSON，`at` 是地址。

| 请求 | 做什么 |
| --- | --- |
| `POST /new?kind=git&format=sha256` | 要一处新的，互不相干。`kind` 还有 `onedrive`、`dropbox`。回 `name` 和 `at` |
| `POST /{name}/fault` | 让下一次对得上的请求出错：`status`、`lose`（做成了但不给回音）、`cut`（只给前几个字节）、`wait`、`skip`、`times` |
| `GET /{name}/asked` | 问过些什么，问完清掉 |

Git 的地址是 `{at}/notes.git`，密码是 `T1`；另两家的令牌也是 `T1`。

自己的测试：`go test ./...`。
