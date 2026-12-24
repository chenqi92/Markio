package com.welape.markio.library

import java.util.Locale

/** 哪些文件不管。规则和用例在 `dialect/skipped.json`，几端一样。 */
internal object Skipped {
    private val hidden = setOf(
        "@eadir", "#recycle", "#snapshot", "@recycle", "@recently-snapshot", "\$recycle.bin", "system volume information", "thumbs.db", "desktop.ini", "lost+found",
    )
    private val litter = setOf(".ds_store", "thumbs.db", "desktop.ini")
    private val packages = setOf("node_modules", "__pycache__", "bower_components")
    private val products = setOf("build", "dist", "out", "target", "vendor", "pods", "carthage", "deriveddata", "venv", "env", "bin", "obj", "coverage")
    private val projects = setOf(
        "package.json", "cargo.toml", "go.mod", "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts", "pyproject.toml",
        "requirements.txt", "setup.py", "cmakelists.txt", "gemfile", "composer.json", "package.swift", "podfile", "pubspec.yaml",
    )

    private fun plain(name: String) = name.lowercase(Locale.ROOT)

    /** 系统和 NAS 自己留下的：不列，也不同步。 */
    fun hides(name: String): Boolean = name.startsWith(".") || plain(name) in hidden

    fun hidesPath(path: String): Boolean = path.split('/').any(::hides)

    /** 随手就能再有的小文件。文件夹里只剩它们，就算是空的。 */
    fun isLitter(name: String): Boolean = plain(name) in litter

    /** 代码工程里的依赖和产物：照样同步，只是不进书架和搜索。`paths` 要是一处来源里的全部文件，旁边有没有工程文件才看得出来。 */
    fun aside(paths: Collection<String>): Set<String> {
        val folders = paths.groupBy(Paths::folder)
        val homes = HashSet<String>()
        for ((folder, files) in folders) {
            if (files.any { isProject(Paths.name(it)) }) homes += folder
            levels(folder).filter { plain(Paths.name(it)).endsWith(".xcodeproj") }.mapTo(homes, Paths::folder)
        }
        val out = HashSet<String>()
        for ((folder, files) in folders) {
            val isAside = levels(folder).any { at -> plain(Paths.name(at)).let { it in packages || it in products && Paths.folder(at) in homes } }
            if (isAside) out += files
        }
        return out
    }

    private fun isProject(name: String): Boolean = plain(name).let { it in projects || it.endsWith(".csproj") || it.endsWith(".sln") }

    /** 这个文件夹和它上面的每一级。 */
    private fun levels(folder: String): Sequence<String> = generateSequence(folder) { Paths.folder(it) }.takeWhile { it.isNotEmpty() }
}
