package talk

import (
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"
)

func Test来回(t *testing.T) {
	folder := t.TempDir()
	d, err := Open(folder)
	if err != nil {
		t.Fatal(err)
	}
	clock := time.Date(2026, 12, 23, 8, 0, 0, 0, time.UTC)
	d.now = func() time.Time { clock = clock.Add(time.Minute); return clock }
	first, err := d.Ask("  怎么同步？\r\n我用的是坚果云 ")
	if err != nil {
		t.Fatal(err)
	}
	if first.Question != "怎么同步？" || first.Messages[0].Text != "怎么同步？\n我用的是坚果云" || len(first.ID) != 24 {
		t.Errorf("%+v", first)
	}
	second, _ := d.Ask("第二个")
	if d.Waiting() != 2 || d.Threads()[0].ID != first.ID {
		t.Error("等得久的要在前面")
	}
	if _, err := d.Say(first.ID, "这样填", true); err != nil {
		t.Fatal(err)
	}
	if it := d.Find(first.ID); it.State != Answered || !it.HasNews() || d.Threads()[0].ID != second.ID {
		t.Errorf("%+v", it)
	}
	if it, _ := d.Visit(first.ID); it.HasNews() {
		t.Error("看过了就不是新的")
	}
	if _, err := d.SetState(first.ID, Solved); err != nil {
		t.Fatal(err)
	}
	// 解决了以后对方又说话，还要回到等着回。
	if it, _ := d.Say(first.ID, "还是不行", false); it.State != Waiting {
		t.Errorf("%+v", it)
	}
	for _, bad := range []string{"", " \n", strings.Repeat("长", MaxText+1)} {
		if _, err := d.Ask(bad); err == nil {
			t.Errorf("不该收下 %d 个字", len(bad))
		}
	}
	again, err := Open(folder)
	if err != nil {
		t.Fatal(err)
	}
	if len(again.Threads()) != 2 || len(again.Find(first.ID).Messages) != 3 {
		t.Error("重开以后少了")
	}
	if err := again.Remove(first.ID); err != nil || again.Find(first.ID) != nil {
		t.Error("没删掉")
	}
	if _, err := again.Say("没有的", "话", false); err != ErrMissing {
		t.Error(err)
	}
}

