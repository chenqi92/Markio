package main

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"strings"
	"testing"
	"time"
)

const me = "/v1.0/me/drive"

const (
	keepBoth = `{"item":{"@microsoft.graph.conflictBehavior":"fail"}}`
	takeOver = `{"item":{"@microsoft.graph.conflictBehavior":"replace"}}`
	asJSON   = "application/json"
)

// folder 在最外面建一个文件夹，回它的编号。
func (s side) folder(name string) string {
	s.t.Helper()
	return s.want(201, "POST", me+"/items/root/children", fmt.Sprintf(`{"name":%q,"folder":{}}`, name), "Content-Type", asJSON)["id"].(string)
}

func (s side) put(up, name, text string) map[string]any {
	s.t.Helper()
	return s.want(201, "PUT", me+"/items/"+up+":/"+name+":/content?@microsoft.graph.conflictBehavior=fail", text)
}

func text(v map[string]any, name string) string { s, _ := v[name].(string); return s }

// walk 一直翻到最后，回每一样最后一次是什么样子，和标记。
func (s side) walk(at string) (map[string]map[string]any, string) {
	s.t.Helper()
	seen := map[string]map[string]any{}
	for {
		out := s.want(200, "GET", at, "")
		for _, v := range out["value"].([]any) {
			item := v.(map[string]any)
			seen[text(item, "id")] = item
		}
		if next := text(out, "@odata.nextLink"); next != "" {
			at = next
			continue
		}
		return seen, text(out, "@odata.deltaLink")
	}
}

// jump 问一次内容在哪里，不跟过去。
func (s side) jump(id string) *http.Response {
	s.t.Helper()
	q, _ := http.NewRequest("GET", s.base+me+"/items/"+id+"/content", nil)
	q.Header.Set("Authorization", bearer)
	r, err := http.DefaultTransport.RoundTrip(q)
	if err != nil {
		s.t.Fatal(err)
	}
	s.t.Cleanup(func() { r.Body.Close() })
	return r
}

func (s side) read(id string) string {
	s.t.Helper()
	return text(s.want(200, "GET", s.jump(id).Header.Get("Location"), "", "Authorization", ""), "raw")
}

func Test微软的盘(t *testing.T) {
	s := start(t, "kind=onedrive")
	f := s.folder("笔记")
	tea := s.put(f, "tea.md", "一")
	s.want(409, "PUT", me+"/items/"+f+":/TEA.md:/content?@microsoft.graph.conflictBehavior=fail", "二")
	for i := range 9 {
		s.put(f, fmt.Sprintf("n%d.md", i), "x")
	}
	all, mark := s.walk(me + "/root/delta")
	if len(all) != 12 {
		t.Fatalf("该有 12 样：%v", all)
	}
	id := text(tea, "id")
	s.want(200, "GET", me+"/items/"+id, "")
	s.want(412, "DELETE", me+"/items/"+id, "", "If-Match", `"旧的"`)
	s.want(200, "PATCH", me+"/items/"+id, `{"name":"茶.md"}`, "If-Match", text(tea, "eTag"), "Content-Type", asJSON)
	// 只改了名字：eTag 变了，cTag 没变。
	now := s.want(200, "GET", me+"/items/"+id, "")
	if now["cTag"] != tea["cTag"] || now["eTag"] == tea["eTag"] {
		t.Fatalf("改名只该动 eTag：%v", now)
	}
	if got, _ := s.walk(mark); len(got) != 1 || text(got[id], "name") != "茶.md" {
		t.Fatalf("只该说变了的：%v", got)
	}
	_, mark = s.walk(mark)
	s.want(204, "DELETE", me+"/items/"+id, "", "If-Match", text(tea, "cTag"))
	if got, _ := s.walk(mark); got[id]["deleted"] == nil {
		t.Fatalf("删了要说：%v", got)
	}
	s.want(410, "GET", me+"/root/delta?token=999", "")
	s.want(200, "POST", "/fault", `{"path":"/root/delta","status":429,"headers":{"Retry-After":"7"}}`)
	s.want(429, "GET", me+"/root/delta", "")
	s.want(200, "GET", me+"/root/delta", "")
	s.want(400, "POST", "/fault", `{"stats":429}`)
	// 一夹不能挪进自己里面，挪到最外面不能写 root。
	deep := text(s.want(201, "POST", me+"/items/"+f+"/children", `{"name":"深","folder":{}}`, "Content-Type", asJSON), "id")
	s.want(400, "PATCH", me+"/items/"+f, `{"parentReference":{"id":"`+deep+`"}}`, "Content-Type", asJSON)
	s.want(404, "PATCH", me+"/items/"+deep, `{"parentReference":{"id":"root"}}`, "Content-Type", asJSON)
	s.want(400, "PATCH", me+"/items/"+deep, `{"nmae":"深"}`, "Content-Type", asJSON)
	s.want(400, "PATCH", me+"/items/"+deep, `{"name":"浅"}`, "Content-Type", "text/plain")
}

