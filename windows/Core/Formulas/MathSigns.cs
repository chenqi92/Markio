using System.Text;

namespace Markio.Formulas;

/// <summary>公式里的命令和它对应的字。和服务端、别的几端用的是同一份清单。</summary>
internal static class MathSigns
{
    private static Dictionary<string, string> Table(string list)
    {
        var words = list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var all = new Dictionary<string, string>();
        for (var at = 0; at + 1 < words.Length; at += 2) all[words[at]] = words[at + 1];
        return all;
    }

    /// <summary>当成字母的。</summary>
    public static readonly Dictionary<string, string> Letters = Table("""
        alpha α beta β gamma γ delta δ epsilon ϵ varepsilon ε zeta ζ eta η theta θ vartheta ϑ iota ι kappa κ varkappa ϰ lambda λ mu μ nu ν xi ξ omicron ο
        pi π varpi ϖ rho ρ varrho ϱ sigma σ varsigma ς tau τ upsilon υ phi ϕ varphi φ chi χ psi ψ omega ω digamma ϝ
        ell ℓ hbar ℏ hslash ℏ imath ı jmath ȷ wp ℘ partial ∂ eth ð Re ℜ Im ℑ
        """);

    /// <summary>也当成字母，但是站直。</summary>
    public static readonly Dictionary<string, string> Signs = Table("""
        Gamma Γ Delta Δ Theta Θ Lambda Λ Xi Ξ Pi Π Sigma Σ Upsilon Υ Phi Φ Psi Ψ Omega Ω
        infty ∞ nabla ∇ emptyset ∅ varnothing ∅ aleph ℵ beth ℶ gimel ℷ forall ∀ exists ∃ nexists ∄ neg ¬ lnot ¬ top ⊤ bot ⊥ angle ∠ measuredangle ∡ sphericalangle ∢
        prime ′ backprime ‵ degree ° triangle △ square □ Box □ Diamond ◊ lozenge ◊ blacksquare ■ qed ∎ bigstar ★ clubsuit ♣ diamondsuit ♢ heartsuit ♡ spadesuit ♠ flat ♭ natural ♮ sharp ♯
        checkmark ✓ dagger † ddagger ‡ S § P ¶ copyright © pounds £ yen ¥ euro € AA Å mho ℧ complement ∁ Bbbk 𝕜
        ldots … dots … dotsc … dotso … cdots ⋯ dotsb ⋯ dotsm ⋯ dotsi ⋯ vdots ⋮ ddots ⋱ surd √
        """);

    /// <summary>二元运算。</summary>
    public static readonly Dictionary<string, string> Joins = Table("""
        pm ± mp ∓ times × div ÷ cdot ⋅ ast ∗ star ⋆ circ ∘ bullet ∙ cap ∩ cup ∪ uplus ⊎ sqcap ⊓ sqcup ⊔ vee ∨ lor ∨ wedge ∧ land ∧ setminus ∖ smallsetminus ∖ wr ≀ amalg ⨿
        oplus ⊕ ominus ⊖ otimes ⊗ oslash ⊘ odot ⊙ bigcirc ◯ dagger † ddagger ‡ ltimes ⋉ rtimes ⋊ bowtie ⋈ boxplus ⊞ boxtimes ⊠ boxminus ⊟ boxdot ⊡ diamond ⋄ triangleleft ◃ triangleright ▹ curlywedge ⋏ curlyvee ⋎ intercal ⊺ And &
        """);

    /// <summary>关系和箭头。</summary>
    public static readonly Dictionary<string, string> Relations = Table("""
        leq ≤ le ≤ geq ≥ ge ≥ neq ≠ ne ≠ equiv ≡ approx ≈ cong ≅ sim ∼ simeq ≃ asymp ≍ doteq ≐ propto ∝ varpropto ∝ prec ≺ succ ≻ preceq ⪯ succeq ⪰ ll ≪ gg ≫ lll ⋘ ggg ⋙ leqslant ⩽ geqslant ⩾
        lesssim ≲ gtrsim ≳ approxeq ≊ thickapprox ≈ thicksim ∼ triangleq ≜ coloneqq ≔ eqqcolon ≕ eqcirc ≖ circeq ≗ nless ≮ ngtr ≯ nleq ≰ ngeq ≱ lneq ⪇ gneq ⪈
        subset ⊂ supset ⊃ subseteq ⊆ supseteq ⊇ subsetneq ⊊ supsetneq ⊋ nsubseteq ⊈ nsupseteq ⊉ sqsubset ⊏ sqsupset ⊐ sqsubseteq ⊑ sqsupseteq ⊒ in ∈ ni ∋ owns ∋ notin ∉
        mid ∣ nmid ∤ parallel ∥ nparallel ∦ perp ⟂ vdash ⊢ dashv ⊣ models ⊨ vDash ⊨ Vdash ⊩ nvdash ⊬ smile ⌣ frown ⌢ trianglelefteq ⊴ trianglerighteq ⊵ vartriangleleft ⊲ vartriangleright ⊳
        to → rightarrow → gets ← leftarrow ← leftrightarrow ↔ Rightarrow ⇒ Leftarrow ⇐ Leftrightarrow ⇔ longrightarrow ⟶ longleftarrow ⟵ longleftrightarrow ⟷ Longrightarrow ⟹ Longleftarrow ⟸ Longleftrightarrow ⟺ implies ⟹ impliedby ⟸ iff ⟺
        mapsto ↦ longmapsto ⟼ uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ Updownarrow ⇕ nearrow ↗ searrow ↘ swarrow ↙ nwarrow ↖ hookrightarrow ↪ hookleftarrow ↩
        rightharpoonup ⇀ rightharpoondown ⇁ leftharpoonup ↼ leftharpoondown ↽ rightleftharpoons ⇌ leftrightharpoons ⇋ rightleftarrows ⇄ rightrightarrows ⇉ twoheadrightarrow ↠ leadsto ⇝ rightsquigarrow ⇝ curvearrowright ↷ circlearrowright ↻ circlearrowleft ↺ nrightarrow ↛ nRightarrow ⇏ nleftarrow ↚
        therefore ∴ because ∵ colon :
        """);

