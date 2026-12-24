package com.welape.markio.math

/** 公式里的命令和它对应的字。和服务端、别的几端用的是同一份清单。 */
internal object MathSigns {
    private fun table(list: String): Map<String, String> = list.trim().split(Regex("\\s+")).chunked(2).associate { it[0] to it[1] }

    /** 当成字母的。 */
    val letters = table(
        """
        alpha α beta β gamma γ delta δ epsilon ϵ varepsilon ε zeta ζ eta η theta θ vartheta ϑ iota ι kappa κ varkappa ϰ lambda λ mu μ nu ν xi ξ omicron ο
        pi π varpi ϖ rho ρ varrho ϱ sigma σ varsigma ς tau τ upsilon υ phi ϕ varphi φ chi χ psi ψ omega ω digamma ϝ
        ell ℓ hbar ℏ hslash ℏ imath ı jmath ȷ wp ℘ partial ∂ eth ð Re ℜ Im ℑ
        """,
    )

    /** 也当成字母，但是站直。 */
    val signs = table(
        """
        Gamma Γ Delta Δ Theta Θ Lambda Λ Xi Ξ Pi Π Sigma Σ Upsilon Υ Phi Φ Psi Ψ Omega Ω
        infty ∞ nabla ∇ emptyset ∅ varnothing ∅ aleph ℵ beth ℶ gimel ℷ forall ∀ exists ∃ nexists ∄ neg ¬ lnot ¬ top ⊤ bot ⊥ angle ∠ measuredangle ∡ sphericalangle ∢
        prime ′ backprime ‵ degree ° triangle △ square □ Box □ Diamond ◊ lozenge ◊ blacksquare ■ qed ∎ bigstar ★ clubsuit ♣ diamondsuit ♢ heartsuit ♡ spadesuit ♠ flat ♭ natural ♮ sharp ♯
        checkmark ✓ dagger † ddagger ‡ S § P ¶ copyright © pounds £ yen ¥ euro € AA Å mho ℧ complement ∁ Bbbk 𝕜
        ldots … dots … dotsc … dotso … cdots ⋯ dotsb ⋯ dotsm ⋯ dotsi ⋯ vdots ⋮ ddots ⋱ surd √
        """,
    )

    /** 二元运算。 */
    val joins = table(
        """
        pm ± mp ∓ times × div ÷ cdot ⋅ ast ∗ star ⋆ circ ∘ bullet ∙ cap ∩ cup ∪ uplus ⊎ sqcap ⊓ sqcup ⊔ vee ∨ lor ∨ wedge ∧ land ∧ setminus ∖ smallsetminus ∖ wr ≀ amalg ⨿
        oplus ⊕ ominus ⊖ otimes ⊗ oslash ⊘ odot ⊙ bigcirc ◯ dagger † ddagger ‡ ltimes ⋉ rtimes ⋊ bowtie ⋈ boxplus ⊞ boxtimes ⊠ boxminus ⊟ boxdot ⊡ diamond ⋄ triangleleft ◃ triangleright ▹ curlywedge ⋏ curlyvee ⋎ intercal ⊺ And &
        """,
    )