func Test坏了一个不连累别的(t *testing.T) {
	folder := t.TempDir()
	d, _ := Open(folder)
	good, err := d.Ask("好的")
	if err != nil {
		t.Fatal(err)
	}
	if err := d.Miss("支持指纹解锁吗"); err != nil {
		t.Fatal(err)
	}
	bad := filepath.Join(folder, "talk", "bad.json")
	for name, content := range map[string]string{bad: `{"id":`, filepath.Join(folder, "talk", "empty.json"): `{}`, filepath.Join(folder, "gaps.json"): "[{"} {
		if err := os.WriteFile(name, []byte(content), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	if d, err = Open(folder); err != nil {
		t.Fatal(err)
	}
	if len(d.Threads()) != 1 || d.Find(good.ID) == nil || len(d.Gaps()) != 0 {
		t.Error("好的那个要在", d.Threads())
	}
	if got := d.Unreadable(); !slices.Equal(got, []string{"bad.json", "empty.json"}) {
		t.Errorf("说不出是哪几个：%v", got)
	}
	if data, _ := os.ReadFile(bad); string(data) != `{"id":` {
		t.Error("原来的要留着")
	}
	// 自己收拾掉以后就不再提。
	if err := os.Remove(bad); err != nil {
		t.Fatal(err)
	}
	if got := d.Unreadable(); !slices.Equal(got, []string{"empty.json"}) {
		t.Errorf("还在说 %v", got)
	}
}

func Test满了先清没用的(t *testing.T) {
	d, _ := Open(t.TempDir())
	clock := time.Date(2026, 12, 23, 8, 0, 0, 0, time.UTC)
	d.now = func() time.Time { clock = clock.Add(time.Minute); return clock }
	d.most = 6
	names := map[string]string{}
	ask := func(name string) {
		t.Helper()
		it, err := d.Ask(name)
		if err != nil {
			t.Fatalf("%s 没收下：%v", name, err)
		}
		names[name] = it.ID
	}
	set := func(name string, state State) {
		t.Helper()
		if _, err := d.SetState(names[name], state); err != nil {
			t.Fatal(err)
		}
	}
	for _, name := range []string{"等着回", "回过了", "先解决的", "后解决的", "先来的垃圾", "后来的垃圾"} {
		ask(name)
	}
	if _, err := d.Say(names["回过了"], "这样", true); err != nil {
		t.Fatal(err)
	}
	set("先解决的", Solved)
	set("后解决的", Solved)
	set("先来的垃圾", Spam)
	set("后来的垃圾", Spam)
	// 垃圾先走，再是早就解决了的，再是回过的，最后才是最早那个等着回的。
	for i, gone := range []string{"先来的垃圾", "后来的垃圾", "先解决的", "后解决的", "回过了", "等着回"} {
		ask(fmt.Sprintf("新来的 %d", i))
		if d.Find(names[gone]) != nil {
			t.Errorf("第 %d 个新来的，该清掉“%s”", i, gone)
		}
		if len(d.Threads()) != 6 {
			t.Errorf("有 %d 个", len(d.Threads()))
		}
	}
	if left, _ := filepath.Glob(filepath.Join(d.folder, "talk", "*.json")); len(left) != 6 {
		t.Errorf("文件剩下 %d 个", len(left))
	}
}

func Test标成垃圾(t *testing.T) {
	d, _ := Open(t.TempDir())
	junk, _ := d.Ask("加我微信")
	good, _ := d.Ask("怎么同步")
	if _, err := d.SetState(junk.ID, Spam); err != nil {
		t.Fatal(err)
	}
	if d.Waiting() != 1 || d.Threads()[0].ID != good.ID {
		t.Error("垃圾不算等着回的，排在最后")
	}
	// 他接着说也不会又冒到前面来，站主自己改回来才算。
	if it, _ := d.Say(junk.ID, "在吗", false); it.State != Spam {
		t.Errorf("%+v", it)
	}
	if it, _ := d.SetState(junk.ID, Waiting); it.State != Waiting {
		t.Errorf("%+v", it)
	}
}

func Test没写到的并在一起(t *testing.T) {
	folder := t.TempDir()
	d, _ := Open(folder)
	for _, it := range []string{"支持指纹解锁吗", "请问支持指纹解锁吗？", "能导入印象笔记吗", "支持指纹解锁么", "？？", "x"} {
		if err := d.Miss(it); err != nil {
			t.Fatal(err)
		}
	}
	d, _ = Open(folder)
	gaps := d.Gaps()
	if len(gaps) != 2 || gaps[0].Count != 3 || gaps[0].Question != "支持指纹解锁吗" {
		t.Errorf("%+v", gaps)
	}
	if err := d.ChangeGap("支持指纹解锁吗", func(*Gap) bool { return false }); err != nil || len(d.Gaps()) != 1 {
		t.Error("没去掉", err)
	}
}

func Test遮掉(t *testing.T) {
	for from, to := range map[string]string{
		"我的手机 13812345678 收不到":                      "我的手机 ＊＊＊ 收不到",
		"发到 someone@example.com 行吗":                 "发到 ＊＊＊ 行吗",
		"密钥 AKIA4EXAMPLE0KEY12345 不对":               "密钥 ＊＊＊ 不对",
		"版本 2.10.3 在 2026-12-23 更新":                 "版本 2.10.3 在 2026-12-23 更新",
		"internationalization-and-localization 怎么写": "internationalization-and-localization 怎么写",
	} {
		if got := Redact(from); got != to {
			t.Errorf("%s 变成 %s", from, got)
		}
	}
}

// 磁盘满了，新的没存下来，旧的也不能白白清掉。
func Test没收下就不清旧的(t *testing.T) {
	folder := t.TempDir()
	d, _ := Open(folder)
	d.most = 2
	for _, name := range []string{"一", "二"} {
		if _, err := d.Ask(name); err != nil {
			t.Fatal(err)
		}
	}
	// 存问题的地方没有了，也建不出来：清得掉，存不进。
	if err := os.Rename(filepath.Join(folder, "talk"), filepath.Join(folder, "挪走的")); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(folder, 0o500); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(folder, 0o700) })
	if os.WriteFile(filepath.Join(folder, "试"), nil, 0o600) == nil {
		t.Skip("什么都写得进的人试不出来")
	}
	if _, err := d.Ask("三"); err == nil {
		t.Fatal("没存成要说")
	}
	if len(d.Threads()) != 2 {
		t.Errorf("剩下 %d 个", len(d.Threads()))
	}
}

