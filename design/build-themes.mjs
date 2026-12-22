// 读取 themes/*.json，校验后生成 prototype/themes.css 和 prototype/themes.js。
// 任一主题不过关就整体失败，不会写出半成品。用法：node design/build-themes.mjs
import { readdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const ORDER = ["native", "ink", "manuscript", "celadon", "cyanotype", "gear", "jacket", "contrast"];
const MODES = ["light", "dark"];

// 变体位：主题只能从这些画法里挑，不能带自己的样式
const SLOTS = {
  surface: ["plain", "ruled", "gutter"],
  title: ["plain", "center", "band", "print"],
  quote: ["rule", "hang", "box"],
  need: ["tint", "seal", "pen", "lamp"],
  link: ["color", "underline"],
  table: ["plain", "three", "grid", "fill"],
  cover: ["fold", "thread", "exercise", "glaze", "photogram", "plate", "cloth", "block"],
  image: ["plain", "ink", "tone", "print"],
  bar: ["plain", "strip", "cloth"],
  list: ["rows", "ruled"],
  msg: ["fill", "line", "outline"],
  note: ["card", "margin", "label", "frame"],
  tint: ["plain", "book"],
  digits: ["ui", "mono"],
};
// 数字字段：写成哪个 CSS 变量、什么单位
const NUMBERS = {
  type: { size: ["size", "px"], leading: ["lead", ""], measure: ["measure", ""], headingWeight: ["hw", ""], titleSize: ["title", "px"], tracking: ["track", "em"], rowSize: ["rt", "px"] },
  chrome: { text: ["ui", "px"], small: ["ui2", "px"], row: ["row", "px"], icon: ["ic", "px"], line: ["lw", "px"], side: ["sw", "px"], list: ["lsw", "px"] },
  shape: { radius: ["r", "px"], radiusLarge: ["R", "px"], control: ["ctl", "px"] },
};
const GENERIC = new Set(["serif", "sans-serif", "monospace"]);

// ---------- 颜色 ----------
const bytes = (hex) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
const rgb = (hex) => bytes(hex).map((v) => v / 255).map((v) => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
const mix = (a, b, share) => "#" + bytes(a).map((v, i) => Math.round(v * share + bytes(b)[i] * (1 - share)).toString(16).padStart(2, "0")).join("");
const luminance = (hex) => {
  const [r, g, b] = rgb(hex);
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};
const contrast = (a, b) => {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
};
const oklch = (hex) => {
  const [r, g, b] = rgb(hex);
  const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
  const m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
  const s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
  const A = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s;
  const B = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s;
  return { c: Math.hypot(A, B), h: ((Math.atan2(B, A) * 180) / Math.PI + 360) % 360 };
};
const isHex = (v) => /^#[0-9a-f]{6}$/i.test(v ?? "");

// 前景, 背景：正文级文字
const TEXT = [
  ["ink", "page"], ["ink2", "page"], ["ink3", "page"], ["heading", "page"], ["link", "page"],
  ["ink", "list"], ["ink2", "list"], ["ink3", "list"], ["ink", "raised"], ["ink2", "raised"], ["ink3", "raised"],
  ["ink", "sunk"], ["ink2", "sunk"], ["ink", "needWash"], ["ink2", "needWash"], ["ink", "mark"], ["ink", "sel"],
  ["sideInk", "side"], ["sideInk2", "side"], ["sideWashInk", "sideWash"], ["barInk", "bar"], ["barInk2", "bar"],
  ["onAccent", "accent"], ["washInk", "wash"], ["onNeed", "need"], ["need", "page"], ["need", "needWash"],
  ["need", "list"], ["ok", "page"], ["bad", "page"], ["syn", "page"],
  ["k1", "sunk"], ["k2", "sunk"], ["k3", "sunk"], ["k4", "sunk"], ["k5", "sunk"],
];
// 前景, 背景：图形和控件边界
const GRAPHIC = [["edge", "page"], ["edge", "raised"]];
// 侧栏里小书脊的外圈，深浅和 app.css 的 .bk 一致
const spine = (c) => [mix(c.sideInk, c.side, 0.6), "side", 3];
// 红笔圈没有底色，直接压在侧栏上
const PEN = [["need", "side"], ["need", "sideWash"]];
const KEYS = [...new Set([...TEXT, ...GRAPHIC].flat()), "desk", "line", "rule", "sideLine", "lamp", "coverPaper", "coverInk"];

// 封面上的字：[前景, 背景, 要求]。k 是这一本的封面色，大字按 3 算
const COVER_TEXT = {
  fold: (k, c) => [[k, c.coverPaper, 3], [c.coverInk, c.coverPaper, 4.5]],
  thread: (k, c) => [[c.coverInk, c.coverPaper, 4.5]],
  exercise: (k, c) => [[c.coverInk, c.coverPaper, 4.5], [k, c.coverPaper, 3]],
  glaze: (k, c) => [[c.coverInk, mix(k, c.coverPaper, 0.38), 4.5]],
  photogram: (k, c) => [[c.coverPaper, k, 4.5]],
  plate: (k, c) => [[contrast(c.coverPaper, k) > contrast(c.coverInk, k) ? c.coverPaper : c.coverInk, k, 4.5]],
  cloth: (k, c) => [[c.coverPaper, k, 4.5]],
  block: (k, c) => [[c.coverInk, c.coverPaper, 7]],
};

// tint 为 book 时，色带、选中和链接都从当前文集的封面色推出来
const shades = (t, mode) => (mode === "dark" ? t.coversDark : t.covers);
const bookColors = (t, mode) => {
  const { page, coverPaper: paper, coverInk: ink } = t[mode];
  return shades(t, mode).map((cover) => ({
    bar: cover, barInk: paper, barInk2: mix(paper, cover, 0.88), sideWash: cover, sideWashInk: paper,
    ...(mode === "dark"
      ? { link: mix(cover, paper, 0.45), accent: mix(cover, paper, 0.4), onAccent: ink, wash: mix(cover, page, 0.6), washInk: paper }
      : { link: mix(cover, ink, 0.82), accent: cover, onAccent: paper, wash: mix(cover, page, 0.13), washInk: mix(cover, ink, 0.45) }),
  }));
};

// ---------- 校验 ----------
const problems = [];
const themes = readdirSync(join(here, "themes"))
  .filter((f) => f.endsWith(".json"))
  .map((f) => JSON.parse(readFileSync(join(here, "themes", f), "utf8")))
  .sort((a, b) => ORDER.indexOf(a.id) - ORDER.indexOf(b.id));

const sameKeys = (where, have, want) => {
  for (const k of want) if (!(k in (have ?? {}))) problems.push(`${where}: 缺 ${k}`);
  for (const k of Object.keys(have ?? {})) if (!want.includes(k)) problems.push(`${where}: 未知字段 ${k}`);
};
const checkColors = (where, c, pairs, floor) => {
  for (const [f, b, own] of pairs) {
    const want = own ?? floor(f, b), r = contrast(c[f] ?? f, c[b] ?? b);
    if (r < want) problems.push(`${where}: ${f} 在 ${b} 上 ${r.toFixed(2)}，要求 ${want}`);
  }
  for (const [k, v] of Object.entries(c)) {
    const { c: chroma, h } = oklch(v);
    if (chroma > 0.03 && h > 265 && h < 335) problems.push(`${where}: ${k} ${v} 色相 ${h.toFixed(0)} 落在紫色区间`);
  }
};

let books = 0;
for (const t of themes) {
  if (!ORDER.includes(t.id)) problems.push(`${t.id}: 不在内置主题顺序表里`);
  sameKeys(`${t.id}/slots`, t.slots, Object.keys(SLOTS));
  for (const [slot, allowed] of Object.entries(SLOTS))
    if (!allowed.includes(t.slots[slot])) problems.push(`${t.id}: 变体位 ${slot} 的取值 ${t.slots[slot]} 不在白名单`);
  for (const [group, fields] of Object.entries(NUMBERS)) {
    sameKeys(`${t.id}/${group}`, t[group], Object.keys(fields));
    for (const [k, v] of Object.entries(t[group])) if (typeof v !== "number") problems.push(`${t.id}/${group}: ${k} 要写成数字`);
  }
  if (t.chrome.text < 13 || t.chrome.small < 13) problems.push(`${t.id}/chrome: 界面文字不能小于 13`);
  for (const [role, list] of Object.entries(t.fonts)) if (!GENERIC.has(list.at(-1))) problems.push(`${t.id}/fonts: ${role} 最后要留一个系统通用字体`);
  // 主题页的预览：裁哪个画面、从哪里裁、缩到多大
  sameKeys(`${t.id}/preview`, t.preview, ["scene", "x", "y", "zoom"]);
  if (!["shelf", "write"].includes(t.preview?.scene)) problems.push(`${t.id}/preview: scene 只能是 shelf 或 write`);
  for (const mode of MODES) {
    const c = t[mode], where = `${t.id}/${mode}`, floor = (f, b) => (t.aaa && !["mark", "sel"].includes(b) && !f.startsWith("k") ? 7 : 4.5);
    sameKeys(where, c, KEYS);
    for (const [k, v] of Object.entries(c)) if (!isHex(v)) problems.push(`${where}: ${k} 格式不对`);
    if (shades(t, mode)?.length !== 6 || !shades(t, mode).every(isHex)) { problems.push(`${where}: 封面要有六个颜色`); continue; }
    const pairs = [...TEXT, ...(t.slots.need === "pen" ? PEN : []), ...GRAPHIC.map((p) => [...p, 3]), spine(c)];
    checkColors(where, c, pairs, floor);
    shades(t, mode).forEach((k, i) => checkColors(`${where}/第 ${i + 1} 本`, { 封面: k }, COVER_TEXT[t.slots.cover](k, c), floor));
    if (t.slots.tint === "book") bookColors(t, mode).forEach((own, i) => { books++; checkColors(`${where}/打开第 ${i + 1} 本`, { ...c, ...own }, pairs, floor); });
  }
}
if (problems.length) {
  console.error(problems.join("\n"));
  console.error(`\n${problems.length} 处不合格，未生成文件`);
  process.exit(1);
}

// ---------- 写文件 ----------
const stack = (list) => list.map((f) => (GENERIC.has(f) || f.startsWith("-") || f === "ui-monospace" ? f : `"${f}"`)).join(",");
const vars = (c) => Object.entries(c).map(([k, v]) => `--${k}:${v.toLowerCase()};`).join("");
let css = "/* 由 design/build-themes.mjs 生成，不要手改 */\n";
for (const t of themes) {
  css += `[data-skin="${t.id}"]{`
    + Object.entries(t.fonts).map(([role, list]) => `--f-${role}:${stack(list)};`).join("")
    + Object.entries(NUMBERS).flatMap(([group, fields]) => Object.entries(fields).map(([k, [name, unit]]) => `--${name}:${t[group][k]}${unit};`)).join("") + "}\n";
  for (const mode of MODES) {
    css += `[data-skin="${t.id}"][data-mode="${mode}"]{color-scheme:${mode};${vars(t[mode])}}\n`;
    if (t.slots.tint === "book") bookColors(t, mode).forEach((own, i) => { css += `[data-skin="${t.id}"][data-mode="${mode}"][data-book="${i}"]{${vars(own)}}\n`; });
  }
}
writeFileSync(join(here, "prototype", "themes.css"), css);

const seen = ({ page, side, ink, coverPaper, coverInk }) => ({ page, side, ink, coverPaper, coverInk });
const list = themes.map(({ id, name, slots, covers, coversDark, preview, light, dark }) => ({ id, name, slots, preview, covers: { light: covers, dark: coversDark }, light: seen(light), dark: seen(dark) }));
writeFileSync(join(here, "prototype", "themes.js"), `// 由 design/build-themes.mjs 生成，不要手改\nwindow.THEMES=${JSON.stringify(list)};\n`);
console.log(`${themes.length} 套主题、${themes.length * 2} 份配色、每份 ${TEXT.length + GRAPHIC.length + 1} 组对比度全部合格；封面 ${themes.length * 12} 张，跟着文集走的配色 ${books} 份`);
