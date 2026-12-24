package com.welape.markio.drawing

import android.graphics.RectF
import com.welape.markio.design.Look
import com.welape.markio.design.Use
import java.util.Base64
import kotlin.math.roundToInt
import org.json.JSONObject

/** 图表照主题的颜色和字体来，和画它的那一页网页。别的几端用的是同一份设置。 */
object DiagramLook {
    /** 什么都不许从外面取，页面里自己写的程序也不许跑。画图的程序由应用直接交进去，不归它管。 */
    const val PAGE = "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">" +
        "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:\">" +
        "<style>html,body{margin:0;background:transparent}svg{display:block}</style></head><body></body></html>"

    /** 放进页面里、画完了告诉应用的那一头叫什么。 */
    const val HOST = "markioHost"

    /**
     * 放进页面里的两个函数：`markioDraw(编号, 原文, 白天, 夜里, 几倍)`，两种颜色各画一遍，画成 SVG，再在页面里转成 PNG，安卓自己画不了 SVG。
     *
     * `markioPiece(编号, 画好的 SVG, 左, 上, 宽, 高, 几倍)` 只取其中一块再画一遍，放大看的时候用。
     *
     * 网页是藏着的，系统不会替它刷新，等刷新的都换成马上做。
     */
    const val SCRIPT = """
(() => {
  const next = new MessageChannel(), acts = new Map();
  let count = 0;
  next.port1.onmessage = ({ data }) => {
    const act = acts.get(data);
    acts.delete(data);
    if (act) act(performance.now());
  };
  window.requestAnimationFrame = act => (acts.set(++count, act), next.port2.postMessage(count), count);
  window.cancelAnimationFrame = id => acts.delete(id);
  const shot = async (text, x, y, width, height, scale) => {
    const image = new Image(), sheet = document.createElement('canvas');
    await new Promise((done, fail) => {
      image.onload = done;
      image.onerror = () => fail(new Error('svg'));
      image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(text);
    });
    sheet.width = Math.max(1, Math.round(width * scale));
    sheet.height = Math.max(1, Math.round(height * scale));
    const pen = sheet.getContext('2d');
    pen.scale(sheet.width / width, sheet.height / height);
    pen.drawImage(image, -x, -y);
    return sheet.toDataURL('image/png').split(',')[1];
  };
  const one = async (name, source, look, fine) => {
    mermaid.initialize(look);
    document.body.replaceChildren();
    const { svg } = await mermaid.render(name, source);
    document.body.innerHTML = svg;
    const it = document.body.firstElementChild, box = it.viewBox.baseVal;
    const width = Math.ceil(box && box.width || it.getBoundingClientRect().width), height = Math.ceil(box && box.height || it.getBoundingClientRect().height);
    it.removeAttribute('style');
    it.setAttribute('width', width);
    it.setAttribute('height', height);
    const text = new XMLSerializer().serializeToString(it);
    document.body.replaceChildren();
    const scale = Math.min(fine, 4096 / Math.max(width, height, 1), Math.sqrt(6e6 / Math.max(width * height, 1)));
    return { width, height, svg: text, png: await shot(text, 0, 0, width, height, scale) };
  };
  window.markioDraw = async (id, source, look, dark, fine) => {
    try {
      const day = await one('d' + id, source, look, fine), night = await one('d' + id + 'n', source, dark, fine);
      return { id, width: day.width, height: day.height, svg: day.svg, png: day.png, svgDark: night.svg, pngDark: night.png };
    } catch (error) {
      return { id, error: String(error && error.message || error) };
    }
  };
  window.markioPiece = async (id, text, x, y, width, height, scale) => {
    try {
      return { id, png: await shot(text, x, y, width, height, scale) };
    } catch (error) {
      return { id, error: String(error && error.message || error) };
    }
  };
})();
"""

    /** 叫它画一张。原文、设置都当字交过去，不会当程序跑。 */
    fun call(id: Int, source: String, day: String, night: String, fine: Float) = "markioDraw($id, ${quoted(source)}, $day, $night, $fine).then(it => $HOST.done(JSON.stringify(it)));0"

    /** 叫它把画好的一张只取 [part] 那一块，照 [scale] 倍再画一遍。 */
    fun piece(id: Int, svg: String, part: RectF, scale: Float) =
        "markioPiece($id, ${quoted(svg)}, ${part.left}, ${part.top}, ${part.width()}, ${part.height()}, $scale).then(it => $HOST.done(JSON.stringify(it)));0"

    private fun quoted(source: String) = JSONObject.quote(source).replace("\u2028", "\\u2028").replace("\u2029", "\\u2029")

    /** 它回来的话说的是第几张，画成了什么。写得不对的是空的。 */
    fun read(answer: String): Pair<Int, DiagramDrawing?> {
        val data = JSONObject(answer)
        val id = data.getInt("id")
        if (data.has("error")) return id to null
        fun file(key: String) = Base64.getDecoder().decode(data.getString(key))
        return id to DiagramDrawing(data.getDouble("width").toFloat(), data.getDouble("height").toFloat(), data.getString("svg"), data.getString("svgDark"), file("png"), file("pngDark"))
    }

