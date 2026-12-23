package shelf

import (
	"io/fs"
	"slices"
	"strings"
)

// 哪些文件不管。规则和用例在 `dialect/skipped.json`，几端一样。

var (
	// systems 是系统和 NAS 自己留下的。
	systems = []string{"@eadir", "#recycle", "#snapshot", "@recycle", "@recently-snapshot", "$recycle.bin", "system volume information", "thumbs.db", "desktop.ini", "lost+found"}
	// packages 是装下来的依赖，到哪里都不算文档。
	packages = []string{"node_modules", "__pycache__", "bower_components"}
	// products 是编出来的东西。平常人也会用这些名字，旁边有工程文件才算。
	products = []string{"build", "dist", "out", "target", "vendor", "pods", "carthage", "deriveddata", "venv", "env", "bin", "obj", "coverage"}
	projects = []string{
		"package.json", "cargo.toml", "go.mod", "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts", "pyproject.toml",
		"requirements.txt", "setup.py", "cmakelists.txt", "gemfile", "composer.json", "package.swift", "podfile", "pubspec.yaml",
	}
)

func isHidden(name string) bool {
	return strings.HasPrefix(name, ".") || slices.Contains(systems, strings.ToLower(name))
}

// isProject 是工程文件，有它在旁边，build 这些文件夹就是编出来的。
func isProject(entry fs.DirEntry) bool {
	name := strings.ToLower(entry.Name())
	if entry.IsDir() {
		return strings.HasSuffix(name, ".xcodeproj")
	}
	return slices.Contains(projects, name) || strings.HasSuffix(name, ".csproj") || strings.HasSuffix(name, ".sln")
}

// isAside 是代码工程里的文件夹：同步照旧，只是不当成文集里的内容。
func isAside(folder string, inProject bool) bool {
	name := strings.ToLower(folder)
	return slices.Contains(packages, name) || inProject && slices.Contains(products, name)
}