// 开会话没写明撞了怎么办的就是 fail：换已经有的，最后一片回 409。
func Test会话没写明的算撞了不收(t *testing.T) {
	s := start(t, "kind=onedrive")
	f := s.folder("笔记")
	tea := s.put(f, "tea.md", "旧的")
	id := text(tea, "id")
	open := func(status int, body, match string) string {
		t.Helper()
		return text(s.want(status, "POST", me+"/items/"+id+"/createUploadSession", body, "If-Match", match, "Content-Type", asJSON), "uploadUrl")
	}
	send := func(status int, up, body string, heads ...string) {
		t.Helper()
		s.want(status, "PUT", up, body, append([]string{"Content-Range", fmt.Sprintf("bytes 0-%d/%d", len(body)-1, len(body)), "Authorization", ""}, heads...)...)
	}
	for _, body := range []string{"{}", keepBoth} {
		up := open(200, body, text(tea, "cTag"))
		send(409, up, "新的")
		send(404, up, "新的")
	}
	if got := s.read(id); got != "旧的" {
		t.Fatalf("不该盖掉：%q", got)
	}
	up := open(200, takeOver, text(tea, "cTag"))
	send(401, up, "新的", "Authorization", bearer)
	send(200, up, "新的")
	// 交完了就没有这一次了。
	send(404, up, "新的")
	s.want(404, "GET", up, "", "Authorization", "")
	open(412, takeOver, text(tea, "cTag"))
	// 开好了，别人先写了：带着条件开的不收。
	now := text(s.want(200, "GET", me+"/items/"+id, ""), "cTag")
	up = open(200, takeOver, now)
	other := open(200, takeOver, now)
	send(200, other, "别人的")
	send(412, up, "我的")
	// 没带条件的照盖：忘了带，字就没了。
	up = open(200, takeOver, "")
	s.want(200, "PUT", me+"/items/"+id+"/content", "又一个人的")
	send(200, up, "盖掉的")
	// 停掉的也没有了；没写明的字段不收。
	up = open(200, takeOver, "")
	s.want(204, "DELETE", up, "", "Authorization", "")
	send(404, up, "新的")
	open(400, `{"conflictBehavior":"replace"}`, "")
	// 传着的时候被删了。
	up = open(200, takeOver, "")
	s.want(204, "DELETE", me+"/items/"+id, "")
	send(404, up, "新的")
	if leaks := s.leaks(); len(leaks) != 1 {
		t.Fatalf("多带了一次令牌：%v", leaks)
	}
}

func (s side) leaks() []string {
	s.t.Helper()
	r, err := http.Get(s.base + "/leaks")
	if err != nil {
		s.t.Fatal(err)
	}
	defer r.Body.Close()
	var out []string
	json.NewDecoder(r.Body).Decode(&out)
	return out
}

func Test一片一片传(t *testing.T) {
	s := start(t, "kind=onedrive")
	f := s.folder("笔记")
	data := bytes.Repeat([]byte("春茶"), 200_000)
	up := text(s.want(200, "POST", me+"/items/"+f+":/录音.m4a:/createUploadSession", keepBoth, "Content-Type", asJSON), "uploadUrl")
	piece := func(status, from, to, all int) map[string]any {
		t.Helper()
		return s.want(status, "PUT", up, string(data[from:to]), "Content-Range", fmt.Sprintf("bytes %d-%d/%d", from, to-1, all), "Authorization", "")
	}
	next := func(want string) {
		t.Helper()
		got := s.want(200, "GET", up, "", "Authorization", "")["nextExpectedRanges"].([]any)
		if len(got) != 1 || got[0] != want {
			t.Fatalf("该从 %s 接着：%v", want, got)
		}
	}
	next("0-")
	// 不是 320 KiB 的整数倍，长短对不上的，都不收。
	piece(400, 0, step+1, len(data))
	s.want(400, "PUT", up, "短了", "Content-Range", fmt.Sprintf("bytes 0-%d/%d", step-1, len(data)), "Authorization", "")
	if got := piece(202, 0, step, len(data))["nextExpectedRanges"].([]any); got[0] != fmt.Sprintf("%d-", step) {
		t.Fatalf("回的是 %v", got)
	}
	// 收过的、跳着来的，都是 416；一共多大不能改口。
	piece(416, 0, step, len(data))
	piece(416, 2*step, 3*step, len(data))
	piece(400, step, 2*step, len(data)-1)
	next(fmt.Sprintf("%d-", step))
	piece(202, step, 3*step, len(data))
	made := piece(201, 3*step, len(data), len(data))
	if got := text(made["file"].(map[string]any)["hashes"].(map[string]any), "quickXorHash"); got != quickXor(data) {
		t.Fatalf("散列 %s", got)
	}
	s.want(404, "GET", up, "", "Authorization", "")
	if got := s.read(text(made, "id")); got != string(data) {
		t.Fatal("拼起来不是原来的")
	}
}

func Test微软不收的名字(t *testing.T) {
	s := start(t, "kind=onedrive")
	f, other, third := s.folder("笔记"), s.folder("别的"), s.folder("再一个")
	id := text(s.put(f, "tea.md", "一"), "id")
	long := strings.Repeat("长", 255)
	for name, ok := range map[string]bool{
		"a:b": false, "CON": false, "lpt3": false, " 空": false, "空 ": false, "~$x": false, "x_VTI_y": false, "desktop.ini": false, ".lock": false, "a?b": false,
		long: true, long + "长": false, "con.md": true, "com10": true, "~x": true, ".lock.md": true, strings.Repeat("𠮷", 128): false,
	} {
		quoted, _ := json.Marshal(name)
		status := 400
		if ok {
			status = 201
		}
		s.want(status, "POST", me+"/items/"+f+"/children", `{"name":`+string(quoted)+`,"folder":{}}`, "Content-Type", asJSON)
		s.want(status, "PUT", me+"/items/"+other+":/"+escape(name)+":/content", "x")
		if ok {
			status = 200
		}
		s.want(status, "PATCH", me+"/items/"+id, `{"name":`+string(quoted)+`,"parentReference":{"id":"`+third+`"}}`, "Content-Type", asJSON)
	}
	// 整条路最多 400 个字，连上面几夹一起算。
	up := s.folder("深处")
	deep := text(s.want(201, "POST", me+"/items/"+up+"/children", `{"name":"`+strings.Repeat("深", 200)+`","folder":{}}`, "Content-Type", asJSON), "id")
	s.want(201, "PUT", me+"/items/"+deep+":/"+escape(strings.Repeat("名", 196))+":/content", "x")
	s.want(400, "PUT", me+"/items/"+deep+":/"+escape(strings.Repeat("字", 197))+":/content", "x")
}

