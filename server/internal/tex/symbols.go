package tex

import "strings"

// table 把“名字 字符”一对一对的清单读成表。
func table(list string) map[string]string {
	words, out := strings.Fields(list), map[string]string{}
	for i := 0; i+1 < len(words); i += 2 {
		out[words[i]] = words[i+1]
	}
	return out
}

// letters 是当成字母的。
var letters = table(`
alpha α beta β gamma γ delta δ epsilon ϵ varepsilon ε zeta ζ eta η theta θ vartheta ϑ iota ι kappa κ varkappa ϰ lambda λ mu μ nu ν xi ξ omicron ο
pi π varpi ϖ rho ρ varrho ϱ sigma σ varsigma ς tau τ upsilon υ phi ϕ varphi φ chi χ psi ψ omega ω digamma ϝ
ell ℓ hbar ℏ hslash ℏ imath ı jmath ȷ wp ℘ partial ∂ eth ð Re ℜ Im ℑ`)

// signs 也是当成字母的，但是站直。
var signs = table(`
Gamma Γ Delta Δ Theta Θ Lambda Λ Xi Ξ Pi Π Sigma Σ Upsilon Υ Phi Φ Psi Ψ Omega Ω
infty ∞ nabla ∇ emptyset ∅ varnothing ∅ aleph ℵ beth ℶ gimel ℷ forall ∀ exists ∃ nexists ∄ neg ¬ lnot ¬ top ⊤ bot ⊥ angle ∠ measuredangle ∡ sphericalangle ∢
prime ′ backprime ‵ degree ° triangle △ square □ Box □ Diamond ◊ lozenge ◊ blacksquare ■ qed ∎ bigstar ★ clubsuit ♣ diamondsuit ♢ heartsuit ♡ spadesuit ♠ flat ♭ natural ♮ sharp ♯
checkmark ✓ dagger † ddagger ‡ S § P ¶ copyright © pounds £ yen ¥ euro € AA Å mho ℧ complement ∁ Bbbk 𝕜
ldots … dots … dotsc … dotso … cdots ⋯ dotsb ⋯ dotsm ⋯ dotsi ⋯ vdots ⋮ ddots ⋱ surd √`)

// joins 是二元运算。
var joins = table(`
pm ± mp ∓ times × div ÷ cdot ⋅ ast ∗ star ⋆ circ ∘ bullet ∙ cap ∩ cup ∪ uplus ⊎ sqcap ⊓ sqcup ⊔ vee ∨ lor ∨ wedge ∧ land ∧ setminus ∖ smallsetminus ∖ wr ≀ amalg ⨿
oplus ⊕ ominus ⊖ otimes ⊗ oslash ⊘ odot ⊙ bigcirc ◯ dagger † ddagger ‡ ltimes ⋉ rtimes ⋊ bowtie ⋈ boxplus ⊞ boxtimes ⊠ boxminus ⊟ boxdot ⊡ diamond ⋄ triangleleft ◃ triangleright ▹ curlywedge ⋏ curlyvee ⋎ intercal ⊺ And &`)

