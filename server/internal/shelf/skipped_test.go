package shelf

import (
	"bytes"
	"encoding/json"
	"os"
	"slices"
	"strings"
	"testing"
)

// 几端一样的用例：不管的和代码工程里的，都不进公开的内容。
func Test不管的文件(t *testing.T) {
	data, err := os.ReadFile("../../../dialect/skipped.json")
	if err != nil {
		t.Fatal(err)
	}
	var suite struct {
		About string `json:"about"`
		Cases []struct {
			Name   string   `json:"name"`
			Paths  []string `json:"paths"`
			Hidden []string `json:"hidden"`
			Aside  []string `json:"aside"`
		} `json:"cases"`
	}
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(&suite); err != nil {
		t.Fatal(err)
	}
	if len(suite.Cases) == 0 {
		t.Fatal("没有找到用例")
	}
	for _, it := range suite.Cases {
		files := map[string]string{}
		for _, name := range it.Paths {
			files[name] = "# 一篇\n"
		}
		listed, err := open(t, files).Library().Files()
		if err != nil {
			t.Fatal(err)
		}
		hidden, aside := []string{}, []string{}
		for _, name := range it.Paths {
			switch {
			case slices.ContainsFunc(strings.Split(name, "/"), isHidden):
				hidden = append(hidden, name)
			case !slices.ContainsFunc(listed, func(file File) bool { return file.Path == name }):
				aside = append(aside, name)
			}
		}
		check(t, it.Name+"：系统的", hidden, it.Hidden)
		check(t, it.Name+"：工程里的", aside, it.Aside)
		if slices.ContainsFunc(listed, func(file File) bool { return slices.Contains(hidden, file.Path) }) {
			t.Errorf("%s：不管的也列出来了 %v", it.Name, listed)
		}
	}
}

// 工程文件夹在苹果上是个文件夹，名字的大小写也不一定。
func Test工程里的产物不公开(t *testing.T) {
	d := open(t, map[string]string{
		"应用/Demo.xcodeproj/project.pbxproj":   "x",
		"应用/Build/日志.md":                      "# 日志\n",
		"应用/说明.md":                            "# 说明\n\n见 [[日志]] ![图](Build/a.png) ![旧](../.markio/回收站/20261222-140500/图/b.png)\n",
		"应用/Build/a.png":                      "图",
		".markio/回收站/20261222-140500/图/b.png": "扔掉的图",
		".markio/回收站/20261222-140500/应用/旧.md": "# 扔掉的\n",
	})
	plan := d.publish("应用")
	check(t, "公开的", d.states("应用"), map[string]State{"应用/说明.md": Same})
	check(t, "附件", len(plan.Next.Assets), 0)
}