func Test标记自己长了增量里看得见(t *testing.T) {
	s := start(t, "kind=onedrive&work=1&mute=1")
	f := s.folder("笔记")
	tea := s.put(f, "tea.md", "一")
	id := text(tea, "id")
	_, mark := s.walk(me + "/root/delta")
	s.want(200, "POST", me+"/test/bump", "")
	got, next := s.walk(mark)
	if got[id] == nil || got[id]["eTag"] == tea["eTag"] || got[id]["cTag"] != nil {
		t.Fatalf("单位的盘：说得出长了，不给 cTag：%v", got[id])
	}
	inside := s.want(200, "GET", me+"/items/"+f+"/children", "")["value"].([]any)
	if inside[0].(map[string]any)["cTag"] != nil {
		t.Fatalf("mute 的列一夹也不给：%v", inside)
	}
	if now := s.want(200, "GET", me+"/items/"+id, ""); now["cTag"] != tea["cTag"] {
		t.Fatalf("内容没变，cTag 不该变：%v", now)
	}
	// 慢半拍：这一次还没听说，下一次照旧说。
	s.want(200, "POST", me+"/test/bump", "")
	s.want(200, "POST", "/lag?times=1", "")
	if got, same := s.walk(next); len(got) != 0 || same != next {
		t.Fatalf("该是还没听说：%v %s", got, same)
	}
	if got, _ := s.walk(next); got[id] == nil {
		t.Fatal("下一次该说了")
	}
}

func Test笔记本里面有东西(t *testing.T) {
	s := start(t, "kind=onedrive")
	f := s.folder("笔记")
	book := s.want(201, "POST", me+"/test/package", `{"name":"本子","parentReference":{"id":"`+f+`"}}`, "Content-Type", asJSON)
	if book["package"] == nil || book["folder"] != nil {
		t.Fatalf("笔记本不是文件夹：%v", book)
	}
	child := s.put(text(book, "id"), "分区.one", "一")
	link := s.want(201, "POST", me+"/test/shortcut", `{"name":"共享","parentReference":{"id":"`+f+`"}}`, "Content-Type", asJSON)
	all, _ := s.walk(me + "/root/delta")
	if all[text(child, "id")] == nil || all[text(link, "id")]["remoteItem"] == nil {
		t.Fatalf("里面的、共享的都要说：%v", all)
	}
}

func Test取内容转到别处(t *testing.T) {
	for content, place := range map[string]string{"": "/down/", "graph": me, "host": "/site/down/"} {
		s := start(t, "kind=onedrive&host=chen.sharepoint.example&content="+content)
		id := text(s.put(s.folder("笔记"), "tea.md", "一"), "id")
		r := s.jump(id)
		if r.StatusCode != 302 || !strings.HasPrefix(r.Header.Get("Location"), s.base+place) {
			t.Fatalf("%q 该转到 %s：%v", content, place, r)
		}
		at := r.Header.Get("Location")
		status := map[string][2]int{"": {200, 401}, "graph": {401, 200}, "host": {401, 401}}[content]
		s.want(status[0], "GET", at, "", "Authorization", "")
		if got := text(s.want(200, "GET", me+"/test/data/"+id, ""), "raw"); got != "一" {
			t.Fatalf("后门给的是 %q", got)
		}
		s.want(status[1], "GET", at, "")
	}
	s := start(t, "kind=onedrive&content=direct")
	r := s.jump(text(s.put(s.folder("笔记"), "tea.md", "一"), "id"))
	if got, _ := io.ReadAll(r.Body); r.StatusCode != 200 || string(got) != "一" {
		t.Fatalf("直接给的是 %d %q", r.StatusCode, got)
	}
}

func (s side) renew(status int, refresh, scope string) map[string]any {
	s.t.Helper()
	form := "client_id=APP&grant_type=refresh_token&refresh_token=" + refresh
	if scope != "" {
		form += "&scope=" + escape(scope)
	}
	return s.want(status, "POST", "/common/oauth2/v2.0/token", form, "Authorization", "", "Content-Type", "application/x-www-form-urlencoded")
}

const chen = "chen-my.sharepoint.example"

func Test单位的上传地址要带那台主机的令牌(t *testing.T) {
	s := start(t, "kind=onedrive&work=1&rotate=1&host="+chen)
	if home := text(s.want(200, "GET", me+"?$select=webUrl", ""), "webUrl"); !strings.HasPrefix(home, "https://"+chen+"/") {
		t.Fatalf("盘在 %s", home)
	}
	f := s.folder("笔记")
	up := text(s.want(200, "POST", me+"/items/"+f+":/tea.md:/createUploadSession", keepBoth, "Content-Type", asJSON), "uploadUrl")
	if !strings.HasPrefix(up, s.base+"/site/up/") {
		t.Fatalf("上传地址 %s", up)
	}
	const part = "bytes 0-2/3"
	s.want(401, "PUT", up, "一", "Content-Range", part, "Authorization", "")
	if leaks := s.leaks(); len(leaks) != 0 {
		t.Fatalf("头一次没带不算错：%v", leaks)
	}
	s.want(401, "PUT", up, "一", "Content-Range", part)
	if leaks := s.leaks(); len(leaks) != 1 {
		t.Fatalf("接口的令牌送过去要记一笔：%v", leaks)
	}
	s.renew(400, "R1", "https://evil.example/.default offline_access")
	got := s.renew(200, "R1", "https://"+chen+"/.default offline_access")
	key := "Bearer " + text(got, "access_token")
	s.want(201, "PUT", up, "一", "Content-Range", part, "Authorization", key)
	// 那台主机的令牌接口不认；用过的续期令牌作废了，新的接着用，换回来的是接口的。
	s.want(401, "GET", me+"/root", "", "Authorization", key)
	if leaks := s.leaks(); len(leaks) != 1 {
		t.Fatalf("反过来也要记：%v", leaks)
	}
	s.renew(400, "R1", "Files.ReadWrite offline_access")
	graph := s.renew(200, text(got, "refresh_token"), "Files.ReadWrite offline_access")
	s.want(200, "GET", me+"/root", "", "Authorization", "Bearer "+text(graph, "access_token"))

	s = start(t, "kind=onedrive&work=1&refuse=1&host="+chen)
	if no := s.renew(400, "R1", "https://"+chen+"/.default offline_access"); no["suberror"] != "consent_required" {
		t.Fatalf("管理员没同意：%v", no)
	}
	s.renew(200, "R1", "Files.ReadWrite offline_access")
}