func Test留了联系方式的认得出来(t *testing.T) {
	for _, it := range []string{"打 138 0013 8000 找我", "电话13800138000", "tea@example.com", "１３８００１３８０００", "加我微信 cha_guan88", "加我微信 chaguan", "微信号：chaguan88", "vx: abcde1", "QQ 12345678", "座机 010-12345678", "+1 415 555 0132", "ＴＥＡ＠example.com"} {
		if !HasContact(it) {
			t.Errorf("%q 没认出来", it)
		}
		if got := Redact(it); HasContact(got) || !strings.Contains(got, "＊＊＊") {
			t.Errorf("%q 没遮住：%s", it, got)
		}
	}
	for _, it := range []string{"微信里怎么打开", "支持 QQ 登录吗", "2026-12-24 能用吗", "第 13800 篇", "line 3 报错", "版本 2.0.1", "发到微信群里", "online courses", "line breaks 怎么写", "微信 markdown 编辑器"} {
		if HasContact(it) {
			t.Errorf("%q 误当成了联系方式", it)
		}
	}
}

func Test该不该提醒(t *testing.T) {
	d, err := Open(t.TempDir())
	if err != nil {
		t.Fatal(err)
	}
	clock := time.Date(2026, 12, 24, 8, 0, 0, 0, time.UTC)
	d.now = func() time.Time { return clock }
	due := func() []Asked { return d.Due(clock.Add(-10*time.Minute), clock.Add(-time.Minute)) }
	first, _ := d.Ask("墨水屏能用吗")
	if len(due()) != 0 {
		t.Error("刚问就催")
	}
	clock = clock.Add(9 * time.Minute)
	for range 20 {
		_, _ = d.Ask("又来了一批")
	}
	clock = clock.Add(time.Minute)
	got := due()
	if len(got) != 21 || got[0].ID != first.ID {
		t.Fatalf("一批该一起说：%d 个", len(got))
	}
	if err := d.MarkTold(got); err != nil {
		t.Fatal(err)
	}
	clock = clock.Add(time.Hour)
	if len(due()) != 0 {
		t.Error("说过的又说")
	}
	// 接着又问了一句，留了电话：等一分钟就说。
	_, _ = d.Say(first.ID, "急，打 13800138000", false)
	if len(due()) != 0 {
		t.Error("一分钟都没等")
	}
	clock = clock.Add(2 * time.Minute)
	if got := due(); len(got) != 1 || !got[0].HasContact {
		t.Errorf("留了电话没说：%v", got)
	}
	// 回过了、标成垃圾的不用说。
	_, _ = d.Say(first.ID, "好", true)
	if len(due()) != 0 {
		t.Error("回过了还说")
	}
	spam, _ := d.Ask("加微信 abcdef1")
	_, _ = d.SetState(spam.ID, Spam)
	clock = clock.Add(time.Hour)
	if len(due()) != 0 {
		t.Error("垃圾也说")
	}
	// 重新打开还记得。
	again, err := Open(d.folder)
	if err != nil || len(again.Due(clock, clock)) != 0 {
		t.Error("重开以后又说一遍：", err)
	}
}
