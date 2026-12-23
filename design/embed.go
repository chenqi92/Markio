// Package design 把主题、封面、图标和西文字体打进服务端。各平台的客户端也读这里的同一份数据。
package design

import "embed"

//go:embed themes/*.json covers.json fonts/*.woff2 fonts/OFL.txt fonts/NOTICE.md brand/icon-light-256.png
var Files embed.FS