func Test散列(t *testing.T) {
	// 空的和一个字节的，别家的测试里也写着。
	for text, want := range map[string]string{"": "AAAAAAAAAAAAAAAAAAAAAAAAAAA=", "J": "SgAAAAAAAAAAAAAAAQAAAAAAAAA="} {
		if got := quickXor([]byte(text)); got != want {
			t.Fatalf("%q 是 %s", text, got)
		}
	}
	// 隔着 160 个字节对调两处，看不出来。
	a, b, c := strings.Repeat("a", 160), strings.Repeat("b", 160), strings.Repeat("c", 160)
	if quickXor([]byte(a+b+c)) != quickXor([]byte(c+b+a)) || quickXor([]byte(a+b)) == quickXor([]byte(a+c)) {
		t.Fatal("该看不出对调、看得出换了内容")
	}
}

func Test一夹最多给两百个(t *testing.T) {
	s := start(t, "kind=onedrive&page=1000")
	f := s.folder("笔记")
	for i := range 205 {
		s.put(f, fmt.Sprintf("%d.md", i), "x")
	}
	first := s.want(200, "GET", me+"/items/"+f+"/children?$top=999", "")
	rest := s.want(200, "GET", text(first, "@odata.nextLink"), "")
	if len(first["value"].([]any)) != 200 || len(rest["value"].([]any)) != 5 || rest["@odata.nextLink"] != nil {
		t.Fatal("该是 200 加 5")
	}
	out := s.want(200, "GET", me+"/root/delta", "")
	if len(out["value"].([]any)) != 207 {
		t.Fatalf("一页给 %d 个", len(out["value"].([]any)))
	}
}

// 另一家

const (
	octets = "application/octet-stream"
	ears   = "/2/files/list_folder/longpoll"
)

func (s side) call(status int, what, body string, heads ...string) map[string]any {
	s.t.Helper()
	return s.want(status, "POST", "/2/files/"+what, body, append([]string{"Content-Type", asJSON}, heads...)...)
}

func (s side) carry(status int, what, arg, data string) map[string]any {
	s.t.Helper()
	return s.want(status, "POST", "/2/files/"+what, data, "Dropbox-API-Arg", arg, "Content-Type", octets)
}

// entries 是接着问到底说了些什么，和新的标记。
func (s side) entries(cursor string) ([]string, string) {
	s.t.Helper()
	var all []string
	for {
		out := s.call(200, "list_folder/continue", fmt.Sprintf(`{"cursor":%q}`, cursor))
		for _, v := range out["entries"].([]any) {
			one := v.(map[string]any)
			all = append(all, text(one, ".tag")+" "+text(one, "path_display"))
		}
		cursor = text(out, "cursor")
		if out["has_more"] == false {
			return all, cursor
		}
	}
}

func same(t *testing.T, got []string, want ...string) {
	t.Helper()
	if strings.Join(got, "、") != strings.Join(want, "、") {
		t.Fatalf("要 %v\n是 %v", want, got)
	}
}

func Test另一家盘(t *testing.T) {
	s := start(t, "kind=dropbox&page=2")
	tea := s.carry(200, "upload", `{"path":"/\u7b14\u8bb0/tea.md","mode":"add","strict_conflict":true}`, "一")
	s.carry(409, "upload", `{"path":"/\u7b14\u8bb0/Tea.md","mode":"add","strict_conflict":true}`, "二")
	rev := text(tea, "rev")
	over := func(rev string) string {
		return `{"path":"/\u7b14\u8bb0/tea.md","mode":{".tag":"update","update":"` + rev + `"},"strict_conflict":true}`
	}
	now := s.carry(200, "upload", over(rev), "新")
	if now["id"] != tea["id"] || now[".tag"] != nil {
		t.Fatalf("换内容还是那一个，也不带 .tag：%v", now)
	}
	no := s.carry(409, "upload", over(rev), "旧的")["error"].(map[string]any)
	if text(no["reason"].(map[string]any), ".tag") != "conflict" {
		t.Fatalf("直接传的原因写在 reason 里：%v", no)
	}
	out := s.call(200, "list_folder", `{"path":"/笔记","recursive":true}`)
	if len(out["entries"].([]any)) == 0 {
		t.Fatal("没列出来")
	}
	_, cursor := s.entries(text(out, "cursor"))
	s.call(409, "delete_v2", `{"path":"/笔记/tea.md","parent_rev":"`+rev+`"}`)
	s.call(409, "move_v2", `{"from_path":"/笔记/tea.md","to_path":"/笔记/Tea.md"}`)
	gone := s.call(200, "delete_v2", `{"path":"/笔记/tea.md","parent_rev":"`+text(now, "rev")+`"}`)
	if text(gone["metadata"].(map[string]any), "name") != "tea.md" {
		t.Fatalf("删了要说删的是哪一个：%v", gone)
	}
	got, _ := s.entries(cursor)
	same(t, got, "deleted /笔记/tea.md")
	// 要换的那一份已经不在了，也要说出来。
	s.carry(409, "upload", over(text(now, "rev")), "再来")
	s.call(409, "list_folder", `{"path":"/没有"}`)
	s.call(409, "list_folder/continue", `{"cursor":"old"}`)
	s.call(200, "delete_v2", `{"path":"/笔记"}`)
	s.call(409, "list_folder/continue", fmt.Sprintf(`{"cursor":%q}`, cursor))
}

func Test删了的文件夹又建起来(t *testing.T) {
	s := start(t, "kind=dropbox&page=1")
	for _, name := range []string{"a", "b"} {
		s.carry(200, "upload", `{"path":"/deep/`+name+`.md","mode":"add"}`, "x")
	}
	_, cursor := s.entries("0|1|")
	s.call(200, "delete_v2", `{"path":"/deep"}`)
	s.carry(200, "upload", `{"path":"/Deep/c.md","mode":"add"}`, "y")
	got, _ := s.entries(cursor)
	// 先说没了，再说新的：不然早先那两篇会一直留着。
	same(t, got, "deleted /deep", "folder /Deep", "file /Deep/c.md")
}

