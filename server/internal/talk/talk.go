// Package talk 存访客问的问题和来回的话，还有哪些问题文章里没写到。
package talk

import (
	"crypto/rand"
	"encoding/base32"
	"errors"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/chenqi92/Markio/server/internal/disk"
	"github.com/chenqi92/Markio/server/internal/find"
)

// State 是一个问题轮到谁了。
type State string

const (
	// Waiting 是等站主回。
	Waiting State = "waiting"
	// Answered 是回过了，等对方。
	Answered State = "answered"
	Solved   State = "solved"
)

// Message 是说的一句话。
type Message struct {
	// Mine 是站主说的。
	Mine bool      `json:"mine,omitempty"`
	Text string    `json:"text"`
	Time time.Time `json:"time"`
}

// Thread 是一个问题，和围着它的来回。
type Thread struct {
	// ID 也是访客那边的地址，猜不出来，知道的人才能看。
	ID       string    `json:"id"`
	Question string    `json:"question"`
	State    State     `json:"state"`
	Messages []Message `json:"messages"`
	// Seen 是访客最后一次打开的时间。
	Seen time.Time `json:"seen,omitzero"`
	// Doc 是把回答写成了库里的哪一篇。
	Doc string `json:"doc,omitempty"`
}

// Updated 是最后一句话的时间。
func (t *Thread) Updated() time.Time { return t.Messages[len(t.Messages)-1].Time }

// HasNews 是站主回了以后访客还没看过。
func (t *Thread) HasNews() bool {
	last := t.Messages[len(t.Messages)-1]
	return last.Mine && last.Time.After(t.Seen)
}

func (t *Thread) clone() *Thread {
	it := *t
	it.Messages = slices.Clone(t.Messages)
	return &it
}

// Gap 是问过、文章里没写到的。
type Gap struct {
	Question string    `json:"question"`
	Count    int       `json:"count"`
	Last     time.Time `json:"last"`
	// Doc 是已经动手写的那一篇。
	Doc string `json:"doc,omitempty"`
}

const (
	// MaxText 是一次最多说多少字。
	MaxText     = 4000
	maxMessages = 200
	maxThreads  = 5000
	maxGaps     = 300
)

var (
	ErrMissing = errors.New("没有这个问题")
	ErrFull    = errors.New("存不下了")
	ErrEmpty   = errors.New("还没有写字")
	ErrLong    = errors.New("太长了")
)

// Desk 是全部问题。
type Desk struct {
	folder string
	now    func() time.Time

	mu      sync.RWMutex
	threads map[string]*Thread
	gaps    []Gap
}

// Open 读出存着的问题。
func Open(folder string) (*Desk, error) {
	d := &Desk{folder: folder, now: time.Now, threads: map[string]*Thread{}}
	files, err := filepath.Glob(filepath.Join(folder, "talk", "*.json"))
	if err != nil {
		return nil, err
	}
	for _, file := range files {
		it := &Thread{}
		if err := disk.Load(file, it); err != nil {
			return nil, err
		}
		if it.ID != "" && len(it.Messages) > 0 {
			d.threads[it.ID] = it
		}
	}
	return d, disk.Load(d.gapFile(), &d.gaps)
}

func (d *Desk) gapFile() string { return filepath.Join(d.folder, "gaps.json") }

func (d *Desk) save(it *Thread) error {
	return disk.Save(filepath.Join(d.folder, "talk", it.ID+".json"), it)
}

func newID() string {
	data := make([]byte, 15)
	_, _ = rand.Read(data)
	return strings.ToLower(base32.StdEncoding.EncodeToString(data))
}

func tidy(words string) (string, error) {
	words = strings.TrimSpace(strings.ReplaceAll(words, "\r\n", "\n"))
	if words == "" {
		return "", ErrEmpty
	}
	if len([]rune(words)) > MaxText {
		return "", ErrLong
	}
	return words, nil
}

// Ask 留下一个新问题。
func (d *Desk) Ask(words string) (*Thread, error) {
	words, err := tidy(words)
	if err != nil {
		return nil, err
	}
	now := d.now().UTC()
	question, _, _ := strings.Cut(words, "\n")
	if letters := []rune(question); len(letters) > 80 {
		question = string(letters[:79]) + "…"
	}
	it := &Thread{ID: newID(), Question: question, State: Waiting, Seen: now, Messages: []Message{{Text: words, Time: now}}}
	d.mu.Lock()
	defer d.mu.Unlock()
	if len(d.threads) >= maxThreads {
		return nil, ErrFull
	}
	if err := d.save(it); err != nil {
		return nil, err
	}
	d.threads[it.ID] = it
	return it.clone(), nil
}

func (d *Desk) change(id string, how func(*Thread) error) (*Thread, error) {
	d.mu.Lock()
	defer d.mu.Unlock()
	so := d.threads[id]
	if so == nil {
		return nil, ErrMissing
	}
	it := so.clone()
	if err := how(it); err != nil {
		return nil, err
	}
	if err := d.save(it); err != nil {
		return nil, err
	}
	d.threads[id] = it
	return it.clone(), nil
}