// relations 是关系和箭头。
var relations = table(`
leq ≤ le ≤ geq ≥ ge ≥ neq ≠ ne ≠ equiv ≡ approx ≈ cong ≅ sim ∼ simeq ≃ asymp ≍ doteq ≐ propto ∝ varpropto ∝ prec ≺ succ ≻ preceq ⪯ succeq ⪰ ll ≪ gg ≫ lll ⋘ ggg ⋙ leqslant ⩽ geqslant ⩾
lesssim ≲ gtrsim ≳ approxeq ≊ thickapprox ≈ thicksim ∼ triangleq ≜ coloneqq ≔ eqqcolon ≕ eqcirc ≖ circeq ≗ nless ≮ ngtr ≯ nleq ≰ ngeq ≱ lneq ⪇ gneq ⪈
subset ⊂ supset ⊃ subseteq ⊆ supseteq ⊇ subsetneq ⊊ supsetneq ⊋ nsubseteq ⊈ nsupseteq ⊉ sqsubset ⊏ sqsupset ⊐ sqsubseteq ⊑ sqsupseteq ⊒ in ∈ ni ∋ owns ∋ notin ∉
mid ∣ nmid ∤ parallel ∥ nparallel ∦ perp ⟂ vdash ⊢ dashv ⊣ models ⊨ vDash ⊨ Vdash ⊩ nvdash ⊬ smile ⌣ frown ⌢ trianglelefteq ⊴ trianglerighteq ⊵ vartriangleleft ⊲ vartriangleright ⊳
to → rightarrow → gets ← leftarrow ← leftrightarrow ↔ Rightarrow ⇒ Leftarrow ⇐ Leftrightarrow ⇔ longrightarrow ⟶ longleftarrow ⟵ longleftrightarrow ⟷ Longrightarrow ⟹ Longleftarrow ⟸ Longleftrightarrow ⟺ implies ⟹ impliedby ⟸ iff ⟺
mapsto ↦ longmapsto ⟼ uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ Updownarrow ⇕ nearrow ↗ searrow ↘ swarrow ↙ nwarrow ↖ hookrightarrow ↪ hookleftarrow ↩
rightharpoonup ⇀ rightharpoondown ⇁ leftharpoonup ↼ leftharpoondown ↽ rightleftharpoons ⇌ leftrightharpoons ⇋ rightleftarrows ⇄ rightrightarrows ⇉ twoheadrightarrow ↠ leadsto ⇝ rightsquigarrow ⇝ curvearrowright ↷ circlearrowright ↻ circlearrowleft ↺ nrightarrow ↛ nRightarrow ⇏ nleftarrow ↚
therefore ∴ because ∵ colon :`)

// larges 是大号的运算，上下限的位置见 sides。
var larges = table(`
sum ∑ prod ∏ coprod ∐ bigcup ⋃ bigcap ⋂ bigvee ⋁ bigwedge ⋀ bigoplus ⨁ bigotimes ⨂ bigodot ⨀ biguplus ⨄ bigsqcup ⨆
int ∫ iint ∬ iiint ∭ oint ∮ oiint ∯ oiiint ∰`)

// sides 是上下限写在右边的。
var sides = map[string]bool{"int": true, "iint": true, "iiint": true, "oint": true, "oiint": true, "oiiint": true}

// functions 是站直写的函数名，true 的把下标写在正下方。
var functions = map[string]bool{
	"lim": true, "limsup": true, "liminf": true, "max": true, "min": true, "sup": true, "inf": true, "det": true, "gcd": true, "Pr": true, "argmax": true, "argmin": true,
	"sin": false, "cos": false, "tan": false, "cot": false, "sec": false, "csc": false, "sinh": false, "cosh": false, "tanh": false, "coth": false,
	"arcsin": false, "arccos": false, "arctan": false, "log": false, "ln": false, "lg": false, "exp": false, "arg": false, "deg": false, "dim": false, "hom": false, "ker": false,
}

var spacedNames = map[string]string{"limsup": "lim sup", "liminf": "lim inf", "argmax": "arg max", "argmin": "arg min"}

// opens 和 closes 是成对的括号。
var opens = table(`( ( [ [ lbrace { { { langle ⟨ lfloor ⌊ lceil ⌈ lvert | lVert ‖ lbrack [ ulcorner ⌜ lgroup ⟮`)
var closes = table(`) ) ] ] rbrace } } } rangle ⟩ rfloor ⌋ rceil ⌉ rvert | rVert ‖ rbrack ] urcorner ⌝ rgroup ⟯`)

// fences 是两边都能用的。
var fences = table(`| | vert | Vert ‖ backslash \ / / uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ < ⟨ > ⟩`)

var spaces = map[string]string{
	",": ".1667em", "thinspace": ".1667em", ":": ".2222em", ">": ".2222em", "medspace": ".2222em", ";": ".2778em", "thickspace": ".2778em", "!": "-.1667em", "negthinspace": "-.1667em",
	" ": ".25em", "enspace": ".5em", "quad": "1em", "qquad": "2em", "nobreakspace": ".25em",
}