    /// <summary>大号的运算。</summary>
    public static readonly Dictionary<string, string> Larges = Table("""
        sum ∑ prod ∏ coprod ∐ bigcup ⋃ bigcap ⋂ bigvee ⋁ bigwedge ⋀ bigoplus ⨁ bigotimes ⨂ bigodot ⨀ biguplus ⨄ bigsqcup ⨆
        int ∫ iint ∬ iiint ∭ oint ∮ oiint ∯ oiiint ∰
        """);

    /// <summary>左边的括号。</summary>
    public static readonly Dictionary<string, string> Opens = Table("""
        ( ( [ [ lbrace { { { langle ⟨ lfloor ⌊ lceil ⌈ lvert | lVert ‖ lbrack [ ulcorner ⌜ lgroup ⟮
        """);

    /// <summary>右边的括号。</summary>
    public static readonly Dictionary<string, string> Closes = Table("""
        ) ) ] ] rbrace } } } rangle ⟩ rfloor ⌋ rceil ⌉ rvert | rVert ‖ rbrack ] urcorner ⌝ rgroup ⟯
        """);

    /// <summary>两边都能用的。</summary>
    public static readonly Dictionary<string, string> Fences = Table("""
        | | vert | Vert ‖ backslash \ / / uparrow ↑ downarrow ↓ updownarrow ↕ Uparrow ⇑ Downarrow ⇓ < ⟨ > ⟩
        """);

    /// <summary>盖在一个字上。</summary>
    public static readonly Dictionary<string, string> Accents = Table("""
        hat ^ check ˇ breve ˘ acute ´ grave ` tilde ~ bar ‾ vec → dot ˙ ddot ¨ dddot ⃛ mathring ˚
        """);

    /// <summary>盖在上面，跟着内容变宽。</summary>
    public static readonly Dictionary<string, string> Wides = Table("""
        widehat ^ widetilde ~ overline ‾ overrightarrow → overleftarrow ← overleftrightarrow ↔ overbrace ⏞ overparen ⏜
        """);

    /// <summary>垫在下面，跟着内容变宽。</summary>
    public static readonly Dictionary<string, string> Unders = Table("""
        underline _ underbrace ⏟ underrightarrow → underleftarrow ← underparen ⏝
        """);

    /// <summary>上面能写字的长箭头。</summary>
    public static readonly Dictionary<string, string> Arrows = Table("""
        xrightarrow → xleftarrow ← xRightarrow ⇒ xLeftarrow ⇐ xleftrightarrow ↔ xLeftrightarrow ⇔ xmapsto ↦ xhookrightarrow ↪ xrightleftharpoons ⇌
        """);

    /// <summary>站直写的函数名，真的把下标写在正下方。</summary>
    public static readonly Dictionary<string, bool> Functions = "lim limsup liminf max min sup inf det gcd Pr argmax argmin".Split(' ').Select(name => (name, true))
        .Concat("sin cos tan cot sec csc sinh cosh tanh coth arcsin arccos arctan log ln lg exp arg deg dim hom ker".Split(' ').Select(name => (name, false))).ToDictionary(it => it.name, it => it.Item2);

    public static readonly Dictionary<string, string> Spaced = new() { ["limsup"] = "lim sup", ["liminf"] = "lim inf", ["argmax"] = "arg max", ["argmin"] = "arg min" };

    /// <summary>空多宽，按字号算。</summary>
    public static readonly Dictionary<string, double> Spaces = new()
    {
        [","] = 0.1667, ["thinspace"] = 0.1667, [":"] = 0.2222, [">"] = 0.2222, ["medspace"] = 0.2222, [";"] = 0.2778, ["thickspace"] = 0.2778, ["!"] = -0.1667, ["negthinspace"] = -0.1667,
        [" "] = 0.25, ["enspace"] = 0.5, ["quad"] = 1, ["qquad"] = 2, ["nobreakspace"] = 0.25,
    };

