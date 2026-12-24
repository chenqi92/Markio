// 网页上的小帮手。没有它，每一页也都能用。
"use strict";
(() => {
  const $ = (s, from = document) => from.querySelector(s), $$ = (s, from = document) => [...from.querySelectorAll(s)];
  const make = (tag, set, ...inside) => { const it = Object.assign(document.createElement(tag), set); it.append(...inside); return it; };
  const typing = () => /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement?.tagName) || document.activeElement?.isContentEditable;

  // 按 / 直接去搜索框
  addEventListener("keydown", (e) => {
    if (e.key !== "/" || e.ctrlKey || e.metaKey || e.altKey || typing()) return;
    const box = $(".box input");
    if (box?.offsetParent) { e.preventDefault(); box.focus(); box.select(); }
  });

  // 边打字边给几篇
  for (const box of $$(".box")) {
    const input = $("input", box);
    let list = null, at = -1, asked = "", timer = 0;
    const close = () => { list?.remove(); list = null; at = -1; input.removeAttribute("aria-activedescendant"); };
    const mark = (next) => {
      const all = $$("a", list);
      at = (next + all.length + 1) % (all.length + 1);
      all.forEach((it, i) => it.setAttribute("aria-selected", i === at));
      if (all[at]) input.setAttribute("aria-activedescendant", all[at].id); else input.removeAttribute("aria-activedescendant");
    };
    const look = async () => {
      const words = input.value.trim();
      if (words === asked) return;
      asked = words;
      if (!words) return close();
      try {
        const hits = await (await fetch(`${box.action}?suggest=${encodeURIComponent(words)}`)).json();
        if (words !== input.value.trim()) return;
        close();
        if (!hits.length || document.activeElement !== input) return;
        list = make("div", { className: "hits", id: "hits" }, ...hits.map((it, i) => make("a", { href: it.url, id: `hit${i}`, tabIndex: -1, textContent: it.title })));
        list.setAttribute("role", "listbox");
        $$("a", list).forEach((it) => it.setAttribute("role", "option"));
        box.append(list);
      } catch { close(); }
    };
    input.setAttribute("role", "combobox");
    input.setAttribute("aria-controls", "hits");
    input.addEventListener("input", (e) => { clearTimeout(timer); if (!e.isComposing) timer = setTimeout(look, 120); });
    input.addEventListener("compositionend", () => { timer = setTimeout(look, 60); });
    input.addEventListener("keydown", (e) => {
      if (!list || e.isComposing) return;
      if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); mark(at + (e.key === "ArrowDown" ? 1 : at < 0 ? 0 : -1)); }
      else if (e.key === "Escape") { e.preventDefault(); close(); }
      else if (e.key === "Enter" && at >= 0 && $$("a", list)[at]) { e.preventDefault(); $$("a", list)[at].click(); }
    });
    input.addEventListener("blur", () => setTimeout(close, 150));
  }

  // 带钟点的时间换成看的人自己这里的。只写了日子的照原样。写法和 words.go 一样
  const day = (t, now) => `${t.getFullYear() === now.getFullYear() ? "" : `${t.getFullYear()} 年 `}${t.getMonth() + 1} 月 ${t.getDate()} 日`;
  const noon = (t) => Date.UTC(t.getFullYear(), t.getMonth(), t.getDate());
  for (const it of $$("time[data-as]")) {
    const t = new Date(it.dateTime), now = new Date();
    if (isNaN(t)) continue;
    const past = (noon(now) - noon(t)) / 864e5, clock = [t.getHours(), t.getMinutes()].map((n) => String(n).padStart(2, "0")).join(":");
    it.textContent = it.dataset.as === "day" ? day(t, now) : `${["今天", "昨天"][past] ?? day(t, now)} ${clock}`;
  }

  // 复制
  const copy = async (words, from) => {
    try { await navigator.clipboard.writeText(words); } catch {
      const area = make("textarea", { value: words });
      document.body.append(area); area.select(); document.execCommand("copy"); area.remove();
    }
    const was = from.innerHTML;
    from.innerHTML = '<svg class="ic" viewBox="0 0 18 18"><path d="m3.5 9.5 3.6 3.500 7.400-8"/></svg>' + (from.textContent.trim() ? "复制好了" : "");
    setTimeout(() => { from.innerHTML = was; }, 1600);
  };
  for (const it of $$("[data-copy]")) { it.hidden = false; it.addEventListener("click", () => copy(it.dataset.copy || location.href, it)); }

  // 代码块：标出指定的行，右上角能复制
  for (const pre of $$(".read .doc pre:not(.mk-diagram pre)")) {
    const code = $("code", pre);
    if (!code) continue;
    const words = code.textContent;
    const lines = new Set((pre.dataset.lines || "").split(",").flatMap((it) => { const [a, b = a] = it.split("-").map(Number); return a && b >= a && b - a < 500 ? Array.from({ length: b - a + 1 }, (_, i) => a + i) : []; }));
    if (lines.size) code.innerHTML = code.innerHTML.replace(/\n$/, "").split("\n").map((it, i) => (lines.has(i + 1) ? `<span class="on">${it || " "}</span>` : `${it}\n`)).join("");
    const button = make("button", { className: "ib copy", type: "button", innerHTML: '<svg class="ic" viewBox="0 0 18 18"><rect x="6" y="6" width="9" height="9" rx="2"/><path d="M12 6V4.500A1.500 1.500 0 0 0 10.500 3h-6A1.500 1.500 0 0 0 3 4.500v6A1.500 1.500 0 0 0 4.500 12H6"/></svg>' });
    button.setAttribute("aria-label", "复制代码");
    button.addEventListener("click", () => copy(words.replace(/\n$/, ""), button));
    const box = make("div", { className: "code" });
    pre.replaceWith(box); box.append(pre, button);
  }

  // 图表：关在沙盒里的一小页来画，画好的当图片放上来。没画成的，原文还在那里
  const figures = $$(".mk-diagram[data-source]"), drawer = document.body.dataset.draw;
  if (figures.length && drawer) {
    const night = matchMedia("(prefers-color-scheme:dark)"), wanted = new Set();
    let frame = null, isReady = false;
    const send = (i) => frame.contentWindow.postMessage({ id: i, source: figures[i].dataset.source, dark: night.matches }, "*");
    const want = (i) => {
      wanted.add(i);
      if (isReady) return send(i);
      if (frame) return;
      frame = make("iframe", { src: drawer, tabIndex: -1, title: "" });
      frame.setAttribute("sandbox", "allow-scripts");
      const box = make("div", { className: "drawer" }, frame);
      box.setAttribute("aria-hidden", "true");
      document.body.append(box);
    };
    addEventListener("message", ({ data, source }) => {
      if (!frame || source !== frame.contentWindow) return;
      if (data.ready) { isReady = true; wanted.forEach(send); return; }
      const figure = figures[data.id];
      if (!figure || !data.svg || data.dark !== night.matches) return;
      const picture = $("img", figure) || make("img", { alt: figure.dataset.source });
      picture.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(data.svg)}`;
      picture.width = data.width; picture.height = data.height;
      // 窄屏上先缩，缩到六成再小就看不清了，改成左右滚
      picture.style.minWidth = `${Math.round(data.width * 0.6)}px`;
      if (!picture.isConnected) { $("pre", figure).hidden = true; figure.append(picture); }
      dispatchEvent(new Event("markio-drawn"));
    });
    // 快滚到了才去取画图的程序，它有好几兆
    const near = new IntersectionObserver((seen) => seen.forEach((it) => { if (it.isIntersecting) { near.unobserve(it.target); want(figures.indexOf(it.target)); } }), { rootMargin: "900px" });
    figures.forEach((it) => near.observe(it));
    night.addEventListener("change", () => { if (isReady) wanted.forEach(send); });
    addEventListener("beforeprint", () => figures.forEach((_, i) => { if (!wanted.has(i)) want(i); }));
  }

  // 让模型照着找到的几段答一答。字边来边换，人一走请求就断，那边也停
  const answer = $("[data-answer]");
  if (answer) {
    const words = $(".words", answer), button = $("button", answer);
    const fill = (it) => {
      if (it.html !== undefined) words.innerHTML = it.html;
      if (!it.from) return;
      // 每次送来的都是到现在的全部，换掉上一次的
      $(".from", answer)?.remove();
      if (it.from.length) answer.append(make("ul", { className: "from" }, ...it.from.map((one) => make("li", {}, make("i", { textContent: one.n }), make("a", { href: one.url, textContent: one.title })))));
    };
    const start = async () => {
      if (button) button.hidden = true;
      answer.hidden = false;
      answer.setAttribute("aria-busy", "true");
      let isWhole = false;
      try {
        const got = await fetch(answer.dataset.answer, { method: "POST", body: new URLSearchParams({ q: answer.dataset.q }) });
        if (!got.ok || !got.body) throw new Error(got.status);
        const reader = got.body.pipeThrough(new TextDecoderStream()).getReader();
        for (let rest = ""; ;) {
          const { value, done } = await reader.read();
          if (done) break;
          const lines = (rest + value).split("\n");
          rest = lines.pop();
          for (const line of lines) if (line.startsWith("data: ")) { const it = JSON.parse(line.slice(6)); isWhole ||= !!it.end; fill(it); }
        }
      } catch { /* 没写成就当没有这一块，下面找到的原文还在 */ }
      answer.setAttribute("aria-busy", "false");
      if (!isWhole) answer.hidden = true;
    };
    if (button) { button.hidden = false; answer.hidden = false; button.addEventListener("click", start); } else start();
  }

  // 目录跟着读到哪里
  const here = new Map($$(".here a").map((it) => [decodeURIComponent(it.hash.slice(1)), it]));
  if (here.size) {
    const heads = $$(".doc :is(h1,h2,h3)[id]").filter((it) => here.has(it.id));
    const follow = () => {
      const passed = heads.filter((it) => it.getBoundingClientRect().top < 130);
      const now = innerHeight + scrollY >= document.body.scrollHeight - 4 ? heads.at(-1) : passed.at(-1);
      for (const [id, link] of here) if (id === now?.id) link.setAttribute("aria-current", "true"); else link.removeAttribute("aria-current");
    };
    addEventListener("scroll", follow, { passive: true });
    follow();
  }

  // 格纸上高度不定的块补到整格；色带的高度告诉旁边的目录
  const fit = () => {
    const root = document.documentElement;
    if (root.dataset.surface === "ruled") for (const doc of $$(".read .doc")) {
      const cell = parseFloat(getComputedStyle(doc).lineHeight);
      for (const it of doc.children) {
        it.style.setProperty("--fit", "0px");
        const over = it.getBoundingClientRect().height % cell;
        if (over > 1 && cell - over > 1) it.style.setProperty("--fit", `${cell - over}px`);
      }
    }
    if (root.dataset.title === "band" && $(".read h1")) root.style.setProperty("--band", `${$(".read h1").offsetHeight + 30}px`);
  };
  fit();
  addEventListener("load", fit);
  addEventListener("markio-drawn", fit);
  let width = innerWidth;
  addEventListener("resize", () => { if (innerWidth !== width) { width = innerWidth; fit(); } });

  // 记住自己问过的，下次来还找得到
  const KEY = "markio-asked";
  let asked = [];
  try { asked = JSON.parse(localStorage.getItem(KEY)) || []; } catch { /* 不让存就算了 */ }
  const thread = document.body.dataset.thread;
  if (thread) {
    asked = [thread, ...asked.filter((it) => it !== thread)].slice(0, 20);
    try { localStorage.setItem(KEY, JSON.stringify(asked)); } catch { /* 同上 */ }
    // 开着这一页等回复，来了就更新；正在写字时不打断
    let count = +document.body.dataset.count;
    setInterval(async () => {
      if (document.hidden) return;
      try {
        const now = (await (await fetch(`/q/${thread}/news`)).json()).count;
        if (now === count || $("textarea")?.value.trim()) return;
        count = now;
        location.reload();
      } catch { /* 断网了，下次再看 */ }
    }, 15000);
  }
  const mine = $(".mine");
  if (mine && asked.length && !thread) {
    mine.href = `/q/${asked[0]}`;
    mine.hidden = false;
    fetch(`/q/${asked[0]}/news`).then((it) => (it.ok ? it.json() : null)).then((it) => {
      if (!it) { mine.hidden = true; try { localStorage.setItem(KEY, JSON.stringify(asked.slice(1))); } catch { /* 同上 */ } }
      else if (it.news) mine.append(" ", make("b", { className: "need", textContent: "1", ariaLabel: "有新回复" }));
    }).catch(() => {});
  }

  // 站主那几页
  if ("desk" in document.body.dataset) {
    const pane = $(".pane>.msgs");
    if (pane && innerWidth > 860) $(".pane").scrollTop = 1e6;
    for (const it of $$("[data-insert]")) {
      it.hidden = false;
      it.addEventListener("click", () => {
        const area = $("#reply textarea");
        area.setRangeText(it.dataset.insert, area.selectionStart, area.selectionEnd, "end");
        area.focus();
      });
    }
    $("#reply")?.addEventListener("keydown", (e) => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); e.currentTarget.requestSubmit(); } });
    // 换一家时，地址和去哪里拿密钥跟着换
    const provider = $("[data-provider]");
    if (provider) {
      const base = $("[name=base]"), keys = $("[data-keys]");
      const follow = (isFresh) => {
        const { base: at, keys: where } = provider.selectedOptions[0].dataset;
        if (isFresh) base.value = "";
        base.placeholder = at;
        keys.hidden = !where;
        if (where) $("a", keys).href = where;
      };
      provider.addEventListener("change", () => follow(true));
      follow(false);
    }
    // 有新问题时标题和角标跟着变
    const badge = $("[data-waiting]"), title = document.title.replace(/^\(\d+\+?\) /, "");
    setInterval(async () => {
      try {
        const answer = await fetch("/desk/news");
        if (!answer.ok) return;
        const { waiting } = await answer.json();
        badge.hidden = !waiting;
        badge.textContent = waiting;
        document.title = waiting ? `(${waiting}) ${title}` : title;
      } catch { /* 下次再看 */ }
    }, 20000);
  }
})();