func Test挪一整夹(t *testing.T) {
	s := start(t, "kind=dropbox")
	made := s.carry(200, "upload", `{"path":"/old/in/a.md","mode":"add"}`, "x")
	s.carry(200, "upload", `{"path":"/old/b.md","mode":"add"}`, "y")
	_, cursor := s.entries("0|1|")
	s.call(409, "move_v2", `{"from_path":"/old","to_path":"/old/in/new"}`)
	s.call(409, "move_v2", `{"from_path":"/old","to_path":"/OLD"}`)
	moved := s.call(200, "move_v2", `{"from_path":"/old","to_path":"/new/home"}`)
	if text(moved["metadata"].(map[string]any), ".tag") != "folder" {
		t.Fatalf("挪的是一夹：%v", moved)
	}
	got, _ := s.entries(cursor)
	same(t, got, "deleted /old", "folder /new", "folder /new/home", "folder /new/home/in", "file /new/home/b.md", "file /new/home/in/a.md")
	now := s.call(200, "get_metadata", `{"path":"/new/home/in/a.md"}`)
	if now["id"] != made["id"] || now["rev"] == made["rev"] {
		t.Fatalf("还是那一个，换了一版：%v", now)
	}
	s.call(409, "get_metadata", `{"path":"/old/b.md"}`)
	s.call(409, "delete_v2", `{"path":"/new","parent_rev":"1"}`)
	s.call(409, "create_folder_v2", `{"path":"/NEW/home"}`)
	s.call(409, "create_folder_v2", `{"path":"/new/home/b.md/in"}`)
	s.carry(409, "upload", `{"path":"/new/home","mode":"overwrite"}`, "z")
}

func Test另一家也一片一片传(t *testing.T) {
	s := start(t, "kind=dropbox")
	id := text(s.carry(200, "upload_session/start", `{"close":false}`, "春"), "session_id")
	at := func(offset int, more string) string {
		return fmt.Sprintf(`{"cursor":{"session_id":%q,"offset":%d}%s}`, id, offset, more)
	}
	s.carry(200, "upload_session/append_v2", at(3, ""), "茶")
	no := s.carry(409, "upload_session/append_v2", at(3, ""), "茶")["error"].(map[string]any)
	if text(no, ".tag") != "incorrect_offset" || no["correct_offset"] != 6.0 {
		t.Fatalf("要说清楚该从哪里接：%v", no)
	}
	commit := `,"commit":{"path":"/tea.md","mode":"add","strict_conflict":true}`
	no = s.carry(409, "upload_session/finish", at(3, commit), "。")["error"].(map[string]any)
	if text(no, ".tag") != "lookup_failed" || no["lookup_failed"].(map[string]any)["correct_offset"] != 6.0 {
		t.Fatalf("最后一片包在 lookup_failed 里：%v", no)
	}
	s.carry(200, "upload", `{"path":"/tea.md","mode":"add"}`, "别人的")
	no = s.carry(409, "upload_session/finish", at(6, commit), "。")["error"].(map[string]any)
	if text(no["path"].(map[string]any), ".tag") != "conflict" {
		t.Fatalf("分片的原因写在 path 里：%v", no)
	}
	s.call(200, "delete_v2", `{"path":"/tea.md"}`)
	// 没交成，带来的那一片可是已经收下了：再交要从后面接，正文是空的。
	no = s.carry(409, "upload_session/finish", at(6, commit), "。")["error"].(map[string]any)
	if text(no, ".tag") != "lookup_failed" || no["lookup_failed"].(map[string]any)["correct_offset"] != 9.0 {
		t.Fatalf("那一片已经在里面了：%v", no)
	}
	made := s.carry(200, "upload_session/finish", at(9, commit), "")
	if text(made, "content_hash") != contentHash([]byte("春茶。")) {
		t.Fatalf("拼起来不对：%v", made)
	}
	s.carry(409, "upload_session/finish", at(9, commit), "")
	s.carry(409, "upload", `{"path":"/b.md","mode":"add","content_hash":"`+contentHash([]byte("别的"))+`"}`, "一")
}

// 散列说的是这一次带来的这些，不是拼起来的一整份；commit 里没有这一样。
func Test分片的散列只管这一次的(t *testing.T) {
	s := start(t, "kind=dropbox")
	sum := func(text string) string { return `"content_hash":"` + contentHash([]byte(text)) + `"` }
	why := func(out map[string]any) string { return text(out["error"].(map[string]any), ".tag") }
	if got := why(s.carry(409, "upload_session/start", `{`+sum("别的")+`}`, "春")); got != "content_hash_mismatch" {
		t.Fatalf("开头那一片对不上：%s", got)
	}
	id := text(s.carry(200, "upload_session/start", `{`+sum("春")+`}`, "春"), "session_id")
	at := func(offset int, more string) string {
		return fmt.Sprintf(`{"cursor":{"session_id":%q,"offset":%d}%s}`, id, offset, more)
	}
	if got := why(s.carry(409, "upload_session/append_v2", at(3, ","+sum("春茶")), "茶")); got != "content_hash_mismatch" {
		t.Fatalf("中间那一片对不上：%s", got)
	}
	// 对不上的没有收下。
	s.carry(200, "upload_session/append_v2", at(3, ","+sum("茶")), "茶")
	const commit = `,"commit":{"path":"/tea.md","mode":"add","strict_conflict":true}`
	s.carry(400, "upload_session/finish", at(6, `,"commit":{"path":"/tea.md",`+sum("春茶。")+`}`), "。")
	if got := why(s.carry(409, "upload_session/finish", at(6, commit+","+sum("春茶。")), "。")); got != "content_hash_mismatch" {
		t.Fatalf("写的是一整份的：%s", got)
	}
	made := s.carry(200, "upload_session/finish", at(6, commit+","+sum("。")), "。")
	if text(made, "content_hash") != contentHash([]byte("春茶。")) {
		t.Fatalf("拼起来不对：%v", made)
	}
	// 说好不再往里放的，放不进去了，可是交得了。
	id = text(s.carry(200, "upload_session/start", `{"close":true}`, "春"), "session_id")
	if got := why(s.carry(409, "upload_session/append_v2", at(3, ""), "茶")); got != "closed" {
		t.Fatalf("关上了的：%s", got)
	}
	s.carry(200, "upload_session/finish", at(3, `,"commit":{"path":"/spring.md"}`), "")
	id = text(s.carry(200, "upload_session/start", `{}`, "春"), "session_id")
	s.carry(200, "upload_session/append_v2", at(3, `,"close":true`), "茶")
	s.carry(409, "upload_session/append_v2", at(6, ""), "。")
}

