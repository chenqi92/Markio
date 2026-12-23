package keys

import (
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
	if !k.IsDevice(password) || !k.IsDevice(strings.ToUpper(password)) || !k.IsDevice(other) || k.IsDevice("") || k.IsDevice(phone.Hash) {
		t.Error("认错了")
	}
	if k.Devices()[0].Seen.IsZero() {
		t.Error("没记下来过")
	}
	if err := k.RemoveDevice(phone.ID); err != nil || k.IsDevice(password) || !k.IsDevice(other) {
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
