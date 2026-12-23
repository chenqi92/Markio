/// 公式里的命令和它对应的字。和服务端用的是同一份清单。
enum MathSigns {
    private static func table(_ list: String) -> [String: String] {
        var (out, name) = ([String: String](), Substring?.none)
        for word in list.split(whereSeparator: \.isWhitespace) {
            if let key = name { (out[String(key)], name) = (String(word), nil) } else { name = word }
        }
        return out
    }

    /// 当成字母的。
    static let letters = table(#"""
        alpha α beta β gamma γ delta δ epsilon ϵ varepsilon ε zeta ζ eta η theta θ vartheta ϑ iota ι kappa κ varkappa ϰ lambda λ mu μ nu ν xi ξ omicron ο
        pi π varpi ϖ rho ρ varrho ϱ sigma σ varsigma ς tau τ upsilon υ phi ϕ varphi φ chi χ psi ψ omega ω digamma ϝ
        ell ℓ hbar ℏ hslash ℏ imath ı jmath ȷ wp ℘ partial ∂ eth ð Re ℜ Im ℑ
        """#)
    /// 也当成字母，但是站直。
    static let signs = table(#"""
        Gamma Γ Delta Δ Theta Θ Lambda Λ Xi Ξ Pi Π Sigma Σ Upsilon Υ Phi Φ Psi Ψ Omega Ω
        infty ∞ nabla ∇ emptyset ∅ varnothing ∅ aleph ℵ beth ℶ gimel ℷ forall ∀ exists ∃ nexists ∄ neg ¬ lnot ¬ top ⊤ bot ⊥ angle ∠ measuredangle ∡ sphericalangle ∢
        prime ′ backprime ‵ degree ° triangle △ square □ Box □ Diamond ◊ lozenge ◊ blacksquare ■ qed ∎ bigstar ★ clubsuit ♣ diamondsuit ♢ heartsuit ♡ spadesuit ♠ flat ♭ natural ♮ sharp ♯
        checkmark ✓ dagger † ddagger ‡ S § P ¶ copyright © pounds £ yen ¥ euro € AA Å mho ℧ complement ∁ Bbbk 𝕜
        ldots … dots … dotsc … dotso … cdots ⋯ dotsb ⋯ dotsm ⋯ dotsi ⋯ vdots ⋮ ddots ⋱ surd √
        """#)
    /// 二元运算。
    static let joins = table(#"""
        pm ± mp ∓ times × div ÷ cdot ⋅ ast ∗ star ⋆ circ ∘ bullet ∙ cap ∩ cup ∪ uplus ⊎ sqcap ⊓ sqcup ⊔ vee ∨ lor ∨ wedge ∧ land ∧ setminus ∖ smallsetminus ∖ wr ≀ amalg ⨿
        oplus ⊕ ominus ⊖ otimes ⊗ oslash ⊘ odot ⊙ bigcirc ◯ dagger † ddagger ‡ ltimes ⋉ rtimes ⋊ bowtie ⋈ boxplus ⊞ boxtimes ⊠ boxminus ⊟ boxdot ⊡ diamond ⋄ triangleleft ◃ triangleright ▹ curlywedge ⋏ curlyvee ⋎ intercal ⊺ And &
        """#)
    /// 关系和箭头。
    static let relations = table(#"""
        leq ≤ le ≤ geq ≥ ge ≥ neq ≠ ne ≠ equiv ≡ approx ≈ cong ≅ sim ∼ simeq ≃ asymp ≍ doteq ≐ propto ∝ varpropto ∝ prec ≺ succ ≻ preceq ⪯ succeq ⪰ ll ≪ gg ≫ lll ⋘ ggg ⋙ leqslant ⩽ geqslant ⩾
        lesssim ≲ gtrsim ≳ approxeq ≊ thickapprox ≈ thicksim ∼ triangleq ≜ coloneqq ≔ eqqcolon ≕ eqcirc ≖ circeq ≗ nless ≮ ngtr ≯ nleq ≰ ngeq ≱ lneq ⪇ gneq ⪈
        subset ⊂ supset ⊃ subseteq ⊆ supseteq ⊇ subsetneq ⊊ supsetneq ⊋ nsubseteq ⊈ nsupseteq ⊉ sqsubset ⊏ sqsupset ⊐ sqsubseteq ⊑ sqsupseteq ⊒ in ∈ ni ∋ owns ∋ notin ∉
        mid ∣ nmid ∤ parallel ∥ nparallel ∦ perp ⟂ vdash ⊢ dashv ⊣ models ⊨ vDash ⊨ Vdash ⊩ nvdash ⊬ smile ⌣ frown ⌢ trianglelefteq ⊴ trianglerighteq ⊵ vartriangleleft ⊲ vartriangleright ⊳
        to → rightarrow → gets ← leftarrow ← leftrightarrow ↔ Rightarrow ⇒ Leftarrow ⇐ Leftrightarrow ⇔ longrightarrow ⟶ longleftarrow ⟵ longleftrightarrow ⟷ Longrightarrow ⟹ Longleftarrow ⟸ Longleftrightarrow ⟺ implies ⟹ impliedby ⟸ iff ⟺
        mapsto ↦ longmapsto ⟼ uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ Updownarrow ⇕ nearrow ↗ searrow ↘ swarrow ↙ nwarrow ↖ hookrightarrow ↪ hookleftarrow ↩
        rightharpoonup ⇀ rightharpoondown ⇁ leftharpoonup ↼ leftharpoondown ↽ rightleftharpoons ⇌ leftrightharpoons ⇋ rightleftarrows ⇄ rightrightarrows ⇉ twoheadrightarrow ↠ leadsto ⇝ rightsquigarrow ⇝ curvearrowright ↷ circlearrowright ↻ circlearrowleft ↺ nrightarrow ↛ nRightarrow ⇏ nleftarrow ↚
        therefore ∴ because ∵ colon :
        """#)
    /// 大号的运算。
    static let larges = table(#"""
        sum ∑ prod ∏ coprod ∐ bigcup ⋃ bigcap ⋂ bigvee ⋁ bigwedge ⋀ bigoplus ⨁ bigotimes ⨂ bigodot ⨀ biguplus ⨄ bigsqcup ⨆
        int ∫ iint ∬ iiint ∭ oint ∮ oiint ∯ oiiint ∰
        """#)
    /// 左边的括号。
    static let opens = table(#"""
        ( ( [ [ lbrace { { { langle ⟨ lfloor ⌊ lceil ⌈ lvert | lVert ‖ lbrack [ ulcorner ⌜ lgroup ⟮
        """#)
    /// 右边的括号。
    static let closes = table(#"""
        ) ) ] ] rbrace } } } rangle ⟩ rfloor ⌋ rceil ⌉ rvert | rVert ‖ rbrack ] urcorner ⌝ rgroup ⟯
        """#)
    /// 两边都能用的。
    static let fences = table(#"""
        | | vert | Vert ‖ backslash \ / / uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ < ⟨ > ⟩
        """#)
    /// 盖在一个字上。
    static let accents = table(#"""
        hat ^ check ˇ breve ˘ acute ´ grave ` tilde ~ bar ‾ vec → dot ˙ ddot ¨ dddot ⃛ mathring ˚
        """#)
    /// 盖在上面，跟着内容变宽。
    static let wides = table(#"""
        widehat ^ widetilde ~ overline ‾ overrightarrow → overleftarrow ← overleftrightarrow ↔ overbrace ⏞ overparen ⏜
        """#)
    /// 垫在下面，跟着内容变宽。
    static let unders = table(#"""
        underline _ underbrace ⏟ underrightarrow → underleftarrow ← underparen ⏝
        """#)
    /// 上面能写字的长箭头。
    static let arrows = table(#"""
        xrightarrow → xleftarrow ← xRightarrow ⇒ xLeftarrow ⇐ xleftrightarrow ↔ xLeftrightarrow ⇔ xmapsto ↦ xhookrightarrow ↪ xrightleftharpoons ⇌
        """#)

    /// 站直写的函数名，真的把下标写在正下方。
    static let functions: [String: Bool] = {
        var out: [String: Bool] = [:]
        for name in "lim limsup liminf max min sup inf det gcd Pr argmax argmin".split(separator: " ") { out[String(name)] = true }
        for name in "sin cos tan cot sec csc sinh cosh tanh coth arcsin arccos arctan log ln lg exp arg deg dim hom ker".split(separator: " ") { out[String(name)] = false }
        return out
    }()

    static let spaced = ["limsup": "lim sup", "liminf": "lim inf", "argmax": "arg max", "argmin": "arg min"]

    /// 空多宽，按字号算。
    static let spaces: [String: Double] = [
        ",": 0.1667, "thinspace": 0.1667, ":": 0.2222, ">": 0.2222, "medspace": 0.2222, ";": 0.2778, "thickspace": 0.2778, "!": -0.1667, "negthinspace": -0.1667,
        " ": 0.25, "enspace": 0.5, "quad": 1, "qquad": 2, "nobreakspace": 0.25,
    ]

    /// 手写的括号大小。
    static let sizes: [String: Double] = ["big": 1.2, "Big": 1.8, "bigg": 2.4, "Bigg": 3]

    /// 换一种字体的写法。
    static let styled: [String: String] = [
        "mathrm": "rm", "rm": "rm", "mathup": "rm", "mathnormal": "", "mathit": "it", "it": "it", "mathbf": "bf", "bf": "bf", "boldsymbol": "bi", "bm": "bi", "symbf": "bf", "pmb": "bi",
        "mathbb": "bb", "mathcal": "cal", "cal": "cal", "mathscr": "cal", "mathfrak": "frak", "frak": "frak", "mathsf": "sf", "sf": "sf", "mathtt": "tt", "tt": "tt",
    ]

    /// 画上一道斜线的。
    static let crossed: [String: String] = [
        "=": "≠", "∈": "∉", "≡": "≢", "⊂": "⊄", "⊃": "⊅", "⊆": "⊈", "⊇": "⊉", "∼": "≁", "≈": "≉", "≅": "≇", "<": "≮", ">": "≯", "≤": "≰", "≥": "≱",
        "∣": "∤", "∥": "∦", "→": "↛", "⇒": "⇏", "⇔": "⇎", "∋": "∌",
    ]

    // MARK: 换字体

    /// 数学字母区里空着的，早先就有别的编号。
    private static let special: [String: [Unicode.Scalar: Unicode.Scalar]] = [
        "it": ["h": "ℎ"],
        "bb": ["C": "ℂ", "H": "ℍ", "N": "ℕ", "P": "ℙ", "Q": "ℚ", "R": "ℝ", "Z": "ℤ"],
        "cal": ["B": "ℬ", "E": "ℰ", "F": "ℱ", "H": "ℋ", "I": "ℐ", "L": "ℒ", "M": "ℳ", "R": "ℛ", "e": "ℯ", "g": "ℊ", "o": "ℴ"],
        "frak": ["C": "ℭ", "H": "ℌ", "I": "ℑ", "R": "ℜ", "Z": "ℨ"],
    ]

    /// 每种字体的大写、小写、数字、大写希腊、小写希腊从哪里开始。
    private static let starts: [String: [UInt32]] = [
        "bf": [0x1D400, 0x1D41A, 0x1D7CE, 0x1D6A8, 0x1D6C2],
        "bi": [0x1D468, 0x1D482, 0x1D7CE, 0x1D71C, 0x1D736],
        "it": [0x1D434, 0x1D44E, 0, 0x1D6E2, 0x1D6FC],
        "bb": [0x1D538, 0x1D552, 0x1D7D8, 0, 0],
        "cal": [0x1D49C, 0x1D4B6, 0, 0, 0],
        "frak": [0x1D504, 0x1D51E, 0, 0, 0],
        "sf": [0x1D5A0, 0x1D5BA, 0x1D7E2, 0, 0],
        "tt": [0x1D670, 0x1D68A, 0x1D7F6, 0, 0],
    ]

    /// 斜体希腊字母里另外排的几个。
    private static let slanted: [Unicode.Scalar: Unicode.Scalar] = ["ϵ": "𝜖", "ϑ": "𝜗", "ϰ": "𝜘", "ϕ": "𝜙", "ϱ": "𝜚", "ϖ": "𝜛", "∂": "𝜕"]

    static func dress(_ scalar: Unicode.Scalar, _ font: String) -> Unicode.Scalar {
        if let own = special[font]?[scalar] { return own }
        if font == "it", let own = slanted[scalar] { return own }
        guard let from = starts[font] else { return scalar }
        let ranges: [ClosedRange<Unicode.Scalar>] = ["A"..."Z", "a"..."z", "0"..."9", "Α"..."Ω", "α"..."ω"]
        guard let at = ranges.firstIndex(where: { $0.contains(scalar) }), from[at] > 0 else { return scalar }
        return Unicode.Scalar(from[at] + scalar.value - ranges[at].lowerBound.value) ?? scalar
    }
}
