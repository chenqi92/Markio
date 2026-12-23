package text

import "unicode"

// 强调、删除线、高亮的配对，算法和 CommonMark 的一样，挨着中日韩文字时放宽。

// sign 是一串同样的记号。配成对的从中间往外用掉，剩下 low 到 high 是文字。length 是原来有多长。
type sign struct {
	c                 byte
	low, high, length int
	canOpen, canClose bool
	before, after     int
}

func (p *inline) addSign(c byte) {
	from, length := p.at, run(p.s, c, p.at)
	p.at += length
	// `~` 最多两个，`==` 正好两个。
	if c == '~' && length > 2 || c == '=' && length != 2 {
		return
	}
	before, twoBefore := p.runesBefore(from)
	after := p.signAfter(p.at)
	canOpen, canClose := flanks(before, twoBefore, after)
	switch {
	case c == '_':
		near := before
		if isSelector(before) {
			near = twoBefore
		}
		canOpen, canClose = canOpen && (!canClose || isSign(near)), canClose && (!canOpen || isSign(after))
	case c == '~' && length == 1:
		// “3~5 天，8~10 天”是范围，不是删除线。
		if from > 0 && isAlphabetOrNumber(runeBefore(p.s, from)) {
			canOpen = false
		}
	case c == '=':
		// “x==1 且 y==2”是比较，不是高亮。
		if from > 0 && isAlnum(p.s[from-1]) && isAlnum(at(p.s, p.at)) {
			canOpen = false
		}
	}
	if !canOpen && !canClose {
		return
	}
	p.signs = append(p.signs, sign{c, from, p.at, length, canOpen, canClose, p.lastSign, -1})
	if p.lastSign >= 0 {
		p.signs[p.lastSign].after = len(p.signs) - 1
	}
	p.lastSign = len(p.signs) - 1
}

// runesBefore 是记号前面的两个字。中间隔着的 `~`、`=` 不算。
func (p *inline) runesBefore(place int) (rune, rune) {
	first, place := p.signBefore(place)
	if !isSelector(first) {
		return first, '\n'
	}
	second, _ := p.signBefore(place)
	return first, second
}

func (p *inline) signBefore(place int) (rune, int) {
	floor := max(0, place-64)
	for place > floor && (p.s[place-1] == '~' || p.s[place-1] == '=') {
		place--
	}
	if place <= floor {
		return '\n', place
	}
	r := runeBefore(p.s, place)
	return r, place - len(string(r))
}

func (p *inline) signAfter(place int) rune {
	end := min(len(p.s), place+64)
	for place < end && (p.s[place] == '~' || p.s[place] == '=') {
		place++
	}
	if place < end {
		return runeAt(p.s, place)
	}
	return '\n'
}

// isSelector 是选字形用的附加符，本身不显示。
func isSelector(r rune) bool { return r >= 0xFE00 && r <= 0xFE0E }

// flanks：“这是**重点。**下一句”按标准规则不会加粗，中文里到处是这种写法，所以记号里外有一边是中日韩文字时，标点不再碍事。
func flanks(before, twoBefore, after rune) (left, right bool) {
	near := before
	if isSelector(before) {
		near = twoBefore
	}
	isQuote := before == 0xFE01 && (twoBefore == 0x2018 || twoBefore == 0x2019 || twoBefore == 0x201C || twoBefore == 0x201D)
	wide := isWide(near) || isQuote || before >= 0xE0100 && before <= 0xE01EF
	isAfterWide, isAfterSign, isNearSign := isWide(after), isSign(after), isSign(near)
	isAfterWhite, isBeforeWhite := unicode.IsSpace(after), unicode.IsSpace(before)
	left = !isAfterWhite && (!isAfterSign || isBeforeWhite || isAfterWide || wide || isNearSign)
	right = !isBeforeWhite && (isAfterWide || isWide(near) || isQuote || !isNearSign || isAfterWhite || isAfterSign)
	return left, right
}

// pairSigns 从第 bottom 个记号往后配对，配完的都不再用。
func (p *inline) pairSigns(bottom int) {
	if p.lastSign < bottom {
		return
	}
	// 找过一次没有的，下次不再往前翻那么远。
	var floors [24]int
	for i := range floors {
		floors[i] = bottom
	}
	closer := p.lastSign
	for p.signs[closer].before >= bottom {
		closer = p.signs[closer].before
	}
	for closer >= 0 {
		shut := p.signs[closer]
		if !shut.canClose {
			closer = shut.after
			continue
		}
		kind := map[byte]int{'~': 0, '_': 1, '*': 2, '=': 3}[shut.c]*6 + shut.length%3
		if shut.canOpen {
			kind += 3
		}
		opener := shut.before
		for opener >= floors[kind] && !matches(&p.signs[opener], &shut) {
			opener = p.signs[opener].before
		}
		if opener >= floors[kind] && opener >= 0 {
			closer = p.pair(opener, closer)
			continue
		}
		floors[kind] = closer
		if !shut.canOpen {
			p.removeSign(closer)
		}
		closer = shut.after
	}
	for p.lastSign >= bottom {
		p.lastSign = p.signs[p.lastSign].before
	}
	if p.lastSign >= 0 {
		p.signs[p.lastSign].after = -1
	}
}

func matches(open, shut *sign) bool {
	if !open.canOpen || open.c != shut.c {
		return false
	}
	// 一个 `~` 和两个 `~~` 不能凑成一对。
	if open.c == '~' {
		return open.length == shut.length
	}
	// 既能开头又能结尾的，两边长度加起来是 3 的倍数就不配：`***a*b**`。
	isOdd := (shut.canOpen || open.canClose) && (open.length+shut.length)%3 == 0
	return !isOdd || open.length%3 == 0 && shut.length%3 == 0
}

// pair 配成一对，返回接着看哪一个。
func (p *inline) pair(opener, closer int) int {
	open, shut := &p.signs[opener], &p.signs[closer]
	width := 1
	if open.high-open.low >= 2 && shut.high-shut.low >= 2 {
		width = 2
	}
	// 中间的都没配上，只是文字。
	open.after, shut.before = closer, opener
	kind := Emphasis
	switch {
	case open.c == '~':
		kind = Strike
	case open.c == '=':
		kind = Highlight
	case width == 2:
		kind = Strong
	}
	p.marks = append(p.marks, mark{kind: kind, start: open.high - width, from: open.high, to: shut.low, end: shut.low + width})
	open.high -= width
	shut.low += width
	if open.high == open.low {
		p.removeSign(opener)
	}
	if shut.high != shut.low {
		return closer
	}
	p.removeSign(closer)
	return shut.after
}

func (p *inline) removeSign(i int) {
	before, after := p.signs[i].before, p.signs[i].after
	if before >= 0 {
		p.signs[before].after = after
	}
	if after >= 0 {
		p.signs[after].before = before
	} else {
		p.lastSign = before
	}
}

// forgetSigns 丢掉第 bottom 个以后的记号，它们已经在链接里用完了。
func (p *inline) forgetSigns(bottom int) {
	for p.lastSign >= bottom {
		p.lastSign = p.signs[p.lastSign].before
	}
	if p.lastSign >= 0 {
		p.signs[p.lastSign].after = -1
	}
	p.signs = p.signs[:min(bottom, len(p.signs))]
}
