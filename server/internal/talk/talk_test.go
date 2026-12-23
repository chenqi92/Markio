package talk

import (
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
