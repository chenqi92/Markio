package dav

import (
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 客户端第一次连上时照这样试（WebDAVProbe.swift 的 Trial），样样都会才判成不会写坏。
func Test客户端试得出样样都会(t *testing.T) {
	c := open(t)
	const wrong = `"markio-0"`
	a, b, d := drafts+"试-a", drafts+"试-b", drafts+"试-c"
	at := func(name string) string { return c.base + (&url.URL{Path: name}).EscapedPath() }
	tag := c.tag
	holds := func(name, want string) {
		t.Helper()
		if _, body := c.expect(200, "GET", name, ""); body != want {
			t.Errorf("%s 是 %q，应为 %q", name, body, want)
		}
	}
	header, _ := c.expect(201, "PUT", a, "1")
	if header.Get("ETag") != tag(a) {
		t.Error("写完给的标记和目录里的不一样")
	}
	// guardsWrites
	c.expect(412, "PUT", a, "22", "If-Match", wrong)
	c.expect(412, "PUT", a, "22", "If-None-Match", "*")
	holds(a, "1")
	c.expect(204, "PUT", a, "22", "If-Match", tag(a))
	holds(a, "22")
	// guardsRemoval
	c.expect(201, "PUT", d, "1")
	c.expect(412, "DELETE", d, "", "If-Match", wrong)
	holds(d, "1")
	c.expect(204, "DELETE", d, "", "If-Match", tag(d))
	// canMove
	c.expect(204, "PUT", a, "1")
	c.expect(201, "MOVE", a, "", "Destination", at(b), "Overwrite", "F")
	holds(b, "1")
	// guardsNewMove
	c.expect(201, "PUT", d, "22")
	c.expect(412, "MOVE", d, "", "Destination", at(b), "Overwrite", "F")
	holds(b, "1")
	holds(d, "22")
	// guardsMove
	c.expect(412, "MOVE", d, "", "Destination", at(b), "Overwrite", "T", "If", "<"+at(b)+"> (["+wrong+"])")
	holds(b, "1")
	holds(d, "22")
	c.expect(204, "MOVE", d, "", "Destination", at(b), "Overwrite", "T", "If", "<"+at(b)+"> (["+tag(b)+"])")
	holds(b, "22")
	// 试的这几个都不进回收站。
	c.expect(204, "DELETE", b, "")
	c.expectBin(nil)
}

// RFC 4918 第 10.4 节的写法。
func Test按If头核对(t *testing.T) {
	c := open(t)
	tags := map[string]string{}
	for _, name := range []string{"甲.md", "乙.md"} {
		header, _ := c.expect(201, "PUT", name, name)
		tags[name] = header.Get("ETag")
	}
	one, two := tags["甲.md"], tags["乙.md"]
	at := func(name string) string { return "<" + c.base + url.PathEscape(name) + ">" }
	path := func(name string) string { return "</dav/" + url.PathEscape(name) + ">" }
	const wrong, lock = `"别的"`, "<urn:uuid:181d4fae-7d8c-11d0-a765-00a0c91e6bf2>"
	for _, it := range []struct {
		name, header string
		want         int
	}{
		// 没写是谁的，说的就是地址里那个。
		{"自己的标记", "([" + one + "])", 204},
		{"别人的标记", "([" + two + "])", 412},
		{"弱标记", "([W/" + one + "])", 204},
		{"几组里有一组成立就行", "([" + wrong + "]) ([" + one + "])", 204},
		{"一组里要样样成立", "([" + one + "] [" + wrong + "])", 412},
		{"反着说", "(Not [" + wrong + "])", 204},
		{"反着说不成立", "(Not [" + one + "])", 412},
		// 这里不锁，拿着锁来的都对不上。
		{"锁", "(" + lock + ")", 412},
		{"没有这把锁", "(Not " + lock + ")", 204},
		{"没有锁的通用写法", "(" + lock + ") (Not <DAV:no-lock>)", 204},
		// 写明了是谁的。
		{"写明是自己", at("甲.md") + " ([" + one + "])", 204},
		{"写明是别的，那个也对得上", at("乙.md") + " ([" + two + "])", 204},
		{"写明是别的，那个对不上", at("乙.md") + " ([" + one + "])", 412},
		{"只写路径", path("乙.md") + " ([" + two + "])", 204},
		{"两个里有一个成立", at("甲.md") + " ([" + wrong + "]) " + at("乙.md") + " ([" + wrong + "] [" + two + "]) ([" + two + "])", 204},
		{"还没有的", at("丙.md") + " ([" + one + "])", 412},
		{"还没有的反着说", at("丙.md") + " (Not [" + one + "])", 204},
		{"别的网站的", "<https://example.com/dav/a.md> ([" + one + "])", 412},
		{"出了这个文件夹的", "<" + strings.TrimSuffix(c.base, "dav/") + "desk> ([" + one + "])", 412},
		// 看不懂的不能当成没写。
		{"空的", " () ", 400},
		{"没写完", "([" + one + "]", 400},
		{"引号没写完", `(["1-2])`, 400},
		{"只有地址", at("甲.md"), 400},
		{"乱写的", "随便", 400},
		{"没写是谁的和写明的混着", "([" + one + "]) " + at("乙.md") + " ([" + two + "])", 400},
	} {
		status, header, _ := c.send("PUT", "甲.md", "甲.md", "If", strings.NewReplacer(one, tags["甲.md"]).Replace(it.header))
		if status != it.want {
			t.Errorf("%s：%s 得到 %d，应为 %d", it.name, it.header, status, it.want)
		}
		if status == 204 {
			tags["甲.md"] = header.Get("ETag")
		}
	}

	// 别的几样也一样认。
	c.expect(412, "DELETE", "乙.md", "", "If", "(["+wrong+"])")
	c.expect(412, "MKCOL", "夹", "", "If", at("乙.md")+" (["+wrong+"])")
	c.expect(412, "MOVE", "乙.md", "", "Destination", c.base+"new.md", "If", "(["+wrong+"])")
	c.expect(412, "MOVE", "乙.md", "", "Destination", c.base+url.PathEscape("甲.md"), "If", at("甲.md")+" (["+two+"])")
	// 两样条件都写了，都要成立。
	c.expect(412, "DELETE", "乙.md", "", "If", "(["+two+"])", "If-Match", wrong)
	c.expect(204, "DELETE", "乙.md", "", "If", "(["+two+"])", "If-Match", two)
}

// 换上来的那份碰巧一样长、又是同一个时刻写的，标记也不能一样，不然别的设备看不出变了。
func Test盖掉以后标记要变(t *testing.T) {
	c := open(t)
	header, _ := c.expect(201, "PUT", "a.md", "1")
	c.expect(201, "PUT", "b.md", "2")
	info, err := os.Stat(filepath.Join(c.folder, "a.md"))
	if err != nil {
		t.Fatal(err)
	}
	if err := os.Chtimes(filepath.Join(c.folder, "b.md"), info.ModTime(), info.ModTime()); err != nil {
		t.Fatal(err)
	}
	tag := header.Get("ETag")
	c.expect(204, "MOVE", "b.md", "", "Destination", c.base+"a.md", "If", "<"+c.base+"a.md> (["+c.tag("a.md")+"])")
	if got := c.tag("a.md"); got == tag || got == "" {
		t.Error("标记没变", got)
	}
}