    /** 重画的那一块。没画成的是空的。 */
    fun readPiece(answer: String): ByteArray? = JSONObject(answer).optString("png").ifEmpty { null }?.let(Base64.getDecoder()::decode)

    fun of(look: Look, size: Float): String {
        val tones = DiagramTones(look)
        fun hex(use: Use) = Tone(look.argb(use)).hex
        fun px(share: Float) = "${(size * share).roundToInt()}px"
        val fonts = (look.skin.fonts.ui.map { if (it.startsWith('-') || it in GENERIC) it else "\"$it\"" } + "sans-serif").distinct().joinToString(", ")
        val theme = JSONObject().put("darkMode", look.isDark).put("background", hex(Use.Page)).put("fontFamily", fonts).put("fontSize", px(0.88f))
        for ((use, names) in USES) for (name in names.split(' ')) theme.put(name, hex(use))
        for (name in listOf("taskTextColor", "taskTextLightColor", "pieSectionTextColor")) theme.put(name, tones.common.hex)
        for (name in listOf("taskBkgColor", "taskBorderColor")) theme.put(name, tones.blocks[0].hex)
        // 做着的、做完的，它写的都是正文的颜色。
        val (active, done) = tones.stages(Tone(look.argb(Use.Line)))
        theme.put("activeTaskBkgColor", active.hex).put("activeTaskBorderColor", tones.blocks[1 % tones.blocks.size].hex).put("doneTaskBkgColor", done.hex)
            .put("critBkgColor", tones.block(Tone(look.argb(Use.Bad)), tones.common).hex)
            .put("pieOpacity", "1").put("pieTitleTextSize", px(1f)).put("pieSectionTextSize", px(0.85f)).put("pieLegendTextSize", px(0.85f))
        for (index in 0 until 12) {
            val (block, text) = tones.pair(index)
            theme.put("pie${index + 1}", tones.blocks[index % tones.blocks.size].hex).put("cScale$index", block.hex).put("cScaleLabel$index", text.hex)
            if (index < 8) theme.put("git$index", block.hex).put("gitBranchLabel$index", text.hex).put("fillType$index", tones.inked(tones.covers[index % tones.covers.size]).hex)
        }
        val chart = JSONObject().put("plotColorPalette", tones.covers.distinct().joinToString(",") { it.hex })
        for ((use, names) in CHART) for (name in names.split(' ')) chart.put(name, hex(use))
        theme.put("xyChart", chart)
        val whole = JSONObject().put("startOnLoad", false).put("securityLevel", "strict").put("suppressErrorRendering", true).put("theme", "base").put("themeVariables", theme).put("fontFamily", fonts).put("htmlLabels", false)
            // 时间线上的轴和虚线，它用的是块里那种字的颜色，画在纸上就看不见了；下面那一排还会自己调亮，字就看不清了。
            .put("themeCSS", ".lineWrapper line{stroke:${hex(Use.Ink2)}}.eventWrapper{filter:none}")
        for (kind in listOf("flowchart", "class", "state")) whole.put(kind, JSONObject().put("htmlLabels", false).put("useMaxWidth", false))
        for (kind in listOf("sequence", "gantt", "er", "pie", "mindmap", "timeline", "journey", "gitGraph")) whole.put(kind, JSONObject().put("useMaxWidth", false))
        whole.getJSONObject("gantt").put("useWidth", 720)
        return whole.toString()
    }

    private val GENERIC = setOf("sans-serif", "serif", "monospace", "system-ui")

    /** 它的哪几种颜色，用我们的哪一个。 */
    private val USES = listOf(
        Use.Sunk to "primaryColor mainBkg actorBkg labelBoxBkgColor sectionBkgColor sectionBkgColor2",
        Use.Ink to "primaryTextColor tertiaryTextColor nodeTextColor textColor titleColor labelTextColor actorTextColor signalTextColor loopTextColor taskTextOutsideColor taskTextDarkColor pieTitleTextColor pieLegendTextColor",
        Use.Ink2 to "lineColor signalColor",
        Use.Edge to "primaryBorderColor secondaryBorderColor nodeBorder clusterBorder noteBorderColor actorBorder actorLineColor labelBoxBorderColor activationBorderColor doneTaskBorderColor",
        Use.Wash to "secondaryColor noteBkgColor activationBkgColor",
        Use.WashInk to "secondaryTextColor noteTextColor",
        Use.Page to "tertiaryColor clusterBkg edgeLabelBackground altSectionBkgColor pieStrokeColor pieOuterStrokeColor",
        Use.Line to "tertiaryBorderColor gridColor", Use.Need to "todayLineColor", Use.Bad to "critBorderColor",
    )
    private val CHART = listOf(Use.Page to "backgroundColor", Use.Ink to "titleColor xAxisTitleColor yAxisTitleColor", Use.Ink2 to "xAxisLabelColor yAxisLabelColor", Use.Edge to "xAxisLineColor yAxisLineColor xAxisTickColor yAxisTickColor")
}
