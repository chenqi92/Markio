package text

import (
	"bytes"
	"encoding/binary"
	"errors"
	"strings"
	"unicode/utf16"
	"unicode/utf8"

	"golang.org/x/text/encoding/simplifiedchinese"
)

// ErrUnsupported 是二进制文件，或者认不出是什么编码。
var ErrUnsupported = errors.New("不是能认出来的文字")

// Decode 把文件读成文字，不含 BOM，换行符保持原样。没有 BOM 又不是 UTF-8 的，只有确实像中文的 GB18030 才认，其余不猜。
func Decode(data []byte) (string, error) {
	text, ok := "", false
	switch {
	// 这是 UTF-32 的 BOM，不能当成 UTF-16。
	case bytes.HasPrefix(data, []byte{0xFF, 0xFE, 0, 0}):
	case bytes.HasPrefix(data, []byte{0xEF, 0xBB, 0xBF}):
		text, ok = string(data[3:]), utf8.Valid(data)
	case bytes.HasPrefix(data, []byte{0xFF, 0xFE}):
		text, ok = decodeUTF16(data[2:], binary.LittleEndian)
	case bytes.HasPrefix(data, []byte{0xFE, 0xFF}):
		text, ok = decodeUTF16(data[2:], binary.BigEndian)
	// 和 Git 一样，只在前面找空字节。
	case bytes.IndexByte(data[:min(len(data), 8000)], 0) >= 0:
	case utf8.Valid(data):
		text, ok = string(data), true
	case bytes.HasPrefix(data, []byte{0x84, 0x31, 0x95, 0x33}) || isChinese(data):
		out, err := simplifiedchinese.GB18030.NewDecoder().Bytes(data)
		text, ok = strings.TrimPrefix(string(out), "\uFEFF"), err == nil && !bytes.ContainsRune(out, utf8.RuneError)
	}
	if !ok {
		return "", ErrUnsupported
	}
	return text, nil
}

func decodeUTF16(data []byte, order binary.ByteOrder) (string, bool) {
	if len(data)%2 != 0 {
		return "", false
	}
	units := make([]uint16, len(data)/2)
	for i := range units {
		if units[i] = order.Uint16(data[2*i:]); units[i] == 0 {
			return "", false
		}
	}
	text := string(utf16.Decode(units))
	return text, !strings.ContainsRune(text, utf8.RuneError)
}

// isChinese：解得开不等于就是 GB18030，西欧、韩文、日文、繁体旧编码的字节多半也解得开，只是变成一堆生僻字。这里按 GB2312 的
// 分区数一数，像中文才认。
func isChinese(data []byte) bool {
	total, symbols, common, rare, late := 0, 0, 0, 0, 0
	for i := 0; i < len(data); {
		lead := data[i]
		if lead < 0x80 {
			// 有控制字符的不是文字。
			if lead < 0x20 && lead != '\t' && lead != '\n' && lead != '\f' && lead != '\r' {
				return false
			}
			i++
			continue
		}
		if i+1 >= len(data) {
			return false
		}
		trail := data[i+1]
		if isDigit(trail) {
			i += 4
			continue
		}
		total++
		i += 2
		switch {
		case trail < 0xA1:
		case lead >= 0xA1 && lead <= 0xA3:
			symbols++
		// 一级汉字：最常用的 3755 个，按拼音排。拼音从 S 往后的单独数，韩文音节的编码全在这之前。
		case lead >= 0xB0 && lead <= 0xD7:
			common++
			if lead >= 0xC9 {
				late++
			}
		case lead >= 0xD8 && lead <= 0xF7:
			rare++
		}
	}
	words := common + rare
	return words > 0 && (words+symbols)*10 >= total*9 && common*10 >= words*7 && (words < 20 || late*10 >= words)
}
