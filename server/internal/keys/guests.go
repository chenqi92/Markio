package keys

import (
	"crypto/rand"
	"crypto/subtle"
	"encoding/base64"
	"maps"
	"slices"
	"strings"
	"time"

	"github.com/chenqi92/Markio/server/internal/disk"
)

// Guest 是能看“只给几个人看”的那几本的一个人。
type Guest struct {
	ID   string `json:"id"`
	Name string `json:"name"`
	Hash string `json:"hash"`
	// Books 是他能看的几本，记的是文件夹。
	Books   []string  `json:"books,omitempty"`
	Created time.Time `json:"created"`
	Seen    time.Time `json:"seen,omitzero"`
}

// pass 是一次进来以后的条子。
type pass struct {
	// Guest 是谁，站主自己进来看的是 Host。
	Guest string    `json:"guest"`
	Until time.Time `json:"until"`
}

// Host 是站主自己，每一本都能看。
const Host = "host"

// maxPasses 是一个人最多在几处同时开着，再多的把最早到期的收掉。
const maxPasses = 20

func shortName(name, otherwise string) string {
	name = strings.Join(strings.Fields(name), " ")
	if letters := []rune(name); len(letters) > 40 {
		name = string(letters[:40])
	}
	if name == "" {
		return otherwise
	}
	return name
}

// AddGuest 请一个人，返回他的访问码。码只在这时候看得到，个人的链接里带的也是它。
func (k *Keys) AddGuest(name string, books []string) (Guest, string, error) {
	code := random(12)
	it := Guest{ID: loose(random(8)), Name: shortName(name, "客人"), Hash: hashOf(loose(code)), Books: slices.Clone(books), Created: k.now().UTC().Truncate(time.Second)}
	k.mu.Lock()
	defer k.mu.Unlock()
	k.state.Guests = append(k.state.Guests, it)
	return it, code, disk.Save(k.file, &k.state)
}

// Guests 是请了的人。
func (k *Keys) Guests() []Guest {
	k.mu.Lock()
	defer k.mu.Unlock()
	out := slices.Clone(k.state.Guests)
	for i := range out {
		out[i].Books = slices.Clone(out[i].Books)
	}
	return out
}

// ChangeGuest 改他能看哪几本。
func (k *Keys) ChangeGuest(id string, books []string) error {
	k.mu.Lock()
	defer k.mu.Unlock()
	for i := range k.state.Guests {
		if k.state.Guests[i].ID == id {
			k.state.Guests[i].Books = slices.Clone(books)
		}
	}
	return disk.Save(k.file, &k.state)
}

// RenewGuest 换一个访问码，原来的码、链接和开着的都作废。
func (k *Keys) RenewGuest(id string) (Guest, string, error) {
	code := random(12)
	k.mu.Lock()
	defer k.mu.Unlock()
	for i := range k.state.Guests {
		if it := &k.state.Guests[i]; it.ID == id {
			it.Hash = hashOf(loose(code))
			k.dropPasses(id)
			return *it, code, disk.Save(k.file, &k.state)
		}
	}
	return Guest{}, "", ErrWrong
}

// RemoveGuest 收回一个人的访问码，开着的也马上看不到。
func (k *Keys) RemoveGuest(id string) error {
	k.mu.Lock()
	defer k.mu.Unlock()
	k.state.Guests = slices.DeleteFunc(k.state.Guests, func(it Guest) bool { return it.ID == id })
	k.dropPasses(id)
	return disk.Save(k.file, &k.state)
}

func (k *Keys) dropPasses(id string) {
	maps.DeleteFunc(k.state.Passes, func(_ string, it pass) bool { return it.Guest == id })
}

// Enter 用访问码换一张条子。每个人的都比一遍，花的时间和像不像没有关系。
func (k *Keys) Enter(code string) (string, error) {
	hash := []byte(hashOf(loose(code)))
	k.mu.Lock()
	defer k.mu.Unlock()
	found := -1
	for i := range k.state.Guests {
		if subtle.ConstantTimeCompare([]byte(k.state.Guests[i].Hash), hash) == 1 {
			found = i
		}
	}
	if found < 0 {
		return "", ErrWrong
	}
	k.state.Guests[found].Seen = k.now().UTC().Truncate(time.Second)
	return k.let(k.state.Guests[found].ID)
}

// EnterAsHost 给站主自己一张条子。
func (k *Keys) EnterAsHost() (string, error) {
	k.mu.Lock()
	defer k.mu.Unlock()
	return k.let(Host)
}

// let 要在拿着锁的时候叫。
func (k *Keys) let(who string) (string, error) {
	data := make([]byte, 32)
	_, _ = rand.Read(data)
	token := base64.RawURLEncoding.EncodeToString(data)
	now := k.now()
	maps.DeleteFunc(k.state.Passes, func(_ string, it pass) bool { return it.Until.Before(now) })
	var own []string
	for hash, it := range k.state.Passes {
		if it.Guest == who {
			own = append(own, hash)
		}
	}
	slices.SortFunc(own, func(a, b string) int { return k.state.Passes[a].Until.Compare(k.state.Passes[b].Until) })
	for len(own) >= maxPasses {
		delete(k.state.Passes, own[0])
		own = own[1:]
	}
	if k.state.Passes == nil {
		k.state.Passes = map[string]pass{}
	}
	k.state.Passes[hashOf(token)] = pass{who, now.Add(sessionLife).UTC().Truncate(time.Second)}
	return token, disk.Save(k.file, &k.state)
}

// GuestOf 看条子是谁的。isHost 是站主自己。常来的自动往后延。
func (k *Keys) GuestOf(token string) (guest Guest, isHost, ok bool) {
	if token == "" {
		return Guest{}, false, false
	}
	k.mu.Lock()
	defer k.mu.Unlock()
	it, known := k.state.Passes[hashOf(token)]
	now := k.now()
	if !known || it.Until.Before(now) {
		return Guest{}, false, false
	}
	if it.Guest != Host {
		at := slices.IndexFunc(k.state.Guests, func(one Guest) bool { return one.ID == it.Guest })
		if at < 0 {
			return Guest{}, false, false
		}
		guest = k.state.Guests[at]
		guest.Books = slices.Clone(guest.Books)
		if now.Sub(guest.Seen) > time.Hour {
			k.state.Guests[at].Seen = now.UTC().Truncate(time.Second)
			it.Until = now.Add(sessionLife).UTC().Truncate(time.Second)
			k.state.Passes[hashOf(token)] = it
			_ = disk.Save(k.file, &k.state)
		}
	}
	return guest, it.Guest == Host, true
}

// Leave 作废一张条子。
func (k *Keys) Leave(token string) error {
	k.mu.Lock()
	defer k.mu.Unlock()
	if _, known := k.state.Passes[hashOf(token)]; !known {
		return nil
	}
	delete(k.state.Passes, hashOf(token))
	return disk.Save(k.file, &k.state)
}
