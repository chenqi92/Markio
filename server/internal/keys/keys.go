// Package keys 管谁能进来：站主的密码和登录，每台设备自己的同步密码，请来的人各自的访问码。
package keys

import (
	"crypto/pbkdf2"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/chenqi92/Markio/server/internal/disk"
)

// Device 是一台能同步的设备。
type Device struct {
	ID      string    `json:"id"`
	Name    string    `json:"name"`
	Hash    string    `json:"hash"`
	Created time.Time `json:"created"`
	Seen    time.Time `json:"seen,omitzero"`
}

type state struct {
	// Password 是站主密码算出来的，格式是 `次数$盐$结果`。
	Password string               `json:"password,omitempty"`
	Sessions map[string]time.Time `json:"sessions,omitempty"`
	Devices  []Device             `json:"devices,omitempty"`
	Guests   []Guest              `json:"guests,omitempty"`
	Passes   map[string]pass      `json:"passes,omitempty"`
}

// Keys 是全部钥匙。
type Keys struct {
	file string
	now  func() time.Time

	mu    sync.Mutex
	state state
	// setup 是还没设密码时，终端里打出来的那个码。
	setup string
}

const (
	rounds = 600_000
	// sessionLife 是多久没来要重新登录。
	sessionLife = 60 * 24 * time.Hour
	// MinPassword 是密码最短几个字。
	MinPassword = 8
)

var (
	ErrWrong = errors.New("不对")
	ErrShort = errors.New("至少要 8 个字")
	ErrSet   = errors.New("已经设过密码了")
)

// Open 读出钥匙。
func Open(folder string) (*Keys, error) {
	k := &Keys{file: filepath.Join(folder, "keys.json"), now: time.Now}
	if err := disk.Load(k.file, &k.state); err != nil {
		return nil, err
	}
	if k.state.Sessions == nil {
		k.state.Sessions = map[string]time.Time{}
	}
	if k.state.Password == "" {
		k.setup = random(8)
	}
	return k, nil
}

// random 是好认好抄的一串字，四个一组。看着像的 0 和 o、1 和 l 都不用。
func random(letters int) string {
	const alphabet = "abcdefghjkmnpqrstuvwxyz23456789"
	var out strings.Builder
	one := make([]byte, 1)
	for count := 0; count < letters; {
		// 除不尽的那几个扔掉，每个字母的机会才一样。
		if _, _ = rand.Read(one); int(one[0]) >= 256/len(alphabet)*len(alphabet) {
			continue
		}
		if count > 0 && count%4 == 0 {
			out.WriteByte('-')
		}
		out.WriteByte(alphabet[int(one[0])%len(alphabet)])
		count++
	}
	return out.String()
}

// SetupCode 是第一次设密码要填的码，设过了是空的。
func (k *Keys) SetupCode() string {
	k.mu.Lock()
	defer k.mu.Unlock()
	return k.setup
}

func loose(code string) string {
	return strings.ToLower(strings.NewReplacer("-", "", " ", "", "—", "").Replace(code))
}

// Setup 第一次设密码。
func (k *Keys) Setup(code, password string) error {
	k.mu.Lock()
	defer k.mu.Unlock()
	if k.setup == "" {
		return ErrSet
	}
	if subtle.ConstantTimeCompare([]byte(loose(code)), []byte(loose(k.setup))) != 1 {
		return ErrWrong
	}
	if err := k.set(password); err != nil {
		return err
	}
	k.setup = ""
	return nil
}

// Change 换密码，别处的登录都作废。
func (k *Keys) Change(old, password string) error {
	if !k.IsPassword(old) {
		return ErrWrong
	}
	k.mu.Lock()
	defer k.mu.Unlock()
	return k.set(password)
}

func (k *Keys) set(password string) error {
	if len([]rune(password)) < MinPassword {
		return ErrShort
	}
	salt := make([]byte, 16)
	_, _ = rand.Read(salt)
	key, err := pbkdf2.Key(sha256.New, password, salt, rounds, 32)
	if err != nil {
		return err
	}
	k.state.Password = strconv.Itoa(rounds) + "$" + base64.RawStdEncoding.EncodeToString(salt) + "$" + base64.RawStdEncoding.EncodeToString(key)
	k.state.Sessions = map[string]time.Time{}
	k.dropPasses(Host)
	return disk.Save(k.file, &k.state)
}

