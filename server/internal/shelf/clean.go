package shelf

import (
	"bytes"
	"encoding/binary"
	"image"
	_ "image/gif"
	_ "image/jpeg"
	_ "image/png"
	"regexp"
	"strconv"
	"strings"

	"github.com/chenqi92/Markio/server/internal/text"
)

// 公开之前去掉不该带出去的：属性、账号块、照片里的拍摄地点。

// cleanDoc 是公开的那一份原文，不含开头的属性和账号块。
func cleanDoc(doc *text.Document) string {
	source, from := doc.Source, 0
	var out strings.Builder
	if doc.Front != nil {
		from = doc.Front.End()
	}
	for _, it := range doc.Nodes {
		if it.Kind == text.Credential && it.Start >= from {
			out.WriteString(source[from:it.Start])
			from = it.End
		}
	}
	out.WriteString(source[from:])
	// 剩下的以 `---` 开头时，不隔开会又被当成属性。
	if strings.HasPrefix(out.String(), "---") {
		return "\n" + out.String()
	}
	return out.String()
}

// cleanPicture 去掉 JPEG 里除了方向和颜色以外的附带信息，手机拍的照片里常常有经纬度。别的格式原样返回。
func cleanPicture(data []byte) []byte {
	if !bytes.HasPrefix(data, []byte{0xFF, 0xD8}) {
		return data
	}
	out := append(make([]byte, 0, len(data)), 0xFF, 0xD8)
	turn := orientation(data)
	if turn > 1 {
		out = append(out, exifWith(turn)...)
	}
	for i := 2; i+4 <= len(data) && data[i] == 0xFF; {
		kind := data[i+1]
		// 从这里开始是图像本身。
		if kind == 0xDA {
			return append(out, data[i:]...)
		}
		size := int(binary.BigEndian.Uint16(data[i+2:])) + 2
		if i+size > len(data) {
			break
		}
		// APP0 是格式，APP2 是颜色，APP14 是 Adobe 的颜色变换；别的 APP 段和注释都不要。
		isExtra := kind >= 0xE0 && kind <= 0xEF && kind != 0xE0 && kind != 0xE2 && kind != 0xEE || kind == 0xFE
		if !isExtra {
			out = append(out, data[i:i+size]...)
		}
		i += size
	}
	// 结构认不出来的，原样交出去比交一张坏图好。
	return data
}

func orientation(data []byte) uint16 {
	at := bytes.Index(data[:min(len(data), 1<<16)], []byte("Exif\x00\x00"))
	if at < 0 || at+14 > len(data) {
		return 0
	}
	tiff := data[at+6:]
	var order binary.ByteOrder = binary.BigEndian
	if tiff[0] == 'I' {
		order = binary.LittleEndian
	}
	first := int(order.Uint32(tiff[4:]))
	if first < 8 || first+2 > len(tiff) {
		return 0
	}
	for i := range int(order.Uint16(tiff[first:])) {
		entry := first + 2 + 12*i
		if entry+12 > len(tiff) {
			return 0
		}
		if order.Uint16(tiff[entry:]) == 0x0112 {
			if turn := order.Uint16(tiff[entry+8:]); turn <= 8 {
				return turn
			}
		}
	}
	return 0
}

func exifWith(turn uint16) []byte {
	body := []byte("Exif\x00\x00MM\x00\x2A\x00\x00\x00\x08\x00\x01\x01\x12\x00\x03\x00\x00\x00\x01\x00\x00\x00\x00\x00\x00\x00\x00")
	binary.BigEndian.PutUint16(body[24:], turn)
	out := []byte{0xFF, 0xE1, 0, 0}
	binary.BigEndian.PutUint16(out[2:], uint16(len(body)+2))
	return append(out, body...)
}

var viewBox = regexp.MustCompile(`<svg[^>]*\sviewBox=["']\s*[-\d.]+[\s,]+[-\d.]+[\s,]+([\d.]+)[\s,]+([\d.]+)`)

// pictureSize 是图片的宽高，认不出来是 0。
func pictureSize(data []byte) (width, height int) {
	head := data[:min(len(data), 2048)]
	if found := viewBox.FindSubmatch(head); found != nil {
		w, _ := strconv.ParseFloat(string(found[1]), 64)
		h, _ := strconv.ParseFloat(string(found[2]), 64)
		return int(w + .5), int(h + .5)
	}
	config, _, err := image.DecodeConfig(bytes.NewReader(data))
	if err != nil {
		return webpSize(data)
	}
	if orientation(data) >= 5 {
		return config.Height, config.Width
	}
	return config.Width, config.Height
}

func webpSize(data []byte) (width, height int) {
	if len(data) < 30 || string(data[:4]) != "RIFF" || string(data[8:12]) != "WEBP" {
		return 0, 0
	}
	small := func(at int) int { return int(binary.LittleEndian.Uint16(data[at:])) }
	switch string(data[12:16]) {
	case "VP8 ":
		return small(26) & 0x3FFF, small(28) & 0x3FFF
	case "VP8L":
		bits := binary.LittleEndian.Uint32(data[21:])
		return int(bits&0x3FFF) + 1, int(bits>>14&0x3FFF) + 1
	case "VP8X":
		return small(24) + int(data[26])<<16 + 1, small(27) + int(data[29])<<16 + 1
	}
	return 0, 0
}
