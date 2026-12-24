package keys

import (
	"os"
	"strings"
	"testing"
	"time"
)

func Test密码和登录(t *testing.T) {
	folder := t.TempDir()
	k, err := Open(folder)
	if err != nil {
		t.Fatal(err)
	}
	code := k.SetupCode()
	if len(code) != 9 || k.IsPassword("") || k.IsSignedIn("") {
		t.Error("还没设密码时谁都进不来", code)
	}
	if k.Setup("猜的", "一个足够长的密码") != ErrWrong || k.Setup(code, "短") != ErrShort {
		t.Error("码不对、密码太短都不行")
	}
	if err := k.Setup(" "+strings.ToUpper(strings.ReplaceAll(code, "-", " ")), "一个足够长的密码"); err != nil {
		t.Fatal(err)
	}
	if k.SetupCode() != "" || k.Setup(code, "再设一次再设一次") != ErrSet {
		t.Error("码只能用一次")
	}
	token, _ := k.SignIn()
	k, _ = Open(folder)
	if !k.IsPassword("一个足够长的密码") || k.IsPassword("一个足够长的密") || !k.IsSignedIn(token) || k.IsSignedIn(token+"x") {
		t.Error("重开以后登录还在")
	}
	k.now = func() time.Time { return time.Now().Add(sessionLife + time.Hour) }
	if k.IsSignedIn(token) {
		t.Error("太久没来要重新登录")
	}
	k.now = time.Now
	if k.Change("错的错的错的错的", "再换一个新的密码") != ErrWrong || k.Change("一个足够长的密码", "再换一个新的密码") != nil || k.IsSignedIn(token) {
		t.Error("换了密码，以前的登录要作废")
	}
}

func Test设备(t *testing.T) {
	folder := t.TempDir()
	k, _ := Open(folder)
	phone, password, err := k.AddDevice("  我的   手机 ")
	if err != nil || phone.Name != "我的 手机" || len(password) != 19 {
		t.Fatal(phone, password, err)
	}
	_, other, _ := k.AddDevice("")
	k, _ = Open(folder)
	is := func(password string) bool { _, ok := k.DeviceOf(password); return ok }
	if !is(password) || !is(strings.ToUpper(password)) || !is(other) || is("") || is(phone.Hash) {
		t.Error("认错了")
	}
	if k.Devices()[0].Seen.IsZero() {
		t.Error("没记下来过")
	}
	if err := k.RemoveDevice(phone.ID); err != nil || is(password) || !is(other) {
		t.Error("收回的只有那一台")
	}
}

func Test次数(t *testing.T) {
	clock := time.Now()
	l := NewLimit(3, time.Minute)
	l.now = func() time.Time { return clock }
	for range 3 {
		if !l.Take("a") {
			t.Error("前三次可以")
		}
	}
	if l.Take("a") || !l.Take("b") || l.Allows("a") {
		t.Error("用完了，别人不受影响")
	}
	clock = clock.Add(21 * time.Second)
	if !l.Take("a") || l.Take("a") {
		t.Error("二十秒恢复一次")
	}
}

func Test请来的人(t *testing.T) {
	folder := t.TempDir()
	k, _ := Open(folder)
	aunt, code, err := k.AddGuest(" 小姨 ", []string{"家里"})
	if err != nil || aunt.Name != "小姨" || len(code) != 14 {
		t.Fatal(aunt, code, err)
	}
	_, other, _ := k.AddGuest("同事", []string{"工作"})
	if data, _ := os.ReadFile(k.file); strings.Contains(string(data), code) || strings.Contains(string(data), loose(code)) {
		t.Error("访问码原样存下来了")
	}
	token, err := k.Enter(strings.ToUpper(strings.ReplaceAll(code, "-", " ")))
	if err != nil {
		t.Fatal(err)
	}
	k, _ = Open(folder)
	if got, isHost, ok := k.GuestOf(token); !ok || isHost || got.Name != "小姨" || len(got.Books) != 1 || got.Books[0] != "家里" {
		t.Errorf("认出来的是 %+v", got)
	}
	for _, wrong := range []string{"", "aaaa-aaaa-aaaa", aunt.Hash, aunt.ID, code[:13]} {
		if _, err := k.Enter(wrong); err != ErrWrong {
			t.Errorf("%q 也进来了", wrong)
		}
	}
	// 换了码，旧的和开着的都不行。
	_, fresh, err := k.RenewGuest(aunt.ID)
	if err != nil || fresh == code {
		t.Fatal(fresh, err)
	}
	if _, _, ok := k.GuestOf(token); ok {
		t.Error("换了码还开着")
	}
	if _, err := k.Enter(code); err != ErrWrong {
		t.Error("旧的码还能用")
	}
	token, _ = k.Enter(fresh)
	theirs, _ := k.Enter(other)
	if err := k.RemoveGuest(aunt.ID); err != nil {
		t.Fatal(err)
	}
	if _, _, ok := k.GuestOf(token); ok {
		t.Error("收回了还看得到")
	}
	if _, _, ok := k.GuestOf(theirs); !ok {
		t.Error("连累了别人")
	}
	// 一个人开得再多，也不会越存越多。
	for range maxPasses + 5 {
		if _, err := k.Enter(other); err != nil {
			t.Fatal(err)
		}
	}
	if len(k.state.Passes) > maxPasses {
		t.Errorf("存了 %d 张条子", len(k.state.Passes))
	}
	last, _ := k.Enter(other)
	k.now = func() time.Time { return time.Now().Add(sessionLife + time.Hour) }
	if _, _, ok := k.GuestOf(last); ok {
		t.Error("太久没来要重新填")
	}
	k.now = time.Now
	host, _ := k.EnterAsHost()
	if _, isHost, ok := k.GuestOf(host); !ok || !isHost {
		t.Error("站主自己进不来")
	}
	if err := k.Leave(host); err != nil {
		t.Fatal(err)
	}
	if _, _, ok := k.GuestOf(host); ok {
		t.Error("走了还开着")
	}
}