// IsPassword 看密码对不对。
func (k *Keys) IsPassword(password string) bool {
	k.mu.Lock()
	parts := strings.Split(k.state.Password, "$")
	k.mu.Unlock()
	if len(parts) != 3 {
		return false
	}
	count, _ := strconv.Atoi(parts[0])
	salt, _ := base64.RawStdEncoding.DecodeString(parts[1])
	want, _ := base64.RawStdEncoding.DecodeString(parts[2])
	if count <= 0 || len(want) == 0 {
		return false
	}
	got, err := pbkdf2.Key(sha256.New, password, salt, count, len(want))
	return err == nil && subtle.ConstantTimeCompare(got, want) == 1
}

func hashOf(token string) string {
	sum := sha256.Sum256([]byte(token))
	return hex.EncodeToString(sum[:])
}

// SignIn 发一张登录的条子，写进 cookie。
func (k *Keys) SignIn() (string, error) {
	data := make([]byte, 32)
	_, _ = rand.Read(data)
	token := base64.RawURLEncoding.EncodeToString(data)
	k.mu.Lock()
	defer k.mu.Unlock()
	now := k.now()
	for hash, until := range k.state.Sessions {
		if until.Before(now) {
			delete(k.state.Sessions, hash)
		}
	}
	k.state.Sessions[hashOf(token)] = now.Add(sessionLife).UTC().Truncate(time.Second)
	return token, disk.Save(k.file, &k.state)
}

// IsSignedIn 看条子还有没有用。常来的自动往后延。
func (k *Keys) IsSignedIn(token string) bool {
	if token == "" {
		return false
	}
	k.mu.Lock()
	defer k.mu.Unlock()
	until, known := k.state.Sessions[hashOf(token)]
	now := k.now()
	if !known || until.Before(now) {
		return false
	}
	if until.Sub(now) < sessionLife-24*time.Hour {
		k.state.Sessions[hashOf(token)] = now.Add(sessionLife).UTC().Truncate(time.Second)
		_ = disk.Save(k.file, &k.state)
	}
	return true
}

// SignOut 作废一张条子。
func (k *Keys) SignOut(token string) error {
	k.mu.Lock()
	defer k.mu.Unlock()
	delete(k.state.Sessions, hashOf(token))
	return disk.Save(k.file, &k.state)
}

// AddDevice 给一台设备发密码。密码只在这时候看得到。
func (k *Keys) AddDevice(name string) (Device, string, error) {
	password := random(16)
	it := Device{ID: loose(random(8)), Name: shortName(name, "新设备"), Hash: hashOf(loose(password)), Created: k.now().UTC().Truncate(time.Second)}
	k.mu.Lock()
	defer k.mu.Unlock()
	k.state.Devices = append(k.state.Devices, it)
	return it, password, disk.Save(k.file, &k.state)
}

// Devices 是全部设备。
func (k *Keys) Devices() []Device {
	k.mu.Lock()
	defer k.mu.Unlock()
	return slices.Clone(k.state.Devices)
}

// RemoveDevice 收回一台设备的密码。
func (k *Keys) RemoveDevice(id string) error {
	k.mu.Lock()
	defer k.mu.Unlock()
	k.state.Devices = slices.DeleteFunc(k.state.Devices, func(it Device) bool { return it.ID == id })
	return disk.Save(k.file, &k.state)
}

// DeviceOf 看是哪台设备的密码，顺手记下它来过。
func (k *Keys) DeviceOf(password string) (Device, bool) {
	hash := hashOf(loose(password))
	k.mu.Lock()
	defer k.mu.Unlock()
	for i := range k.state.Devices {
		it := &k.state.Devices[i]
		if subtle.ConstantTimeCompare([]byte(it.Hash), []byte(hash)) != 1 {
			continue
		}
		if now := k.now().UTC().Truncate(time.Second); now.Sub(it.Seen) > 10*time.Minute {
			it.Seen = now
			_ = disk.Save(k.file, &k.state)
		}
		return *it, true
	}
	return Device{}, false
}