// 一次最多带这么多；分片传的，加起来多大都行。
func Test一次带得太多才不收(t *testing.T) {
	old := sheet
	sheet = 10
	t.Cleanup(func() { sheet = old })
	s := start(t, "kind=dropbox")
	const eight, eleven = "12345678", "12345678901"
	id := text(s.carry(200, "upload_session/start", `{}`, eight), "session_id")
	at := func(offset int, more string) string {
		return fmt.Sprintf(`{"cursor":{"session_id":%q,"offset":%d}%s}`, id, offset, more)
	}
	const commit = `,"commit":{"path":"/big.bin"}`
	for what, arg := range map[string]string{"upload": `{"path":"/a.bin"}`, "upload_session/start": `{}`, "upload_session/append_v2": at(8, ""), "upload_session/finish": at(8, commit)} {
		no := s.carry(409, what, arg, eleven)["error"].(map[string]any)
		if text(no, ".tag") != "payload_too_large" {
			t.Fatalf("%s：%v", what, no)
		}
	}
	s.carry(200, "upload_session/append_v2", at(8, ""), eight)
	if made := s.carry(200, "upload_session/finish", at(16, commit), eight); made["size"] != 24.0 {
		t.Fatalf("该有 24 个字节：%v", made)
	}
}

func Test参数照文档挑(t *testing.T) {
	s := start(t, "kind=dropbox")
	for _, one := range [][3]string{
		{"upload", `{"path":"/a.md","strictconflict":true}`, octets},
		{"upload", `{"path":"/茶.md"}`, octets},
		{"upload", `{"path":"a.md"}`, octets},
		{"upload", `{"path":"/a.md","mode":"newest"}`, octets},
		{"upload", `{"path":"/a.md"}`, asJSON},
		{"upload_session/start", `{"path":"/a.md"}`, octets},
		{"upload_session/finish", `{"cursor":{"session_id":"s1","offset":0},"commit":{"path":"/茶.md"}}`, octets},
		{"upload_session/finish", `{"cursor":{"session_id":"s1","offset":0},"commit":{"path":"/a.md","rev":"1"}}`, octets},
		{"download", `{"path":"/a.md"}`, "application/x-www-form-urlencoded"},
		// 编号、空间、版本当路径的，这里不会，要明说，不能当成名字。
		{"upload", `{"path":"ns:1/x.md"}`, octets},
		{"upload", `{"path":"id:a4ayc_80_OEAAAAAAAA0001","mode":"overwrite"}`, octets},
		{"download", `{"path":"rev:000000001"}`, octets},
	} {
		s.want(400, "POST", "/2/files/"+one[0], "一", "Dropbox-API-Arg", one[1], "Content-Type", one[2])
	}
	s.call(400, "list_folder", `{"path":"/"}`)
	s.call(400, "list_folder", `{"path":"","limit":5000}`)
	s.call(400, "list_folder", `{"path":"","recursive":"yes"}`)
	s.call(400, "get_metadata", `{"path":""}`)
	s.call(400, "list_folder", `{"path":""}`, "Content-Type", "text/plain")
	made := s.carry(200, "upload", `{"path":"/only.md"}`, "一")
	byID := fmt.Sprintf(`{"path":%q}`, text(made, "id"))
	s.carry(400, "download", byID, "")
	s.carry(400, "upload", byID, "二")
	s.call(400, "delete_v2", byID)
	s.call(400, "get_metadata", byID)
	if got, _ := s.entries("0|1|"); len(got) != 1 {
		t.Fatalf("多出来的是 %v", got)
	}
	s.call(200, "delete_v2", `{"path":"/only.md"}`)
	s.call(409, "create_folder_v2", `{"path":"/a "}`)
	s.call(409, "create_folder_v2", `{"path":"/a\\b"}`)
	s.call(200, "create_folder_v2", `{"path":"/a","autorename":false}`)
	s.call(401, "list_folder", `{"path":""}`, "Authorization", "Bearer x")
	// 三台主机分开接的时候，送错了地方是没有。
	s.want(200, "POST", "/api/2/files/list_folder", `{"path":""}`, "Content-Type", asJSON)
	s.want(404, "POST", "/content/2/files/list_folder", `{"path":""}`, "Content-Type", asJSON)
	s.want(404, "POST", "/api/2/files/upload", "一", "Dropbox-API-Arg", `{"path":"/b.md"}`, "Content-Type", octets)
	s.want(200, "POST", "/content/2/files/upload", "一", "Dropbox-API-Arg", `{"path":"/b.md"}`, "Content-Type", octets)
}