    /** 关系和箭头。 */
    val relations = table(
        """
        leq ≤ le ≤ geq ≥ ge ≥ neq ≠ ne ≠ equiv ≡ approx ≈ cong ≅ sim ∼ simeq ≃ asymp ≍ doteq ≐ propto ∝ varpropto ∝ prec ≺ succ ≻ preceq ⪯ succeq ⪰ ll ≪ gg ≫ lll ⋘ ggg ⋙ leqslant ⩽ geqslant ⩾
        lesssim ≲ gtrsim ≳ approxeq ≊ thickapprox ≈ thicksim ∼ triangleq ≜ coloneqq ≔ eqqcolon ≕ eqcirc ≖ circeq ≗ nless ≮ ngtr ≯ nleq ≰ ngeq ≱ lneq ⪇ gneq ⪈
        subset ⊂ supset ⊃ subseteq ⊆ supseteq ⊇ subsetneq ⊊ supsetneq ⊋ nsubseteq ⊈ nsupseteq ⊉ sqsubset ⊏ sqsupset ⊐ sqsubseteq ⊑ sqsupseteq ⊒ in ∈ ni ∋ owns ∋ notin ∉
        mid ∣ nmid ∤ parallel ∥ nparallel ∦ perp ⟂ vdash ⊢ dashv ⊣ models ⊨ vDash ⊨ Vdash ⊩ nvdash ⊬ smile ⌣ frown ⌢ trianglelefteq ⊴ trianglerighteq ⊵ vartriangleleft ⊲ vartriangleright ⊳
        to → rightarrow → gets ← leftarrow ← leftrightarrow ↔ Rightarrow ⇒ Leftarrow ⇐ Leftrightarrow ⇔ longrightarrow ⟶ longleftarrow ⟵ longleftrightarrow ⟷ Longrightarrow ⟹ Longleftarrow ⟸ Longleftrightarrow ⟺ implies ⟹ impliedby ⟸ iff ⟺
        mapsto ↦ longmapsto ⟼ uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ Updownarrow ⇕ nearrow ↗ searrow ↘ swarrow ↙ nwarrow ↖ hookrightarrow ↪ hookleftarrow ↩
        rightharpoonup ⇀ rightharpoondown ⇁ leftharpoonup ↼ leftharpoondown ↽ rightleftharpoons ⇌ leftrightharpoons ⇋ rightleftarrows ⇄ rightrightarrows ⇉ twoheadrightarrow ↠ leadsto ⇝ rightsquigarrow ⇝ curvearrowright ↷ circlearrowright ↻ circlearrowleft ↺ nrightarrow ↛ nRightarrow ⇏ nleftarrow ↚
        therefore ∴ because ∵ colon :
        """,
    )

    /** 大号的运算。 */
    val larges = table(
        """
        sum ∑ prod ∏ coprod ∐ bigcup ⋃ bigcap ⋂ bigvee ⋁ bigwedge ⋀ bigoplus ⨁ bigotimes ⨂ bigodot ⨀ biguplus ⨄ bigsqcup ⨆
        int ∫ iint ∬ iiint ∭ oint ∮ oiint ∯ oiiint ∰
        """,
    )

    /** 左边的括号。 */
    val opens = table(
        """
        ( ( [ [ lbrace { { { langle ⟨ lfloor ⌊ lceil ⌈ lvert | lVert ‖ lbrack [ ulcorner ⌜ lgroup ⟮
        """,
    )

    /** 右边的括号。 */
    val closes = table(
        """
        ) ) ] ] rbrace } } } rangle ⟩ rfloor ⌋ rceil ⌉ rvert | rVert ‖ rbrack ] urcorner ⌝ rgroup ⟯
        """,
    )

    /** 两边都能用的。 */
    val fences = table(
        """
        | | vert | Vert ‖ backslash \ / / uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ < ⟨ > ⟩
        """,
    )

    /** 盖在一个字上。 */
    val accents = table(
        """
        hat ^ check ˇ breve ˘ acute ´ grave ` tilde ~ bar ‾ vec → dot ˙ ddot ¨ dddot ⃛ mathring ˚
        """,
    )

    /** 盖在上面，跟着内容变宽。 */
    val wides = table(
        """
        widehat ^ widetilde ~ overline ‾ overrightarrow → overleftarrow ← overleftrightarrow ↔ overbrace ⏞ overparen ⏜
        """,
    )

    /** 垫在下面，跟着内容变宽。 */
    val unders = table(
        """
        underline _ underbrace ⏟ underrightarrow → underleftarrow ← underparen ⏝
        """,
    )

    /** 上面能写字的长箭头。 */
    val arrows = table(
        """
        xrightarrow → xleftarrow ← xRightarrow ⇒ xLeftarrow ⇐ xleftrightarrow ↔ xLeftrightarrow ⇔ xmapsto ↦ xhookrightarrow ↪ xrightleftharpoons ⇌
        """,
    )

    /** 直接写成符号的，也照命令那样空开。 */
    val joined = joins.values.toSet()
    val related = relations.values.toSet()

    /** 站直写的函数名，真的把下标写在正下方。 */
    val functions = "lim limsup liminf max min sup inf det gcd Pr argmax argmin".split(' ').associateWith { true } +
        "sin cos tan cot sec csc sinh cosh tanh coth arcsin arccos arctan log ln lg exp arg deg dim hom ker".split(' ').associateWith { false }
    val spaced = mapOf("limsup" to "lim sup", "liminf" to "lim inf", "argmax" to "arg max", "argmin" to "arg min")

