package text

// cursor 是正在看的一行，和看到了哪里。制表符按 4 列一格算。抄一份就能往前试着看，不成再退回来。
type cursor struct {
	text string
	// start 到 end 是这一行，不含换行符；next 是下一行的开头。
	start, end, next int
	offset, column   int
	// head 是从 offset 起第一个不是空白的字。
	head, headColumn int
	blank            bool
	// pad 是一个制表符只用掉了一半时，剩下要补成空格的列数。
	pad int
}

func (c *cursor) indent() int { return c.headColumn - c.column }

func (c *cursor) sign() byte {
	if c.head < c.end {
		return c.text[c.head]
	}
	return 0
}

func (c *cursor) read() {
	c.start = c.next
	c.end = lineEnd(c.text, c.start)
	c.next = afterNewline(c.text, c.end)
	c.offset, c.column, c.head, c.headColumn, c.pad = c.start, 0, c.start, 0, 0
	// 文件开头的 BOM 不算内容。
	if c.start == 0 && len(c.text) >= 3 && c.text[:3] == "\uFEFF" {
		c.offset = 3
	}
	c.findHead()
}

func (c *cursor) findHead() {
	if c.head <= c.offset {
		c.head, c.headColumn = c.offset, c.column
	scan:
		for ; c.head < c.end; c.head++ {
			switch c.text[c.head] {
			case ' ':
				c.headColumn++
			case '\t':
				c.headColumn += 4 - c.headColumn%4
			default:
				break scan
			}
		}
	}
	c.blank = c.head >= c.end
}

func (c *cursor) skipTo(place int) {
	for ; c.offset < place && c.offset < c.end; c.offset++ {
		if c.text[c.offset] == '\t' {
			c.column += 4 - c.column%4
		} else {
			c.column++
		}
	}
	c.pad = 0
	c.findHead()
}

func (c *cursor) skipColumns(columns int) {
	for columns > 0 && c.offset < c.end {
		width := 1
		if c.text[c.offset] == '\t' {
			width = 4 - c.column%4
		}
		used := min(columns, width)
		c.column, columns, c.pad = c.column+used, columns-used, width-used
		if c.pad == 0 {
			c.offset++
		}
	}
	c.findHead()
}

// skipBlank 过去紧挨着的一个空格，或者制表符的一列。
func (c *cursor) skipBlank() {
	if c.offset < c.end && isBlank(c.text[c.offset]) {
		c.skipColumns(1)
	}
}

func (c *cursor) skipQuoteMark() bool {
	if c.indent() >= 4 || c.sign() != '>' {
		return false
	}
	c.skipTo(c.head + 1)
	c.skipBlank()
	return true
}

func (c *cursor) blankFrom(from int) bool { return skipBlanks(c.text, from, c.end) == c.end }

func (c *cursor) isMathFence() bool {
	return c.indent() < 4 && c.sign() == '$' && run(c.text, '$', c.head) == 2 && c.blankFrom(c.head+2)
}
