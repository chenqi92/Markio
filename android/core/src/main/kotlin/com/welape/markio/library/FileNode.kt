package com.welape.markio.library

import java.time.Instant
import java.util.Locale

/** 文件树里的一行：一个文件夹，或者一个文件。 */
data class FileNode(
    /** 在来源里的位置，用 `/` 隔开。 */
    val path: String,
    val kind: Kind = Kind.of(path),
    val size: Long = 0,
    /** 文件夹的说不准，都是很久以前。 */
    val modified: Instant = Instant.EPOCH,
    /** 是哪一篇文档。文件夹、别的文件、还没读到的没有。 */
    val doc: DocID? = null,
    /** 云盘里的，还没下载到这台设备上。 */
    val isAway: Boolean = false,
    /** 按需同步先没取下来的附件，点开就去对面取。 */
    val isLater: Boolean = false,
    /** 代码工程里的依赖和产物：在树里，不进书架和搜索。 */
    internal val isAside: Boolean = false,
) {
    internal constructor(item: Folder.Item) : this(item.path, size = item.size, modified = item.modified, isAway = item.isAway, isLater = item.isLater)

    /** 显示的名字。`.md` 不带扩展名，别的带。 */
    val name: String = Paths.name(path).let { if (kind == Kind.DOC && Paths.ext(it).length == 2) Paths.stem(it) else it }

    val isFolder: Boolean get() = kind == Kind.FOLDER

    /** `code` 是用例里的写法。 */
    enum class Kind(val code: String) {
        FOLDER("folder"), DOC("doc"), TEXT("text"), PICTURE("picture"), OTHER("other");

        companion object {
            /** 叫这个名字的文件是哪一种，还没有文件的时候也能问。规则和用例在 `dialect/tree.json`，几端一样。 */
            fun of(path: String): Kind {
                if (Paths.isDoc(path)) return DOC
                val name = Paths.name(path).lowercase(Locale.ROOT)
                val ext = Paths.ext(name)
                return if (ext in pictures) PICTURE else if (ext in words || name in names) TEXT else OTHER
            }

            private fun set(list: String) = list.split(' ').toHashSet()

            private val pictures = set("png jpg jpeg jpe gif webp heic heif avif bmp tif tiff svg ico icns jxl")
            private val words = set(
                "txt text log json jsonc json5 jsonl ndjson yaml yml toml ini cfg conf config cnf properties env csv tsv xml xsd xsl xslt html htm xhtml css scss sass less js mjs cjs jsx " +
                    "ts mts cts tsx vue svelte astro py pyi ipynb rb php go mod sum swift kt kts cs java scala groovy gradle c h cc cpp cxx hh hpp hxx inl m mm rs zig sh bash zsh fish bat " +
                    "cmd ps1 psm1 sql r jl lua pl pm dart ex exs erl hrl hs ml mli fs fsx vb clj cljs lisp el scm vim asm s tex sty cls bib rst adoc asciidoc org textile opml srt vtt ass lrc " +
                    "diff patch proto graphql gql tf tfvars hcl nix cmake mk make dockerfile example sample template tmpl lock plist strings entitlements storyboard xib pbxproj xcconfig sln " +
                    "csproj props targets resx xaml reg inf desktop service ics vcf po pot",
            )
            private val names = set(
                "makefile dockerfile containerfile jenkinsfile vagrantfile procfile rakefile gemfile podfile cartfile fastfile appfile brewfile justfile caddyfile license licence copying " +
                    "notice readme changelog authors contributors todo news install version codeowners hosts",
            )
        }
    }
}
