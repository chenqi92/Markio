// Package talk 存访客问的问题和来回的话，还有哪些问题文章里没写到。
package talk

import (
	"crypto/rand"
	"encoding/base32"
	"errors"
	"log"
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
	// Spam 是站主标成垃圾的，存满了先清它们。
	Spam State = "spam"
)

// rank 是先后：等着回的在前。存满了从最后面的清起。
var rank = map[State]int{Waiting: 0, Answered: 1, Solved: 2, Spam: 3}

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
	// Told 是提醒过站主的那一句是什么时候说的，后来又说了的要再提醒。
	Told time.Time `json:"told,omitzero"`
}

// Updated 是最后一句话的时间。
func (t *Thread) Updated() time.Time { return t.Messages[len(t.Messages)-1].Time }

// HasNews 是站主回了以后访客还没看过。
func (t *Thread) HasNews() bool {
	last := t.Messages[len(t.Messages)-1]
	return last.Mine && last.Time.After(t.Seen)
}

// untold 是站主还没被提醒过的那几句。
func (t *Thread) untold() (out []Message) {
	for _, it := range t.Messages {
		if !it.Mine && it.Time.After(t.Told) {
			out = append(out, it)
		}
	}
	return out
}

// Asked 是还没提醒过站主的一个问题。
type Asked struct {
	*Thread
	// Last 是没提醒过的最后一句，HasContact 是里面留了联系方式。
	Last       Message
	HasContact bool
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
	// most 是最多存几个问题。
	most int
	// unreadable 是打开时读不出来、跳过了的文件。
	unreadable []string

	mu      sync.RWMutex
	threads map[string]*Thread
	gaps    []Gap
}

// Open 读出存着的问题。读不出来的跳过，文件留在原处。
func Open(folder string) (*Desk, error) {
	d := &Desk{folder: folder, now: time.Now, most: maxThreads, threads: map[string]*Thread{}}
	files, err := os.ReadDir(filepath.Join(folder, "talk"))
	if err != nil && !errors.Is(err, os.ErrNotExist) {
		return nil, err
	}
	for _, file := range files {
		if strings.HasPrefix(file.Name(), ".") || filepath.Ext(file.Name()) != ".json" {
			continue
		}
		it := &Thread{}
		if err := disk.Load(d.file(file.Name()), it); err != nil || it.ID == "" || len(it.Messages) == 0 {
			d.unreadable = append(d.unreadable, file.Name())
			continue
		}
		d.threads[it.ID] = it
	}
	return d, disk.Rescue(d.gapFile(), &d.gaps)
}

// Unreadable 是读不出来的几个文件，已经收拾掉的不算。
func (d *Desk) Unreadable() []string {
	return slices.DeleteFunc(slices.Clone(d.unreadable), func(name string) bool {
		_, err := os.Stat(d.file(name))
		return errors.Is(err, os.ErrNotExist)
	})
}

func (d *Desk) file(name string) string { return filepath.Join(d.folder, "talk", name) }

func (d *Desk) gapFile() string { return filepath.Join(d.folder, "gaps.json") }

func (d *Desk) save(it *Thread) error {
	return disk.Save(d.file(it.ID+".json"), it)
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
	// 新的存好了才清旧的，磁盘满了也不会白丢一个。
	if err := d.save(it); err != nil {
		return nil, err
	}
	d.makeRoom()
	d.threads[it.ID] = it
	return it.clone(), nil
}

// makeRoom 存满了就清掉一个，不能因为有人灌水就谁都问不了。垃圾先走，再是解决了的，同样的里面早的先走。
func (d *Desk) makeRoom() {
	for len(d.threads) >= d.most {
		var last *Thread
		for _, it := range d.threads {
			if last == nil || rank[it.State] > rank[last.State] || it.State == last.State && it.Updated().Before(last.Updated()) {
				last = it
			}
		}
		if err := d.remove(last.ID); err != nil {
			log.Print("存满了，旧的清不掉：", err)
			return
		}
		if last.State == Waiting {
			log.Printf("存着的 %d 个问题都还没回，清掉了最早的 %s", d.most, last.ID)
		}
	}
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
		switch {
		case mine:
			it.State = Answered
			return nil
		case it.State != Spam:
			it.State = Waiting
		}
		it.Seen = now
		return nil
	})
}

// SetState 改成解决了、是垃圾，或者重新打开。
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
	return d.remove(id)
}

func (d *Desk) remove(id string) error {
	if err := os.Remove(d.file(id + ".json")); err != nil && !errors.Is(err, os.ErrNotExist) {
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

// Due 看要不要提醒站主：有一个问题在 waited 之前就问了还没回，或者在 left 之前留了联系方式。
// 要提醒时把等着的、没提醒过的一起给出来，一批只说一次；问得早的在前。
func (d *Desk) Due(waited, left time.Time) []Asked {
	d.mu.RLock()
	defer d.mu.RUnlock()
	var out []Asked
	isDue := false
	for _, it := range d.threads {
		fresh := it.untold()
		if it.State != Waiting || len(fresh) == 0 {
			continue
		}
		one := Asked{Thread: it.clone(), Last: fresh[len(fresh)-1]}
		one.HasContact = slices.ContainsFunc(fresh, func(it Message) bool { return HasContact(it.Text) })
		out = append(out, one)
		isDue = isDue || !fresh[0].Time.After(waited) || one.HasContact && !one.Last.Time.After(left)
	}
	if !isDue {
		return nil
	}
	slices.SortFunc(out, func(a, b Asked) int { return a.Last.Time.Compare(b.Last.Time) })
	return out
}

// MarkTold 记下这几个提醒过了。
func (d *Desk) MarkTold(asked []Asked) error {
	var problem error
	for _, it := range asked {
		_, err := d.change(it.ID, func(one *Thread) error {
			one.Told = it.Last.Time
			return nil
		})
		if err != nil && !errors.Is(err, ErrMissing) {
			problem = err
		}
	}
	return problem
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