func Test等着听动静(t *testing.T) {
	s := start(t, "kind=dropbox&poll=200")
	s.call(200, "create_folder_v2", `{"path":"/a"}`)
	cursor := text(s.call(200, "list_folder", `{"path":"/a","recursive":true}`), "cursor")
	listen := func(status int, body string, heads ...string) map[string]any {
		return s.want(status, "POST", ears, body, append([]string{"Content-Type", asJSON, "Authorization", ""}, heads...)...)
	}
	ask := fmt.Sprintf(`{"cursor":%q,"timeout":30}`, cursor)
	begun := time.Now()
	if out := listen(200, ask); out["changes"] != false || time.Since(begun) < 200*time.Millisecond {
		t.Fatalf("没有动静要等到点：%v %v", out, time.Since(begun))
	}
	s = start(t, "kind=dropbox")
	s.call(200, "create_folder_v2", `{"path":"/a"}`)
	cursor = text(s.call(200, "list_folder", `{"path":"/a","recursive":true}`), "cursor")
	ask = fmt.Sprintf(`{"cursor":%q,"timeout":30}`, cursor)
	// 在旁边等的那一个不许自己 Fatal：只停得掉它自己，这边会一直等下去。
	type told struct {
		status int
		out    map[string]any
	}
	heard := make(chan told, 1)
	go func() {
		status, out := s.ask("POST", ears, ask, "Content-Type", asJSON, "Authorization", "")
		heard <- told{status, out}
	}()
	// 别处的动静不算。
	s.carry(200, "upload", `{"path":"/b.md"}`, "一")
	select {
	case out := <-heard:
		t.Fatalf("不归它管的也说了：%v", out)
	case <-time.After(150 * time.Millisecond):
	}
	s.carry(200, "upload", `{"path":"/a/b.md"}`, "一")
	select {
	case got := <-heard:
		if got.status != 200 || got.out["changes"] != true {
			t.Fatalf("该说变了：%v", got)
		}
	case <-time.After(5 * time.Second):
		t.Fatal("有了动静五秒都没说")
	}
	// 早就变了的马上说。
	if out := listen(200, ask); out["changes"] != true {
		t.Fatalf("该说变了：%v", out)
	}
	listen(409, `{"cursor":"old","timeout":30}`)
	listen(400, `{"cursor":"x","timeout":5}`)
	listen(400, `{"timeout":30}`)
	listen(401, ask, "Authorization", bearer)
	if leaks := s.leaks(); len(leaks) != 1 {
		t.Fatalf("这一处不带令牌：%v", leaks)
	}
}

func Test几个一起写的拦下来(t *testing.T) {
	s := start(t, "kind=dropbox&busy=1")
	seen := make(chan int, 8)
	for i := range 8 {
		go func() {
			q, _ := http.NewRequest("POST", s.base+"/2/files/upload", strings.NewReader("x"))
			q.Header.Set("Authorization", bearer)
			q.Header.Set("Content-Type", octets)
			q.Header.Set("Dropbox-API-Arg", fmt.Sprintf(`{"path":"/%d.md"}`, i))
			r, err := http.DefaultClient.Do(q)
			if err != nil {
				seen <- 0
				return
			}
			io.Copy(io.Discard, r.Body)
			r.Body.Close()
			seen <- r.StatusCode
		}()
	}
	all := map[int]int{}
	for range 8 {
		all[<-seen]++
	}
	if all[200] == 0 || all[429] == 0 || all[200]+all[429] != 8 {
		t.Fatalf("该有收下的、有拦下的：%v", all)
	}
	// 排着队来的都收。
	for i := range 4 {
		s.carry(200, "upload", fmt.Sprintf(`{"path":"/again%d.md"}`, i), "x")
	}
}

func Test慢半拍的列表(t *testing.T) {
	s := start(t, "kind=dropbox")
	_, cursor := s.entries("0|1|")
	s.carry(200, "upload", `{"path":"/a.md"}`, "一")
	s.want(200, "POST", "/lag", "")
	got, now := s.entries(cursor)
	if len(got) != 0 || now != cursor {
		t.Fatalf("该是还没听说：%v %s", got, now)
	}
	got, _ = s.entries(cursor)
	same(t, got, "file /a.md")
}

// 慢的是刚才那几下，不是列到一半就说列完了：真的从来不这样。
func Test慢半拍不把列到一半的说成列完了(t *testing.T) {
	s := start(t, "kind=onedrive&page=2")
	f := s.folder("笔记")
	for i := range 8 {
		s.put(f, fmt.Sprintf("%d.md", i), "x")
	}
	s.want(200, "POST", "/lag?times=1", "")
	all, mark := s.walk(me + "/root/delta")
	if len(all) != 10 {
		t.Fatalf("该有 10 样：%v", all)
	}
	made := text(s.put(f, "新.md", "x"), "id")
	// 一直留到问变了什么的那一次才用掉。
	if got, same := s.walk(mark); len(got) != 0 || same != mark {
		t.Fatalf("该是还没听说：%v", got)
	}
	if got, _ := s.walk(mark); got[made] == nil {
		t.Fatal("下一次该说了")
	}

	s = start(t, "kind=dropbox&page=2")
	for i := range 8 {
		s.carry(200, "upload", fmt.Sprintf(`{"path":"/a/%d.md"}`, i), "x")
	}
	s.want(200, "POST", "/lag?times=1", "")
	first := s.call(200, "list_folder", `{"path":"/a","recursive":true}`)
	got, cursor := s.entries(text(first, "cursor"))
	if count := len(got) + len(first["entries"].([]any)); count != 9 {
		t.Fatalf("该有 9 样：%v %v", first, got)
	}
	s.carry(200, "upload", `{"path":"/a/new.md"}`, "x")
	if got, now := s.entries(cursor); len(got) != 0 || now != cursor {
		t.Fatalf("该是还没听说：%v", got)
	}
	got, _ = s.entries(cursor)
	same(t, got, "file /a/new.md")
}

// 一页一个也要翻得完。
func Test一页一个也列得完(t *testing.T) {
	s := start(t, "kind=onedrive&page=1")
	f := s.folder("笔记")
	s.put(f, "a.md", "x")
	s.put(f, "b.md", "x")
	at, seen := me+"/root/delta", 0
	for range 10 {
		out := s.want(200, "GET", at, "")
		seen += len(out["value"].([]any))
		if text(out, "@odata.deltaLink") != "" {
			if seen != 4 {
				t.Fatalf("该说 4 样，说了 %d 样", seen)
			}
			// 没有动静的，什么都不再说。
			if again, _ := s.walk(text(out, "@odata.deltaLink")); len(again) != 0 {
				t.Fatalf("又说了一遍：%v", again)
			}
			return
		}
		at = text(out, "@odata.nextLink")
	}
	t.Fatal("翻了十页还没完")
}

