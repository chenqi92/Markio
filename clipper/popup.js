const connEl = document.getElementById("conn");
const pairBox = document.getElementById("pair-box");
const codeRow = document.getElementById("code-row");
const pairCodeInput = document.getElementById("pair-code");
const btnPairStart = document.getElementById("btn-pair-start");
const btnPairConfirm = document.getElementById("btn-pair-confirm");
const clipBox = document.getElementById("clip-box");
const summaryRow = document.getElementById("summary-row");
const withSummaryInput = document.getElementById("with-summary");
const btnClip = document.getElementById("btn-clip");
const dupBox = document.getElementById("dup-box");
const dupMsg = document.getElementById("dup-msg");
const btnReplace = document.getElementById("btn-replace");
const btnBeside = document.getElementById("btn-beside");
const btnCancelDup = document.getElementById("btn-cancel-dup");
const statusEl = document.getElementById("status");

function setStatus(text, kind = "") {
  statusEl.textContent = text || "";
  statusEl.className = kind ? `status ${kind}` : "status";
}

function selectedMode() {
  const checked = document.querySelector('input[name="mode"]:checked');
  return checked ? checked.value : "article";
}

async function activeTabId() {
  const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
  return tabs && tabs[0] ? tabs[0].id : null;
}

async function refresh() {
  const state = await chrome.runtime.sendMessage({ type: "status" });
  if (!state || !state.reachable) {
    connEl.textContent = "未开启";
    connEl.className = "dot";
    pairBox.hidden = true;
    clipBox.hidden = true;
    setStatus("请先打开 Markio 并在设置里开启“浏览器剪藏本机口”", "error");
    return;
  }
  connEl.textContent = state.paired ? "已连上" : "待配对";
  connEl.className = state.paired ? "dot online" : "dot";
  pairBox.hidden = Boolean(state.paired);
  clipBox.hidden = !state.paired;
  summaryRow.hidden = !state.aiConfigured;
  setStatus("");
}

btnPairStart.addEventListener("click", async () => {
  btnPairStart.disabled = true;
  setStatus("");
  const res = await chrome.runtime.sendMessage({ type: "pair-start" });
  btnPairStart.disabled = false;
  if (!res || !res.ok) {
    setStatus(res?.error || "发起配对失败", "error");
    return;
  }
  codeRow.hidden = false;
  pairCodeInput.focus();
  setStatus("输入 Markio 窗口弹出的 6 位数字");
});

btnPairConfirm.addEventListener("click", async () => {
  btnPairConfirm.disabled = true;
  const res = await chrome.runtime.sendMessage({
    type: "pair-confirm",
    code: pairCodeInput.value
  });
  btnPairConfirm.disabled = false;
  if (!res || !res.ok) {
    setStatus(res?.error || "配对失败", "error");
    return;
  }
  codeRow.hidden = true;
  pairCodeInput.value = "";
  await refresh();
  setStatus("配对完成", "ok");
});

async function runClip(onDuplicate = "") {
  const tabId = await activeTabId();
  if (typeof tabId !== "number") {
    setStatus("找不到当前标签页", "error");
    return;
  }
  btnClip.disabled = true;
  dupBox.hidden = true;
  setStatus("正在收进 Markio…");
  const res = await chrome.runtime.sendMessage({
    type: "clip",
    tabId,
    mode: selectedMode(),
    withSummary: Boolean(withSummaryInput.checked),
    onDuplicate
  });
  btnClip.disabled = false;

  if (!res) {
    setStatus("剪藏失败", "error");
    return;
  }
  if (res.needsPair) {
    await refresh();
    setStatus(res.error || "请先配对", "error");
    return;
  }
  if (res.duplicate && !onDuplicate) {
    dupBox.hidden = false;
    btnReplace.hidden = !res.canReplace;
    dupMsg.textContent = res.canReplace
      ? "这一网址已经剪过，要怎么放？"
      : "这一网址已经剪过且本地改过，可另放一篇。";
    setStatus("");
    return;
  }
  if (!res.ok) {
    setStatus(res.error || "没存下来", "error");
    return;
  }
  const extra = res.failedImages > 0 ? `（${res.failedImages} 张图保留了原网址）` : "";
  setStatus(`已存到 ${res.path || "剪藏"}${extra}`, "ok");
}

btnClip.addEventListener("click", async () => {
  await runClip("");
});

btnReplace.addEventListener("click", async () => {
  await runClip("replace");
});

btnBeside.addEventListener("click", async () => {
  await runClip("beside");
});

btnCancelDup.addEventListener("click", () => {
  dupBox.hidden = true;
  setStatus("已取消");
});

refresh();
