# Markio 服务端

把一个文件夹里的 `.md` 变成网站：选中的文集公开成网页，访客能搜索和提问；自己的几台设备也能同步到这里。不需要数据库，编出来只有一个文件。

## 跑起来

```sh
CGO_ENABLED=0 go build -trimpath -o markio-server .
./markio-server -docs /srv/markio/文档 -data /srv/markio/数据
```

| 写法 | 是什么 | 不写时 |
| --- | --- | --- |
| `-docs` | 文档库，里面就是普通的文件夹和 `.md` | `markio/文档` |
| `-data` | 服务端自己的东西：公开的那一版、问题、密码。不能放在文档库里面 | `markio/数据` |
| `-listen` | 在哪个地址和端口等着 | `:7420` |

第一次启动时终端里会印出一个设置码。打开 `/desk`，填设置码，设一个密码，以后用密码登录。

编给别的机器用时加上系统和处理器，比如群晖和多数云主机是 `GOOS=linux GOARCH=amd64`。

## 放到网上

服务端自己不管 HTTPS，前面要放一个反向代理。用 Caddy 时只要这几行：

```
docs.example.com {
	reverse_proxy 127.0.0.1:7420
}
```

这时让服务端只听本机：`-listen 127.0.0.1:7420`。用 nginx 的话，记得转来 `Host`、`X-Forwarded-For` 和 `X-Forwarded-Proto`，再把 `client_max_body_size` 调到放得下最大的附件。

## 设备同步

在“设备”里给每台设备起个名字，会得到一个地址和一个只显示一次的密码。在 Markio 里添加 WebDAV 来源，照着填就行。设备丢了，在同一页收回它的密码。

别的支持 WebDAV 的软件也能连。

## 公开哪些

- 文档库里的每个文件夹是一本文集，默认都不公开
- 公开的是按下按钮那一刻的样子，之后再改，要再按一次“更新”。打开“改过的和新写的自动公开”就不用按
- 没选中的文档，别处指到它的链接只留文字；图片和附件用到了才跟着公开
- 文档开头的属性不会公开。JPEG 照片里的拍摄地点会去掉
- `README.md` 会放在文集首页最上面

写在文档开头的这几样服务端认得：

```yaml
---
draft: true          # 不公开
slug: how-to-sync    # 网址里用的名字
order: 3             # 排第几
date: 2026-12-01     # 写上去的日子，不写用文件的修改时间
---
```

## 备份

把 `-docs` 和 `-data` 两个文件夹一起备份就够了。忘了密码时，停下服务端，把数据文件夹里的 `keys.json` 移走再启动，会重新给一个设置码，各台设备也要重新添加。

## 代码

```
internal/text     Markdown 解析，和客户端读同一份写法用例
internal/render   变成网页
internal/tex      公式变成 MathML
internal/hue      代码上色
internal/skin     主题和封面
internal/find     搜索，找出能回答问题的那几句
internal/shelf    哪些公开、公开的那一版、整个网站
internal/talk     问题、回复和没写到的
internal/keys     密码、登录和设备
internal/dav      同步
internal/web      网页和管理页
```