// accents 盖在一个字上，wides 跟着内容变宽。
var accents = table(`hat ^ check ˇ breve ˘ acute ´ grave ` + "`" + ` tilde ~ bar ‾ vec → dot ˙ ddot ¨ dddot ⃛ mathring ˚`)
var wides = table(`widehat ^ widetilde ~ overline ‾ overrightarrow → overleftarrow ← overleftrightarrow ↔ overbrace ⏞ overparen ⏜`)
var unders = table(`underline _ underbrace ⏟ underrightarrow → underleftarrow ← underparen ⏝`)

// arrows 是上面能写字的长箭头。
var arrows = table(`xrightarrow → xleftarrow ← xRightarrow ⇒ xLeftarrow ⇐ xleftrightarrow ↔ xLeftrightarrow ⇔ xmapsto ↦ xhookrightarrow ↪ xrightleftharpoons ⇌`)

// sizes 是手写的括号大小。
var sizes = map[string]string{"big": "1.2em", "Big": "1.8em", "bigg": "2.4em", "Bigg": "3em"}

// styled 是换一种字体的写法。
var styled = map[string]string{
	"mathrm": "rm", "rm": "rm", "mathup": "rm", "mathnormal": "", "mathit": "it", "it": "it", "mathbf": "bf", "bf": "bf", "boldsymbol": "bi", "bm": "bi", "symbf": "bf", "pmb": "bi",
	"mathbb": "bb", "mathcal": "cal", "cal": "cal", "mathscr": "cal", "mathfrak": "frak", "frak": "frak", "mathsf": "sf", "sf": "sf", "mathtt": "tt", "tt": "tt",
}

// special 是数学字母区里空着的，早先就有别的编号。
var special = map[string]map[rune]rune{
	"it":   {'h': 'ℎ'},
	"bb":   {'C': 'ℂ', 'H': 'ℍ', 'N': 'ℕ', 'P': 'ℙ', 'Q': 'ℚ', 'R': 'ℝ', 'Z': 'ℤ'},
	"cal":  {'B': 'ℬ', 'E': 'ℰ', 'F': 'ℱ', 'H': 'ℋ', 'I': 'ℐ', 'L': 'ℒ', 'M': 'ℳ', 'R': 'ℛ', 'e': 'ℯ', 'g': 'ℊ', 'o': 'ℴ'},
	"frak": {'C': 'ℭ', 'H': 'ℌ', 'I': 'ℑ', 'R': 'ℜ', 'Z': 'ℨ'},
}

// starts 是每种字体的大写、小写、数字、大写希腊和小写希腊从哪里开始。
var starts = map[string][5]rune{
	"bf":   {0x1D400, 0x1D41A, 0x1D7CE, 0x1D6A8, 0x1D6C2},
	"bi":   {0x1D468, 0x1D482, 0x1D7CE, 0x1D71C, 0x1D736},
	"it":   {0x1D434, 0x1D44E},
	"bb":   {0x1D538, 0x1D552, 0x1D7D8},
	"cal":  {0x1D49C, 0x1D4B6},
	"frak": {0x1D504, 0x1D51E},
	"sf":   {0x1D5A0, 0x1D5BA, 0x1D7E2},
	"tt":   {0x1D670, 0x1D68A, 0x1D7F6},
}

func dress(r rune, font string) rune {
	if it, found := special[font][r]; found {
		return it
	}
	from := starts[font]
	switch {
	case r >= 'A' && r <= 'Z' && from[0] != 0:
		return from[0] + r - 'A'
	case r >= 'a' && r <= 'z' && from[1] != 0:
		return from[1] + r - 'a'
	case r >= '0' && r <= '9' && from[2] != 0:
		return from[2] + r - '0'
	case r >= 'Α' && r <= 'Ω' && from[3] != 0:
		return from[3] + r - 'Α'
	case r >= 'α' && r <= 'ω' && from[4] != 0:
		return from[4] + r - 'α'
	}
	return r
}