// Say 接着说一句。mine 是站主说的。
func (d *Desk) Say(id, words string, mine bool) (*Thread, error) {
	words, err := tidy(words)
	if err != nil {
		return nil, err
	}
	return d.change(id, func(it *Thread) error {
		if len(it.Messages) >= maxMessages {
			return ErrFull
		}
		now := d.now().UTC()
		it.Messages = append(it.Messages, Message{mine, words, now})
		it.State = Waiting
		if mine {
			it.State = Answered
		} else {
			it.Seen = now
		}
		return nil
	})
}

// SetState 改成解决了，或者重新打开。
func (d *Desk) SetState(id string, state State) (*Thread, error) {
	return d.change(id, func(it *Thread) error {
		if state == Waiting && it.Messages[len(it.Messages)-1].Mine {
			state = Answered
		}
		it.State = state
		return nil
	})
}

// Visit 记下访客看过了，返回那个问题。
func (d *Desk) Visit(id string) (*Thread, error) {
	so := d.Find(id)
	if so == nil {
		return nil, ErrMissing
	}
	if !so.HasNews() {
		return so, nil
	}
	return d.change(id, func(it *Thread) error {
		it.Seen = d.now().UTC()
		return nil
	})
}

// SetDoc 记下写成了哪一篇。
func (d *Desk) SetDoc(id, doc string) error {
	_, err := d.change(id, func(it *Thread) error {
		it.Doc = doc
		return nil
	})
	return err
}

// Remove 删掉一个问题。
func (d *Desk) Remove(id string) error {
	d.mu.Lock()
	defer d.mu.Unlock()
	if d.threads[id] == nil {
		return ErrMissing
	}
	if err := os.Remove(filepath.Join(d.folder, "talk", id+".json")); err != nil && !errors.Is(err, os.ErrNotExist) {
		return err
	}
	delete(d.threads, id)
	return nil
}

// Find 找一个问题，没有是空的。
func (d *Desk) Find(id string) *Thread {
	d.mu.RLock()
	defer d.mu.RUnlock()
	if it := d.threads[id]; it != nil {
		return it.clone()
	}
	return nil
}

// Threads 是全部问题：等着回的在前，等得久的更前；别的按最后一句话的时间，新的在前。
func (d *Desk) Threads() []*Thread {
	d.mu.RLock()
	defer d.mu.RUnlock()
	out := make([]*Thread, 0, len(d.threads))
	for _, it := range d.threads {
		out = append(out, it.clone())
	}
	rank := map[State]int{Waiting: 0, Answered: 1, Solved: 2}
	slices.SortFunc(out, func(a, b *Thread) int {
		if by := rank[a.State] - rank[b.State]; by != 0 {
			return by
		}
		if a.State == Waiting {
			return a.Updated().Compare(b.Updated())
		}
		return b.Updated().Compare(a.Updated())
	})
	return out
}

// Waiting 是有几个等着回。
func (d *Desk) Waiting() (count int) {
	d.mu.RLock()
	defer d.mu.RUnlock()
	for _, it := range d.threads {
		if it.State == Waiting {
			count++
		}
	}
	return count
}

// Miss 记下一个文章里没写到的问题，说法差不多的并在一起。手机号、邮箱这些先遮掉。
func (d *Desk) Miss(question string) error {
	question = Redact(strings.Join(strings.Fields(question), " "))
	if letters := []rune(question); len(letters) < 2 || len(letters) > 120 || len(find.Terms(question)) == 0 {
		return nil
	}
	d.mu.Lock()
	defer d.mu.Unlock()
	now := d.now().UTC()
	for i := range d.gaps {
		if it := &d.gaps[i]; it.Question == question || find.Alike(it.Question, question) >= .75 {
			it.Count++
			it.Last = now
			return disk.Save(d.gapFile(), d.gaps)
		}
	}
	d.gaps = append(d.gaps, Gap{Question: question, Count: 1, Last: now})
	if len(d.gaps) > maxGaps {
		sortGaps(d.gaps)
		d.gaps = d.gaps[:maxGaps]
	}
	return disk.Save(d.gapFile(), d.gaps)
}

func sortGaps(gaps []Gap) {
	slices.SortStableFunc(gaps, func(a, b Gap) int {
		if by := b.Count - a.Count; by != 0 {
			return by
		}
		return b.Last.Compare(a.Last)
	})
}

// Gaps 是还没写到的问题，问得多的在前。
func (d *Desk) Gaps() []Gap {
	d.mu.RLock()
	defer d.mu.RUnlock()
	out := slices.Clone(d.gaps)
	sortGaps(out)
	return out
}

// ChangeGap 改一个没写到的问题，返回 false 就是不要了。
func (d *Desk) ChangeGap(question string, how func(*Gap) bool) error {
	d.mu.Lock()
	defer d.mu.Unlock()
	for i := range d.gaps {
		if d.gaps[i].Question == question {
			if !how(&d.gaps[i]) {
				d.gaps = slices.Delete(d.gaps, i, i+1)
			}
			return disk.Save(d.gapFile(), d.gaps)
		}
	}
	return ErrMissing
}