    /// <summary>手写的括号大小。</summary>
    public static readonly Dictionary<string, double> Sizes = new() { ["big"] = 1.2, ["Big"] = 1.8, ["bigg"] = 2.4, ["Bigg"] = 3 };

    /// <summary>换一种字体的写法。</summary>
    public static readonly Dictionary<string, string> Styled = new()
    {
        ["mathrm"] = "rm", ["rm"] = "rm", ["mathup"] = "rm", ["mathnormal"] = "", ["mathit"] = "it", ["it"] = "it", ["mathbf"] = "bf", ["bf"] = "bf", ["boldsymbol"] = "bi",
        ["bm"] = "bi", ["symbf"] = "bf", ["pmb"] = "bi", ["mathbb"] = "bb", ["mathcal"] = "cal", ["cal"] = "cal", ["mathscr"] = "cal", ["mathfrak"] = "frak", ["frak"] = "frak",
        ["mathsf"] = "sf", ["sf"] = "sf", ["mathtt"] = "tt", ["tt"] = "tt",
    };

    /// <summary>画上一道斜线的。</summary>
    public static readonly Dictionary<string, string> Crossed = new()
    {
        ["="] = "≠", ["∈"] = "∉", ["≡"] = "≢", ["⊂"] = "⊄", ["⊃"] = "⊅", ["⊆"] = "⊈", ["⊇"] = "⊉", ["∼"] = "≁", ["≈"] = "≉", ["≅"] = "≇", ["<"] = "≮", [">"] = "≯", ["≤"] = "≰",
        ["≥"] = "≱", ["∣"] = "∤", ["∥"] = "∦", ["→"] = "↛", ["⇒"] = "⇏", ["⇔"] = "⇎", ["∋"] = "∌",
    };

    // 换字体

    /// <summary>数学字母区里空着的，早先就有别的编号。</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> special = new()
    {
        ["it"] = new() { ["h"] = "ℎ" },
        ["bb"] = new() { ["C"] = "ℂ", ["H"] = "ℍ", ["N"] = "ℕ", ["P"] = "ℙ", ["Q"] = "ℚ", ["R"] = "ℝ", ["Z"] = "ℤ" },
        ["cal"] = new() { ["B"] = "ℬ", ["E"] = "ℰ", ["F"] = "ℱ", ["H"] = "ℋ", ["I"] = "ℐ", ["L"] = "ℒ", ["M"] = "ℳ", ["R"] = "ℛ", ["e"] = "ℯ", ["g"] = "ℊ", ["o"] = "ℴ" },
        ["frak"] = new() { ["C"] = "ℭ", ["H"] = "ℌ", ["I"] = "ℑ", ["R"] = "ℜ", ["Z"] = "ℨ" },
    };

    /// <summary>每种字体的大写、小写、数字、大写希腊、小写希腊从哪里开始。</summary>
    private static readonly Dictionary<string, int[]> starts = new()
    {
        ["bf"] = [0x1D400, 0x1D41A, 0x1D7CE, 0x1D6A8, 0x1D6C2],
        ["bi"] = [0x1D468, 0x1D482, 0x1D7CE, 0x1D71C, 0x1D736],
        ["it"] = [0x1D434, 0x1D44E, 0, 0x1D6E2, 0x1D6FC],
        ["bb"] = [0x1D538, 0x1D552, 0x1D7D8, 0, 0],
        ["cal"] = [0x1D49C, 0x1D4B6, 0, 0, 0],
        ["frak"] = [0x1D504, 0x1D51E, 0, 0, 0],
        ["sf"] = [0x1D5A0, 0x1D5BA, 0x1D7E2, 0, 0],
        ["tt"] = [0x1D670, 0x1D68A, 0x1D7F6, 0, 0],
    };

    /// <summary>斜体希腊字母里另外排的几个。</summary>
    private static readonly Dictionary<string, string> slanted = new() { ["ϵ"] = "𝜖", ["ϑ"] = "𝜗", ["ϰ"] = "𝜘", ["ϕ"] = "𝜙", ["ϱ"] = "𝜚", ["ϖ"] = "𝜛", ["∂"] = "𝜕" };

    private static readonly (char From, char To)[] ranges = [('A', 'Z'), ('a', 'z'), ('0', '9'), ('Α', 'Ω'), ('α', 'ω')];

    public static string Dress(string letter, string font)
    {
        if (special.GetValueOrDefault(font)?.GetValueOrDefault(letter) is { } own) return own;
        if (font == "it" && slanted.TryGetValue(letter, out own)) return own;
        if (letter.Length != 1 || !starts.TryGetValue(font, out var from)) return letter;
        var at = Array.FindIndex(ranges, it => it.From <= letter[0] && letter[0] <= it.To);
        return at < 0 || from[at] == 0 ? letter : new Rune(from[at] + letter[0] - ranges[at].From).ToString();
    }
}