// 说了一页几个的，列一夹也照着分页；没说的照真的来，两百个。
func Test列一夹也分页(t *testing.T) {
	for query, pages := range map[string]int{"": 1, "&page=2": 3, "&page=5": 1} {
		s := start(t, "kind=onedrive"+query)
		f := s.folder("笔记")
		for i := range 5 {
			s.put(f, fmt.Sprintf("%d.md", i), "x")
		}
		seen, count := map[string]bool{}, 0
		for at := me + "/items/" + f + "/children?$top=200"; at != ""; count++ {
			out := s.want(200, "GET", at, "")
			for _, v := range out["value"].([]any) {
				seen[text(v.(map[string]any), "name")] = true
			}
			at = text(out, "@odata.nextLink")
		}
		if len(seen) != 5 || count != pages {
			t.Fatalf("%q：%d 页，%v", query, count, seen)
		}
	}
}

// 上面哪一级删了、挪走了，这一夹也就没了：等着的要听见，后来又建起来的要先说原来的没了。
func Test上面的文件夹没了也听得见(t *testing.T) {
	for _, how := range []string{"delete_v2", "move_v2"} {
		s := start(t, "kind=dropbox")
		s.carry(200, "upload", `{"path":"/a/b/old.md"}`, "x")
		_, cursor := s.entries("0|1|/a/b")
		s.call(200, how, map[string]string{"delete_v2": `{"path":"/a"}`, "move_v2": `{"from_path":"/a","to_path":"/z"}`}[how])
		begun := time.Now()
		out := s.want(200, "POST", ears, fmt.Sprintf(`{"cursor":%q,"timeout":30}`, cursor), "Content-Type", asJSON, "Authorization", "")
		if out["changes"] != true || time.Since(begun) > 5*time.Second {
			t.Fatalf("%s：该马上说变了：%v %v", how, out, time.Since(begun))
		}
		s.call(409, "list_folder/continue", fmt.Sprintf(`{"cursor":%q}`, cursor))
		s.carry(200, "upload", `{"path":"/a/b/new.md"}`, "y")
		got, _ := s.entries(cursor)
		same(t, got, "deleted /a/b", "folder /a/b", "file /a/b/new.md")
	}
}

// 续期令牌是最要紧的一样：送到别的门口的，换不成，还要记一笔。
func Test续期令牌送错了地方(t *testing.T) {
	send := func(s side, status int, at string) {
		t.Helper()
		s.want(status, "POST", at, "client_id=APP&grant_type=refresh_token&refresh_token=R1", "Authorization", "", "Content-Type", "application/x-www-form-urlencoded")
	}
	s := start(t, "kind=onedrive&host="+chen)
	for _, door := range []string{"/site", "/up", "/down", "/v1.0"} {
		send(s, 404, door+"/common/oauth2/v2.0/token")
		if leaks := s.leaks(); len(leaks) != 1 {
			t.Fatalf("%s：%v", door, leaks)
		}
	}
	s.renew(200, "R1", "Files.ReadWrite offline_access")
	d := start(t, "kind=dropbox")
	for _, door := range []string{"/content", "/notify"} {
		send(d, 404, door+"/oauth2/token")
		if leaks := d.leaks(); len(leaks) != 1 {
			t.Fatalf("%s：%v", door, leaks)
		}
	}
	send(d, 200, "/oauth2/token")
	send(d, 200, "/api/oauth2/token")
	if leaks := append(s.leaks(), d.leaks()...); len(leaks) != 0 {
		t.Fatalf("送对了的不该记：%v", leaks)
	}
}

// 最外面不能叫 forms，别处可以。
func Test最外面留着的名字(t *testing.T) {
	s := start(t, "kind=onedrive")
	f := s.folder("笔记")
	for _, name := range []string{"forms", "Forms"} {
		s.want(400, "POST", me+"/items/root/children", `{"name":"`+name+`","folder":{}}`, "Content-Type", asJSON)
	}
	s.want(400, "PATCH", me+"/items/"+f, `{"name":"FORMS"}`, "Content-Type", asJSON)
	s.want(201, "POST", me+"/items/"+f+"/children", `{"name":"Forms","folder":{}}`, "Content-Type", asJSON)
	s.want(201, "PUT", me+"/items/"+root+":/forms.md:/content", "x")
}

func Test不认识的开关要报错(t *testing.T) {
	h := &house{rooms: map[string]*room{}, root: t.TempDir()}
	try := func(query string) error {
		m, err := read(must(parse(query)))
		if err == nil {
			_, err = h.make(m)
		}
		return err
	}
	for _, bad := range []string{
		"kind=onedrive&wrok=1", "kind=x", "kind=onedrive&page=0", "kind=onedrive&content=host", "kind=onedrive&content=x",
		// 只有 1 和 0，写成别的不能悄悄当成没开；别家的开关也不收。
		"kind=onedrive&work=true", "kind=onedrive&mute=", "kind=onedrive&rotate=yes", "kind=dropbox&busy=on",
		"kind=onedrive&busy=1", "kind=onedrive&poll=5", "kind=dropbox&work=1", "kind=dropbox&host=a.example", "kind=git&page=5", "kind=onedrive&format=sha1", "work=1", "kind=onedrive&work=1&work=0",
	} {
		if try(bad) == nil {
			t.Fatalf("%s 该报错", bad)
		}
	}
	for _, good := range []string{"kind=onedrive&work=0", "kind=onedrive&page=9&work=1&mute=1&host=a.example&content=host&rotate=1&refuse=0", "kind=dropbox&page=9&busy=1&poll=5"} {
		if err := try(good); err != nil {
			t.Fatalf("%s：%v", good, err)
		}
	}
	s := start(t, "kind=onedrive&work=0")
	if kind := s.want(200, "GET", me, "")["driveType"]; kind != "personal" {
		t.Fatalf("写 0 是没开：%v", kind)
	}
}
