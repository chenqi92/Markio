// 画图表的那一小页。它关在沙盒里，网页把原文交过来，它画成 SVG 交回去；前面拼着两种颜色的设置 looks。
"use strict";
(() => {
  // 看不见的页面系统不替它刷新，等刷新的都换成马上做。
  const next = new MessageChannel(), acts = new Map();
  let count = 0, last = Promise.resolve();
  next.port1.onmessage = ({ data }) => { const act = acts.get(data); acts.delete(data); act?.(performance.now()); };
  window.requestAnimationFrame = (act) => (acts.set(++count, act), next.port2.postMessage(count), count);
  window.cancelAnimationFrame = (id) => acts.delete(id);
  const one = async ({ id, source, dark }) => {
    try {
      mermaid.initialize(dark ? looks.dark : looks.light);
      document.body.replaceChildren();
      const { svg } = await mermaid.render(`d${id}`, source);
      document.body.innerHTML = svg;
      const it = document.body.firstElementChild, box = it.viewBox.baseVal;
      const width = Math.ceil(box?.width || it.getBoundingClientRect().width), height = Math.ceil(box?.height || it.getBoundingClientRect().height);
      it.removeAttribute("style");
      it.setAttribute("width", width);
      it.setAttribute("height", height);
      return { id, dark, width, height, svg: new XMLSerializer().serializeToString(it) };
    } catch {
      return { id, dark };
    } finally {
      document.body.replaceChildren();
    }
  };
  // 一张一张来，几张同时画会互相踩到。
  addEventListener("message", ({ data, source }) => {
    if (source !== parent) return;
    last = last.then(() => one(data)).then((it) => parent.postMessage(it, "*"));
  });
  parent.postMessage({ ready: true }, "*");
})();
