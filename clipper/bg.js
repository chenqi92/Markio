const PORTS = [27182, 27183, 27184, 27185, 27186];
const MENU_CLIP_PAGE = "markio-clip-page";
const MENU_CLIP_SELECTION = "markio-clip-selection";

chrome.runtime.onInstalled.addListener(async () => {
  try {
    await chrome.contextMenus.removeAll();
    chrome.contextMenus.create({
      id: MENU_CLIP_PAGE,
      title: "收进 Markio",
      contexts: ["page"]
    });
    chrome.contextMenus.create({
      id: MENU_CLIP_SELECTION,
      title: "把选中内容收进 Markio",
      contexts: ["selection"]
    });
  } catch (err) {
    console.error("contextMenus init error:", err);
  }
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  if (!tab || typeof tab.id !== "number") return;
  const mode = info.menuItemId === MENU_CLIP_SELECTION ? "selection" : "article";
  const result = await captureAndSend(tab.id, { mode, withSummary: false, onDuplicate: "" });
  if (result.ok) {
    await flashBadge(tab.id, "✓", "#1F7A4C");
  } else {
    await flashBadge(tab.id, "!", "#B45309");
  }
});

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  (async () => {
    try {
      const reply = await dispatchMessage(message || {});
      sendResponse(reply);
    } catch (err) {
      sendResponse({ ok: false, error: String(err?.message || err || "未知错误") });
    }
  })();
  return true;
});

async function dispatchMessage(msg) {
  switch (msg.type) {
    case "status":
      return await checkStatus();
    case "pair-start":
      return await startPairing();
    case "pair-confirm":
      return await confirmPairing(String(msg.code || ""));
    case "unpair":
      await chrome.storage.local.remove(["token", "pairId"]);
      return { ok: true };
    case "clip":
      return await captureAndSend(Number(msg.tabId), {
        mode: String(msg.mode || "article"),
        withSummary: Boolean(msg.withSummary),
        onDuplicate: String(msg.onDuplicate || "")
      });
    default:
      return { ok: false, error: "不支持的动作" };
  }
}

async function discoverPort() {
  const stored = await chrome.storage.local.get(["port"]);
  const candidates = [];
  if (typeof stored.port === "number" && PORTS.includes(stored.port)) {
    candidates.push(stored.port);
  }
  for (const p of PORTS) {
    if (!candidates.includes(p)) candidates.push(p);
  }
  for (const port of candidates) {
    const health = await probePort(port);
    if (health) {
      await chrome.storage.local.set({ port });
      return { port, health };
    }
  }
  return null;
}

async function probePort(port) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 1200);
  try {
    const res = await fetch(`http://127.0.0.1:${port}/clip/health`, {
      method: "GET",
      signal: controller.signal
    });
    if (!res.ok) return null;
    const json = await res.json();
    if (json && json.app === "markio") return json;
    return null;
  } catch {
    return null;
  } finally {
    clearTimeout(timer);
  }
}

async function checkStatus() {
  const found = await discoverPort();
  const stored = await chrome.storage.local.get(["token", "lastStatus"]);
  if (!found) {
    return {
      ok: true,
      reachable: false,
      paired: Boolean(stored.token),
      aiConfigured: false,
      lastStatus: stored.lastStatus || null
    };
  }
  return {
    ok: true,
    reachable: true,
    port: found.port,
    paired: Boolean(stored.token),
    aiConfigured: Boolean(found.health.ai),
    lastStatus: stored.lastStatus || null
  };
}

async function safeJson(res) {
  try {
    return await res.json();
  } catch {
    return {};
  }
}

async function startPairing() {
  const found = await discoverPort();
  if (!found) {
    return { ok: false, error: "未连上本机 Markio，请先在应用设置里打开“浏览器剪藏本机口”" };
  }
  const res = await fetch(`http://127.0.0.1:${found.port}/clip/pair/start`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ client: "Markio 浏览器扩展" })
  });
  const data = await safeJson(res);
  if (!res.ok || !data.pairId) {
    return { ok: false, error: data?.error || "发起配对失败" };
  }
  await chrome.storage.local.set({ pairId: data.pairId, port: found.port });
  return { ok: true, pairId: data.pairId };
}

