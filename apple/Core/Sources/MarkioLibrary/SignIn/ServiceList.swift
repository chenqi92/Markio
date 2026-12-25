/// `sync/services.json` 原样抄来的一份，应用扩展里也读得到。登记了应用编号，改那边，再抄过来；对不上的测试会说。
let serviceList = #"""
    {
      "about": "要登录的几家。app 是应用编号，不是秘密，登记以后填进来；空着的时候由使用者填自己的。scope 是要的权限，redirects 是各端登记时要写的回调地址，register 是去哪里登记。",
      "services": [
        {
          "id": "onedrive",
          "name": "OneDrive",
          "app": "",
          "authorize": "https://login.microsoftonline.com/common/oauth2/v2.0/authorize",
          "token": "https://login.microsoftonline.com/common/oauth2/v2.0/token",
          "scope": "Files.ReadWrite offline_access",
          "redirects": {
            "apple": "msauth.com.welape.markio://auth",
            "android": "msauth://com.welape.markio/",
            "windows": "http://localhost"
          },
          "register": "https://entra.microsoft.com"
        },
        {
          "id": "dropbox",
          "name": "Dropbox",
          "app": "",
          "authorize": "https://www.dropbox.com/oauth2/authorize",
          "token": "https://api.dropboxapi.com/oauth2/token",
          "scope": "files.metadata.read files.content.read files.content.write",
          "extra": {
            "token_access_type": "offline"
          },
          "redirects": {
            "apple": "db-APP://oauth",
            "android": "db-APP://oauth",
            "windows": "http://localhost:47213/"
          },
          "register": "https://www.dropbox.com/developers/apps"
        },
        {
          "id": "github",
          "name": "GitHub",
          "app": "",
          "device": "https://github.com/login/device/code",
          "token": "https://github.com/login/oauth/access_token",
          "scope": "",
          "register": "https://github.com/settings/apps/new"
        },
        {
          "id": "gitlab",
          "name": "GitLab",
          "app": "",
          "authorize": "https://gitlab.com/oauth/authorize",
          "token": "https://gitlab.com/oauth/token",
          "scope": "write_repository",
          "redirects": {
            "apple": "com.welape.markio://gitlab",
            "android": "com.welape.markio://gitlab",
            "windows": "http://localhost:47213/"
          },
          "register": "https://gitlab.com/-/user_settings/applications"
        },
        {
          "id": "baidu",
          "name": "百度网盘",
          "app": "",
          "authorize": "https://openapi.baidu.com/oauth/2.0/authorize",
          "token": "https://openapi.baidu.com/oauth/2.0/token",
          "scope": "basic,netdisk",
          "extra": {
            "display": "page",
            "response_type": "token"
          },
          "redirects": {
            "apple": "com.welape.markio://baidu",
            "android": "com.welape.markio://baidu",
            "windows": "http://localhost:47213/"
          },
          "register": "https://pan.baidu.com/union/console/applist"
        },
        {
          "id": "alipan",
          "name": "阿里云盘",
          "app": "",
          "authorize": "https://openapi.alipan.com/oauth/authorize",
          "token": "https://openapi.alipan.com/oauth/access_token",
          "scope": "user:base,file:all:read",
          "redirects": {
            "apple": "com.welape.markio://alipan",
            "android": "com.welape.markio://alipan",
            "windows": "http://localhost:47213/"
          },
          "register": "https://www.alipan.com/developer"
        }
      ]
    }

    """#
