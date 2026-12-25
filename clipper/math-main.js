// 在页面主环境（MAIN world）里把 MathJax 3 / 4 的 TeX 原文写到节点属性上，供隔离环境的采集脚本读取。
(() => {
  try {
    const items = globalThis.MathJax?.startup?.document?.math;
    if (!items) return;
    for (const item of items) {
      if (item?.typesetRoot && typeof item.math === "string" && item.math.length > 0) {
        item.typesetRoot.setAttribute("data-tex", item.math);
        if (item.display) {
          item.typesetRoot.setAttribute("display", "true");
        }
      }
    }
  } catch {
    // 页面没有 MathJax 或结构不兼容时静默跳过
  }
})();
