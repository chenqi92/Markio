package web

import (
	"context"
	"errors"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/backup"
	"github.com/chenqi92/Markio/server/internal/shelf"
)

func Test到时候自己备份(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	folder := filepath.Join(t.TempDir(), "备份")
	if err := os.MkdirAll(folder, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := p.server.change(func(it *Settings) { it.Zone = "UTC" }); err != nil {
		t.Fatal(err)
	}
	if got := p.post(p.owner, "/desk/set/backup", "folder", folder, "every", "day", "keep", "2"); got.StatusCode != http.StatusSeeOther {
		t.Fatalf("设不上：%d %s", got.StatusCode, got.body)
	}
	ctx := context.Background()
	p.server.keepOnTime(ctx, time.Now())
	first := backup.List(folder)
	if len(first) != 1 {
		t.Fatalf("有 %d 份", len(first))
	}
	p.server.keepOnTime(ctx, time.Now())
	if got := backup.List(folder); len(got) != 1 {
		t.Errorf("没到时候又备份了：%d 份", len(got))
	}
	if _, err := backup.Verify(ctx, filepath.Join(folder, first[0].Name), ""); err != nil {
		t.Error(err)
	}
	if got := p.get(p.owner, "/desk/set/backup"); !strings.Contains(got.body, "下一次在") || !strings.Contains(got.body, folder) {
		t.Error("网页上看不到备份了没有")
	}
	// 备份的文件夹不见了：不自己建一个，站主看得到，也不一直试。
	if err := os.RemoveAll(folder); err != nil {
		t.Fatal(err)
	}
	p.server.keepOnTime(ctx, time.Now())
	if _, err := os.Stat(folder); !errors.Is(err, os.ErrNotExist) {
		t.Error("盘没挂上，备份写进了别的地方")
	}
	if got := p.get(p.owner, "/desk/questions"); !strings.Contains(got.body, "备份没成") {
		t.Error("没成站主不知道")
	}
	for _, bad := range []string{p.docs, filepath.Join(p.docs, "备份"), p.server.folder, "相对的"} {
		if got := p.post(p.owner, "/desk/set/backup", "folder", bad, "every", "day", "keep", "2"); got.StatusCode != http.StatusBadRequest {
			t.Errorf("%s 是 %d", bad, got.StatusCode)
		}
	}
}

func Test下一次备份(t *testing.T) {
	zone := time.FixedZone("东八区", 8*3600)
	at := func(day, hour int) time.Time { return time.Date(2026, 12, day, hour, 0, 0, 0, zone) }
	for _, it := range []struct {
		last  time.Time
		every string
		want  time.Time
	}{{at(24, 1), "day", at(24, 3)}, {at(24, 3), "day", at(25, 3)}, {at(24, 15), "day", at(25, 3)}, {at(24, 3), "week", at(31, 3)}, {at(24, 3).UTC(), "day", at(25, 3)}} {
		if got := nextKeep(it.last, it.every, zone); !got.Equal(it.want) {
			t.Errorf("%s 以后%s：%s", it.last, it.every, got)
		}
	}
}

func Test下载一份能放回去(t *testing.T) {
	const words = "备份用的口令要长一点"
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	at := p.post(p.guest, "/ask", "text", "在吗").Header.Get("Location")
	p.post(p.owner, "/desk/set/answers", "provider", "custom", "key", modelKey, "base", "http://127.0.0.1:1/v1", "model", "m", "budget", "200000")
	try := func(passphrase string) (*Server, error) {
		got := p.post(p.owner, "/desk/set/backup/download")
		if got.StatusCode != http.StatusOK || got.Header.Get("Content-Type") != "application/zip" || !strings.Contains(got.Header.Get("Content-Disposition"), "markio-") {
			t.Fatalf("%d %v", got.StatusCode, got.Header)
		}
		if strings.Contains(got.body, modelKey) {
			t.Error("备份里有没锁着的密钥")
		}
		folder := t.TempDir()
		file := filepath.Join(folder, "markio.zip")
		if err := os.WriteFile(file, []byte(got.body), 0o600); err != nil {
			t.Fatal(err)
		}
		goal := backup.Goal{Docs: filepath.Join(folder, "docs"), Data: filepath.Join(folder, "data"), Passphrase: passphrase}
		if _, err := backup.Restore(context.Background(), file, goal); err != nil {
			return nil, err
		}
		library, err := shelf.OpenLibrary(goal.Docs)
		if err != nil {
			return nil, err
		}
		return Open(library, goal.Data)
	}
	again, err := try("")
	if err != nil {
		t.Fatal(err)
	}
	if again.SetupCode() == "" || again.hidden().Model != "" {
		t.Error("没设口令，备份里却带着密码")
	}
	if len(again.all().Volumes) != 1 || again.all().Volumes[0].Pages[0].URL != p.server.all().Volumes[0].Pages[0].URL || again.talk.Find(strings.TrimPrefix(at, "/q/")) == nil || again.current().Answers.Model != "m" {
		t.Error("公开的、问过的或者设置没回来")
	}
	if got := p.post(p.owner, "/desk/set/backup", "do", "lock", "passphrase", "短"); got.StatusCode != http.StatusBadRequest {
		t.Errorf("太短的口令是 %d", got.StatusCode)
	}
	if got := p.post(p.owner, "/desk/set/backup", "do", "lock", "passphrase", words); got.StatusCode != http.StatusSeeOther {
		t.Fatal(got.StatusCode)
	}
	if again, err = try(words); err != nil {
		t.Fatal(err)
	}
	if again.SetupCode() != "" || again.hidden().Model != modelKey {
		t.Error("口令对了，密码和密钥没回来")
	}
	if _, err := try("不是这个口令，猜的"); !errors.Is(err, backup.ErrPassphrase) {
		t.Errorf("口令不对：%v", err)
	}
}

func Test运行情况不带私人的(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	p.post(p.guest, "/ask", "text", "我是老王，电话 13800138000")
	fresh := p.post(p.owner, "/desk/devices", "name", "我的手机")
	if fresh.StatusCode != http.StatusOK {
		t.Fatal(fresh.StatusCode)
	}
	p.server.note("公开", "没能自动更新", &os.PathError{Op: "open", Path: "/srv/私房话.md", Err: os.ErrPermission})
	p.server.note("公开", "没能自动更新", &os.PathError{Op: "open", Path: "/srv/另一篇.md", Err: os.ErrPermission})
	got := p.get(p.owner, "/desk/set/state")
	if got.StatusCode != http.StatusOK {
		t.Fatal(got.StatusCode)
	}
	for _, want := range []string{Version, "没有权限，2 次", "我的手机", "还没连过", "1 本", "1 个等你回", "3 篇"} {
		if !strings.Contains(got.body, want) {
			t.Errorf("没有写 %s", want)
		}
	}
	for _, secret := range []string{"私房话", "另一篇", "老王", "13800138000", p.docs, p.server.folder} {
		if strings.Contains(got.body, secret) {
			t.Errorf("带着 %s", secret)
		}
	}
	_, report, _ := strings.Cut(got.body, `data-copy="`)
	if report, _, _ = strings.Cut(report, `"`); strings.Contains(report, "我的手机") || !strings.Contains(report, "设备 1：") {
		t.Errorf("拷出去的是 %s", report)
	}
}
