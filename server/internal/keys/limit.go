package keys

import (
	"sync"
	"time"
)

// Limit 限制同一个地方来的次数：一段时间里最多几次，慢慢恢复。
type Limit struct {
	Most int
	Per  time.Duration

	mu   sync.Mutex
	used map[string]bucket
	now  func() time.Time
}

type bucket struct {
	left float64
	last time.Time
}

// NewLimit 是每 per 这么久最多 most 次。
func NewLimit(most int, per time.Duration) *Limit {
	return &Limit{Most: most, Per: per, used: map[string]bucket{}, now: time.Now}
}

func (l *Limit) at(who string) bucket {
	now := l.now()
	it, known := l.used[who]
	if !known {
		return bucket{float64(l.Most), now}
	}
	it.left = min(float64(l.Most), it.left+now.Sub(it.last).Seconds()/l.Per.Seconds()*float64(l.Most))
	it.last = now
	return it
}

// Allows 看还能不能来，不算次数。
func (l *Limit) Allows(who string) bool {
	l.mu.Lock()
	defer l.mu.Unlock()
	return l.at(who).left >= 1
}

// Take 用掉一次，已经用完了返回 false。
func (l *Limit) Take(who string) bool {
	l.mu.Lock()
	defer l.mu.Unlock()
	it := l.at(who)
	if it.left < 1 {
		return false
	}
	it.left--
	l.used[who] = it
	// 记的人太多时，把已经恢复满的忘掉。
	if len(l.used) > 4096 {
		for key := range l.used {
			if l.at(key).left >= float64(l.Most) {
				delete(l.used, key)
			}
		}
	}
	return true
}
