package tex

import (
	"encoding/xml"
	"io"
	"os"
	"strings"
	"testing"
	"time"
)

// samples 是常见的写法，都要排得出来。
var samples = []string{
	`E = mc^2`, `x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}`, `\sum_{i=1}^{n} i = \frac{n(n+1)}{2}`, `\int_0^\infty e^{-x^2}\,dx = \frac{\sqrt{\pi}}{2}`,
	`T(t) = T_{\text{室}} + (T_0 - T_{\text{室}})\,e^{-kt}, \qquad t = \frac{1}{k}\ln\frac{T_0 - T_{\text{室}}}{T - T_{\text{室}}}`,
	`\lim_{x \to 0} \frac{\sin x}{x} = 1`, `\left( \frac{a}{b} \right)^{n}`, `f'(x) = \lim_{h\to0}\frac{f(x+h)-f(x)}{h}`, `f''_{xy}(x)`,
	`A = \begin{pmatrix} a & b \\ c & d \end{pmatrix}`, `f(x) = \begin{cases} x^2 & x \ge 0 \\ -x & \text{其他情况} \end{cases}`,
	`\begin{aligned} a &= b + c \\ &= d + e + f \end{aligned}`, `\begin{align*} x &= 1 & y &= 2 \\ z &= 3 & w &= 4 \end{align*}`,
	`\mathbb{R}^n \to \mathbb{C}`, `\mathcal{L}(\theta) = -\sum_i \log p(x_i \mid \theta)`, `\hat{y} = \vec{w} \cdot \vec{x} + b`, `\overline{AB} \parallel \overrightarrow{CD}`,
	`\underbrace{a + b + \cdots + z}_{26\text{ 个}}`, `\binom{n}{k} = \frac{n!}{k!(n-k)!}`, `\nabla \times \mathbf{E} = -\frac{\partial \mathbf{B}}{\partial t}`,
	`\oint_{\partial S} \mathbf{B} \cdot d\boldsymbol{\ell} = \mu_0 I`, `a \not= b, \; a \notin S, \; \{x \mid x > 0\}`, `\operatorname*{arg\,max}_{x} f(x)`, `x \equiv 1 \pmod{7}`,
	`\sqrt[3]{x+y}`, `\left. \frac{df}{dx} \right|_{x=0}`, `\Bigl( \sum_i x_i \Bigr)`, `A \xrightarrow[\text{加热}]{\text{催化剂}} B`, `|x| \le \|v\|`,
	`e^{i\pi} + 1 = 0 \tag{1}`, `a \over b`, `{n \choose k}`, `\prod_{\substack{p \le n \\ p \text{ 素数}}} p`, `3.14 \times 10^{-5}`, `\bf x + y`, `水温 = 85`,
	`\begin{array}{l|c} a & b \\ \hline c & d \end{array}`, `\boxed{x = 1}`, `\displaystyle \sum_{i} x_i`, `x_1^2 + x_2^{2}`, `α + β \leq γ`, `\det A = \begin{vmatrix} a & b \\ c & d \end{vmatrix}`,
	"a % 注释\n+ b", `\left\{ x \,\middle|\, x > 0 \right\}`, `2\sin^2\theta + \cos 2\theta = 1`, `\lfloor x \rfloor`, `H_2O`, `^{14}_{6}\mathrm{C}`, `\text{若 $x>0$ 则}`,
}

func Test常见的都排得出来(t *testing.T) {
	for _, source := range samples {
		for _, display := range []bool{false, true} {
			got, ok := MathML(source, display)
			if !ok {
				t.Errorf("排不出来：%s", source)
				continue
			}
			checkShape(t, source, got)
		}
	}
	// 给人看的一页，TEX_SHOW=文件 时写出来。
	if at := os.Getenv("TEX_SHOW"); at != "" {
		var out strings.Builder
		for _, source := range samples {
			got, _ := MathML(source, true)
			out.WriteString("<div>" + got + "</div>\n")
		}
		if err := os.WriteFile(at, []byte(out.String()), 0o600); err != nil {
			t.Fatal(err)
		}
	}
}

// checkShape 看标签有没有配好对，以及上下标、分数这些的孩子数目对不对，不对浏览器会标红。
func checkShape(t *testing.T, source, got string) {
	t.Helper()
	want := map[string]int{"mfrac": 2, "msub": 2, "msup": 2, "msubsup": 3, "munder": 2, "mover": 2, "munderover": 3, "mroot": 2, "semantics": 2}
	decoder := xml.NewDecoder(strings.NewReader(got))
	type open struct {
		name  string
		count int
	}
	var stack []open
	for {
		token, err := decoder.Token()
		if err == io.EOF {
			break
		}
		if err != nil {
			t.Fatalf("%q 写坏了：%v\n%s", source, err, got)
		}
		switch it := token.(type) {
		case xml.StartElement:
			if len(stack) > 0 {
				stack[len(stack)-1].count++
			}
			stack = append(stack, open{name: it.Name.Local})
		case xml.EndElement:
			last := stack[len(stack)-1]
			stack = stack[:len(stack)-1]
			if number, isCounted := want[last.name]; isCounted && number != last.count {
				t.Errorf("%q 的 %s 有 %d 个孩子\n%s", source, last.name, last.count, got)
			}
		}
	}
}

func Test看不懂就放原文(t *testing.T) {
	for _, source := range []string{`\unknowncommand x`, `\frac{a}`, `{a`, `a}`, `\left( x`, `\begin{pmatrix} a`, `\begin{a}x\end{b}`, `x_1_2`, `a $ b`, `\`, `#`, strings.Repeat("{", 5000), strings.Repeat(`\hat `, 100) + "x", strings.Repeat("x", most+1)} {
		if got, ok := MathML(source, false); ok {
			t.Errorf("%.40q 不该排出来：%s", source, got)
		}
	}
}

func Test不会混进标签(t *testing.T) {
	for _, source := range []string{`\text{<script>alert(1)</script>}`, `a<b>c`, `\operatorname{<img src=x>}`, `\tag{<b>} x`, `<"&`, `\text{&lt;b&gt;}`} {
		got, ok := MathML(source, true)
		if !ok {
			continue
		}
		checkShape(t, source, got)
		if strings.Contains(got, "<script") || strings.Contains(got, "<img") || strings.Contains(got, "<b>") {
			t.Errorf("%q 混进了标签：%s", source, got)
		}
	}
}

func Test长公式不慢(t *testing.T) {
	for _, one := range []string{`\frac{a}{`, `x^{`, `\left(`, `\sqrt{`, `a_b `, `& `, `\\ `, `'`, `\text{a}`, `\hat `, `{a \over `, `\text{$`, `\begin{matrix}`} {
		start := time.Now()
		MathML(strings.Repeat(one, most/len(one)), true)
		if spent := time.Since(start); spent > time.Second {
			t.Errorf("%q 重复很多遍用了 %v", one, spent)
		}
	}
}

func Fuzz公式(f *testing.F) {
	for _, source := range samples {
		f.Add(source)
	}
	f.Fuzz(func(t *testing.T, source string) {
		if !strings.ContainsFunc(source, func(r rune) bool {
			return r < ' ' && r != '\n' && r != '\t' && r != '\r' || r == 0xFFFD || r >= 0xFFFE && r <= 0xFFFF
		}) {
			if got, ok := MathML(source, true); ok {
				checkShape(t, source, got)
			}
		}
	})
}