async function confirmPairing(code) {
  const trimmed = code.trim();
  if (!/^\d{6}$/.test(trimmed)) {
    return { ok: false, error: "请输入 Markio 窗口上的 6 位数字" };
  }
  const stored = await chrome.storage.local.get(["pairId", "port"]);
  const found = stored.port ? { port: stored.port } : await discoverPort();
  if (!found || !stored.pairId) {
    return { ok: false, error: "配对已过期，请重新点“配对”" };
  }
  const res = await fetch(`http://127.0.0.1:${found.port}/clip/pair/confirm`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ pairId: stored.pairId, code: trimmed })
  });
  const data = await safeJson(res);
  if (!res.ok || !data.token) {
    return { ok: false, error: data?.error || "配对码不对" };
  }
  await chrome.storage.local.set({ token: data.token });
  await chrome.storage.local.remove(["pairId"]);
  return { ok: true };
}

async function captureAndSend(tabId, options) {
  if (!Number.isFinite(tabId)) {
    return { ok: false, error: "找不到当前标签页" };
  }
  const found = await discoverPort();
  if (!found) {
    const fail = { ok: false, error: "未连上本机 Markio，请先打开应用并在设置中开启本机剪藏口" };
    await chrome.storage.local.set({ lastStatus: fail });
    return fail;
  }
  const { token } = await chrome.storage.local.get(["token"]);
  if (!token) {
    const fail = { ok: false, needsPair: true, error: "请先完成一次 6 位数配对" };
    await chrome.storage.local.set({ lastStatus: fail });
    return fail;
  }

  try {
    await chrome.scripting.executeScript({
      target: { tabId },
      world: "MAIN",
      files: ["math-main.js"]
    });
  } catch {
    // 受限页面或不支持 MAIN world 时不阻断正文采集
  }

  let captured = null;
  try {
    const results = await chrome.scripting.executeScript({
      target: { tabId },
      files: ["capture.js"]
    });
    captured = results && results[0] ? results[0].result : null;
  } catch {
    const fail = { ok: false, error: "浏览器不允许读取这一页（系统页或商店页）" };
    await chrome.storage.local.set({ lastStatus: fail });
    return fail;
  }

  if (!captured || !captured.url) {
    const fail = { ok: false, error: "没有取到网页内容" };
    await chrome.storage.local.set({ lastStatus: fail });
    return fail;
  }

  const payload = {
    v: 1,
    id: crypto.randomUUID(),
    at: new Date().toISOString(),
    via: "extension",
    mode: options.mode || "article",
    withSummary: Boolean(options.withSummary),
    onDuplicate: options.onDuplicate || "",
    url: captured.url,
    base: captured.base,
    title: captured.title,
    lang: captured.lang,
    html: captured.html,
    selection: captured.selection
  };

  try {
    const res = await fetch(`http://127.0.0.1:${found.port}/clip/save`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        "Authorization": `Bearer ${token}`
      },
      body: JSON.stringify(payload)
    });
    if (res.status === 401 || res.status === 403) {
      await chrome.storage.local.remove(["token"]);
      const fail = { ok: false, needsPair: true, error: "配对已撤销，请重新配对" };
      await chrome.storage.local.set({ lastStatus: fail });
      return fail;
    }
    const data = await safeJson(res);
    if (!res.ok) {
      const fail = { ok: false, error: data?.error || `保存失败（${res.status}）` };
      await chrome.storage.local.set({ lastStatus: fail });
      return fail;
    }
    await chrome.storage.local.set({ lastStatus: data });
    return data;
  } catch {
    const fail = { ok: false, error: "发送给本机 Markio 时连接中断" };
    await chrome.storage.local.set({ lastStatus: fail });
    return fail;
  }
}

async function flashBadge(tabId, text, color) {
  try {
    await chrome.action.setBadgeBackgroundColor({ tabId, color });
    await chrome.action.setBadgeText({ tabId, text });
  } catch (err) {
    console.error("badge error:", err);
  }
}
