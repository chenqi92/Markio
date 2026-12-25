// 在扩展隔离环境里采集当前页面与选区 HTML，不阻塞主线程，不篡改原网页布局。
(() => {
  const imgs = Array.from(document.images || []);
  const touched = [];
  for (const img of imgs) {
    if (img.currentSrc && !img.hasAttribute("data-current-src")) {
      img.setAttribute("data-current-src", img.currentSrc);
      touched.push(img);
    }
  }

  let selectionHtml = "";
  const sel = globalThis.getSelection ? globalThis.getSelection() : null;
  if (sel && !sel.isCollapsed && sel.rangeCount > 0) {
    const box = document.createElement("div");
    for (let i = 0; i < sel.rangeCount; i += 1) {
      box.appendChild(sel.getRangeAt(i).cloneContents());
    }
    selectionHtml = box.innerHTML;
  }

  const fullHtml = document.documentElement ? document.documentElement.outerHTML : "";

  for (const img of touched) {
    img.removeAttribute("data-current-src");
  }

  return {
    url: location.href,
    base: document.baseURI || location.href,
    title: document.title || "",
    contentType: document.contentType || "text/html",
    lang: (document.documentElement && document.documentElement.lang) || "",
    html: fullHtml,
    selection: selectionHtml
  };
})();
