package web

import (
	"maps"
	"path/filepath"
	"slices"
	"sync"
	"time"

	"github.com/chenqi92/Markio/server/internal/disk"
)

// spent 是一天里问了模型几次、用了多少。
type spent struct {
	Asks int `json:"asks"`
	In   int `json:"in"`
	Out  int `json:"out"`
}

func (s spent) total() int { return s.In + s.Out }

// Total 是读进去的和写出来的加在一起。
func (s spent) Total() int { return s.total() }

// meter 管一天的上限。正在写的先按最多算上，几个人同时问也不会超。
type meter struct {
	file string
	zone func() *time.Location
	now  func() time.Time

	mu   sync.Mutex
	days map[string]spent
	held int
}

// daysKept 是记多少天。
const daysKept = 31

func openMeter(folder string, zone func() *time.Location) (*meter, error) {
	m := &meter{file: filepath.Join(folder, "usage.json"), zone: zone, now: time.Now, days: map[string]spent{}}
	if err := disk.Rescue(m.file, &m.days); err != nil {
		return nil, err
	}
	if m.days == nil {
		m.days = map[string]spent{}
	}
	return m, nil
}

func (m *meter) day() string { return m.now().In(m.zone()).Format(time.DateOnly) }

func (m *meter) today() spent {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.days[m.day()]
}

// take 先占下 most 这么多，装不下返回 false。用完了叫 settle 说真正用了多少。
func (m *meter) take(budget, most int) (settle func(in, out int), ok bool) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.days[m.day()].total()+m.held+most > budget {
		return nil, false
	}
	m.held += most
	isSettled := false
	return func(in, out int) {
		m.mu.Lock()
		defer m.mu.Unlock()
		if isSettled {
			return
		}
		isSettled = true
		m.held -= most
		day := m.day()
		it := m.days[day]
		m.days[day] = spent{it.Asks + 1, it.In + in, it.Out + out}
		for len(m.days) > daysKept {
			delete(m.days, slices.Min(slices.Collect(maps.Keys(m.days))))
		}
		_ = disk.Save(m.file, m.days)
	}, true
}
