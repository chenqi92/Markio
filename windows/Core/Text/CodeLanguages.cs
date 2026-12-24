namespace Markio.Text;

/// <summary>认得的几门语言，和它们的关键字。</summary>
internal sealed partial record CodeLanguage
{
    private const string Common = "if else for while do switch case default break continue return true false null try catch finally throw new this super class interface enum import static public private protected final abstract void in as is";

    private static readonly string[] Slashes = ["//"], Hash = ["#"];
    private static readonly (string, string) Stars = ("/*", "*/");
    private static readonly CodeQuote[] Text = [new("\"\"\"", true), new("\"")], Spanning = [new("\"", true), new("'", true)];

    /// <summary>照围栏后面写的名字、文件的扩展名找，不认识就是空的。</summary>
    public static CodeLanguage? Named(string name) => Languages.GetValueOrDefault(name.ToLowerInvariant());

    private static readonly Dictionary<string, CodeLanguage> Languages = Listed();

    private static Dictionary<string, CodeLanguage> Listed()
    {
        var all = new Dictionary<string, CodeLanguage>(StringComparer.Ordinal);
        Add("swift", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = Text, Extra = "@#" }, """
            actor any as associatedtype async await borrowing break case catch class consuming continue convenience default defer deinit didSet do
            dynamic else enum extension fallthrough false fileprivate final for func get guard if import in indirect init inout internal is isolated
            lazy let mutating nil nonisolated nonmutating open operator optional override package precedencegroup private protocol public repeat
            required rethrows return self Self sending set some static struct subscript super switch throw throws true try typealias unowned var weak
            where while willSet yield
            """);
        Add("kotlin kt kts", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [.. Text, new("'")], Extra = "@" }, Common + " " + """
            fun val var when object companion data sealed inline infix operator override open internal lateinit by constructor init package suspend
            typealias vararg out reified crossinline noinline tailrec it
            """);
        Add("java groovy gradle scala", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [.. Text, new("'")], Extra = "@" }, Common + " " + """
            package extends implements throws synchronized volatile transient native instanceof assert int long short byte char float double boolean var
            record sealed permits yield
            """);
        Add("javascript js jsx mjs cjs typescript ts tsx vue svelte", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [new("`", true), new("\""), new("'")], Extra = "$" }, Common + " " + """
            function const let var async await yield typeof instanceof of from export extends delete undefined NaN get set type namespace declare
            readonly implements keyof infer satisfies string number boolean unknown never any debugger with
            """);
        Add("python py python3", new CodeLanguage { Line = Hash, Quotes = [new("\"\"\"", true), new("'''", true), new("\""), new("'")], Extra = "@" }, """
            and as assert async await break class continue def del elif else except False finally for from global if import in is lambda match case None
            nonlocal not or pass raise return self True try while with yield
            """);
        Add("go golang", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [new("`", true), new("\""), new("'")] }, """
            break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct
            switch type var true false nil iota string int int8 int16 int32 int64 uint uint8 uint16 uint32 uint64 byte rune float32 float64 bool error
            any
            """);
        Add("rust rs", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [new("\"", true)], Extra = "!" }, """
            as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self
            static struct super trait true type union unsafe use where while i8 i16 i32 i64 i128 isize u8 u16 u32 u64 u128 usize f32 f64 bool char str
            """);
        Add("c h cpp c++ cc hpp objc objective-c objectivec m mm arduino glsl metal", new CodeLanguage { Line = Slashes, Block = Stars, Extra = "#@" }, Common + " " + """
            auto char const double extern float goto inline int long register restrict short signed sizeof struct typedef union unsigned volatile bool
            nullptr using namespace template typename virtual override constexpr noexcept operator delete friend explicit mutable decltype concept
            requires co_await co_return co_yield nil self id instancetype NULL YES NO
            """);
        Add("csharp cs c# fsharp", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [.. Text, new("'")], Extra = "#@" }, Common + " " + """
            async await base bool byte char const decimal delegate double event explicit extern fixed float foreach get goto implicit init int internal
            lock long namespace nameof object operator out override params partial readonly record ref required sbyte sealed set short sizeof stackalloc
            string struct typeof uint ulong unchecked unsafe ushort using var virtual volatile when where with yield
            """);
        Add("dart", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [new("'''", true), new("\"\"\"", true), new("'"), new("\"")], Extra = "@" }, Common + " " + """
            var const late required async await yield extends implements with mixin extension typedef get set factory external covariant dynamic int
            double num bool String on show hide library part export
            """);
        Add("php", new CodeLanguage { Line = ["//", "#"], Block = Stars, Extra = "$" }, Common + " " + """
            function fn echo foreach endforeach endif elseif as use namespace extends implements trait const var global isset unset array string int
            float bool mixed match readonly require include require_once include_once yield from and or xor
            """);
        Add("ruby rb elixir ex", new CodeLanguage { Line = Hash, Extra = "@:?" }, """
            alias and begin break case class def defined do else elsif end ensure false for if in module next nil not or redo rescue retry return self
            super then true undef unless until when while yield require require_relative attr_accessor attr_reader puts
            """);
        Add("shell sh bash zsh console fish powershell ps1 makefile make", new CodeLanguage { Line = Hash, Quotes = Spanning, HasTypes = false, Extra = "$-" }, """
            if then else elif fi for while until do done case esac in function select return exit export local readonly declare unset set shift source
            alias echo cd sudo
            """);
        Add("sql mysql postgres postgresql sqlite plsql", new CodeLanguage { Line = ["--"], Block = Stars, IsCaseBlind = true, HasTypes = false }, """
            select from where and or not in is null as on join left right inner outer full cross group by order having limit offset insert into values
            update set delete create alter drop table view index unique primary key foreign references constraint default check cascade distinct union
            all exists between like ilike case when then else end asc desc begin commit rollback transaction with recursive returning if trigger
            function returns int integer bigint smallint text varchar char boolean date timestamp timestamptz numeric decimal real serial json jsonb
            uuid true false count sum avg min max coalesce
            """);
        Add("lua", new CodeLanguage { Line = ["--"], Block = ("--[[", "]]") }, """
            and break do else elseif end false for function goto if in local nil not or repeat return then true until while
            """);
        Add("css scss sass less", new CodeLanguage { Line = Slashes, Block = Stars, HasTypes = false, Extra = "-@$", Shape = CodeShape.Data }, "important media supports keyframes import font-face layer container from to and not only");
        Add("html xml svg xhtml plist wxml", new CodeLanguage { Block = ("<!--", "-->"), Quotes = Spanning, HasTypes = false, Extra = "-:", Shape = CodeShape.Markup });
        Add("json json5 jsonc", new CodeLanguage { Line = Slashes, Block = Stars, Quotes = [new("\"")], HasTypes = false, Shape = CodeShape.Data }, "true false null");
        Add("yaml yml toml ini conf properties env nginx", new CodeLanguage { Line = Hash, HasTypes = false, Extra = "-", Shape = CodeShape.Data }, "true false null yes no on off");
        Add("dockerfile docker", new CodeLanguage { Line = Hash, HasTypes = false }, """
            FROM RUN CMD LABEL EXPOSE ENV ADD COPY ENTRYPOINT VOLUME USER WORKDIR ARG ONBUILD STOPSIGNAL HEALTHCHECK SHELL AS
            """);
        Add("haskell hs", new CodeLanguage { Line = ["--"], Block = ("{-", "-}"), Quotes = [new("\"")], Extra = "'" }, """
            case class data default deriving do else foreign if import in infix infixl infixr instance let module newtype of then type where
            """);
        Add("r", new CodeLanguage { Line = Hash, Extra = "." }, "if else repeat while function for next break TRUE FALSE NULL Inf NaN NA in library return");
        Add("diff patch", new CodeLanguage { Quotes = [], Shape = CodeShape.Diff });
        return all;

        void Add(string names, CodeLanguage language, string keywords = "")
        {
            language = language with { Keywords = [.. UnicodeData.Words(keywords)] };
            foreach (var name in names.Split(' ')) all.Add(name, language);
        }
    }
}