    /** 空多宽，按字号算。 */
    val spaces = mapOf(
        "," to 0.1667, "thinspace" to 0.1667, ":" to 0.2222, ">" to 0.2222, "medspace" to 0.2222, ";" to 0.2778, "thickspace" to 0.2778, "!" to -0.1667, "negthinspace" to -0.1667,
        " " to 0.25, "enspace" to 0.5, "quad" to 1.0, "qquad" to 2.0, "nobreakspace" to 0.25,
    )

    /** 手写的括号大小。 */
    val sizes = mapOf("big" to 1.2, "Big" to 1.8, "bigg" to 2.4, "Bigg" to 3.0)

    /** 换一种字体的写法。 */
    val styled = mapOf(
        "mathrm" to "rm", "rm" to "rm", "mathup" to "rm", "mathnormal" to "", "mathit" to "it", "it" to "it", "mathbf" to "bf", "bf" to "bf", "boldsymbol" to "bi",
        "bm" to "bi", "symbf" to "bf", "pmb" to "bi", "mathbb" to "bb", "mathcal" to "cal", "cal" to "cal", "mathscr" to "cal", "mathfrak" to "frak", "frak" to "frak",
        "mathsf" to "sf", "sf" to "sf", "mathtt" to "tt", "tt" to "tt",
    )

    /** 画上一道斜线的。 */
    val crossed = table("= ≠ ∈ ∉ ≡ ≢ ⊂ ⊄ ⊃ ⊅ ⊆ ⊈ ⊇ ⊉ ∼ ≁ ≈ ≉ ≅ ≇ < ≮ > ≯ ≤ ≰ ≥ ≱ ∣ ∤ ∥ ∦ → ↛ ⇒ ⇏ ⇔ ⇎ ∋ ∌")

    // region 换字体

    /** 数学字母区里空着的，早先就有别的编号。 */
    private val special = mapOf(
        "it" to table("h ℎ"),
        "bb" to table("C ℂ H ℍ N ℕ P ℙ Q ℚ R ℝ Z ℤ"),
        "cal" to table("B ℬ E ℰ F ℱ H ℋ I ℐ L ℒ M ℳ R ℛ e ℯ g ℊ o ℴ"),
        "frak" to table("C ℭ H ℌ I ℑ R ℜ Z ℨ"),
    )

    /** 每种字体的大写、小写、数字、大写希腊、小写希腊从哪里开始。 */
    private val starts = mapOf(
        "bf" to intArrayOf(0x1D400, 0x1D41A, 0x1D7CE, 0x1D6A8, 0x1D6C2),
        "bi" to intArrayOf(0x1D468, 0x1D482, 0x1D7CE, 0x1D71C, 0x1D736),
        "it" to intArrayOf(0x1D434, 0x1D44E, 0, 0x1D6E2, 0x1D6FC),
        "bb" to intArrayOf(0x1D538, 0x1D552, 0x1D7D8, 0, 0),
        "cal" to intArrayOf(0x1D49C, 0x1D4B6, 0, 0, 0),
        "frak" to intArrayOf(0x1D504, 0x1D51E, 0, 0, 0),
        "sf" to intArrayOf(0x1D5A0, 0x1D5BA, 0x1D7E2, 0, 0),
        "tt" to intArrayOf(0x1D670, 0x1D68A, 0x1D7F6, 0, 0),
    )

    /** 斜体希腊字母里另外排的几个。 */
    private val slanted = table("ϵ 𝜖 ϑ 𝜗 ϰ 𝜘 ϕ 𝜙 ϱ 𝜚 ϖ 𝜛 ∂ 𝜕")
    private val ranges = listOf('A'..'Z', 'a'..'z', '0'..'9', 'Α'..'Ω', 'α'..'ω')

    fun dress(letter: String, font: String): String {
        special[font]?.get(letter)?.let { return it }
        if (font == "it") slanted[letter]?.let { return it }
        val from = starts[font]
        if (letter.length != 1 || from == null) return letter
        val at = ranges.indexOfFirst { letter[0] in it }
        return if (at < 0 || from[at] == 0) letter else String(Character.toChars(from[at] + (letter[0] - ranges[at].first)))
    }

    // endregion
}
