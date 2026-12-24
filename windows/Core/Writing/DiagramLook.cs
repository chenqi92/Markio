using System.Text.Json;
using System.Text.Json.Nodes;
using Markio.Design;

namespace Markio.Writing;

/// <summary>图表照主题的颜色和字体来，和画它的那一页网页。别的几端用的是同一份设置。</summary>
public static class DiagramLook
{
    /// <summary>那一页在哪里：不存在的一个网址，要什么都由应用自己给，别的一概不给。</summary>
    public const string Home = "https://diagrams.invalid/";

    /// <summary>画图的程序，和页面放在一起。</summary>
    public const string Program = "mermaid.min.js";

    /// <summary>什么都不许从外面取。</summary>
    public const string Rule = "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; img-src data:";

    public const string Page = $$"""
        <!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="{{Rule}}">
        <style>html,body{margin:0;background:transparent}svg{display:block}</style>
        <script src="{{Program}}"></script></head><body></body></html>
        """;

    /// <summary>
    /// 放进页面里的一个函数：<c>markioDraw(编号, 原文, 白天, 夜里)</c>，两种颜色各画一遍，画成 SVG，再在页面里转成 PNG。
    /// 窗口是藏着的，系统不会替它刷新，等刷新的都换成马上做。
    /// </summary>
    public const string Script = """
        (() => {
          const next = new MessageChannel(), acts = new Map();
          let count = 0;
          next.port1.onmessage = ({ data }) => {
            const act = acts.get(data);
            acts.delete(data);
            act?.(performance.now());
          };
          window.requestAnimationFrame = act => (acts.set(++count, act), next.port2.postMessage(count), count);
          window.cancelAnimationFrame = id => acts.delete(id);
          const one = async (name, source, look) => {
            mermaid.initialize(look);
            document.body.replaceChildren();
            const { svg } = await mermaid.render(name, source);
            document.body.innerHTML = svg;
            const it = document.body.firstElementChild, box = it.viewBox.baseVal;
            const width = Math.ceil(box && box.width || it.getBoundingClientRect().width), height = Math.ceil(box && box.height || it.getBoundingClientRect().height);
            it.removeAttribute('style');
            it.setAttribute('width', width);
            it.setAttribute('height', height);
            const text = new XMLSerializer().serializeToString(it), image = new Image();
            await new Promise((done, fail) => {
              image.onload = done;
              image.onerror = () => fail(new Error('svg'));
              image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(text);
            });
            const scale = Math.min(2, 6000 / Math.max(width, height, 1)), sheet = document.createElement('canvas');
            [sheet.width, sheet.height] = [Math.max(1, Math.round(width * scale)), Math.max(1, Math.round(height * scale))];
            sheet.getContext('2d').drawImage(image, 0, 0, sheet.width, sheet.height);
            document.body.replaceChildren();
            return { width, height, svg: text, png: sheet.toDataURL('image/png').split(',')[1] };
          };
          window.markioDraw = async (id, source, look, dark) => {
            try {
              const day = await one('d' + id, source, look), night = await one('d' + id + 'n', source, dark);
              return { id, width: day.width, height: day.height, svg: day.svg, png: day.png, svgDark: night.svg, pngDark: night.png };
            } catch (error) {
              return { id, error: String(error && error.message || error) };
            }
          };
        })();
        """;

    /// <summary>叫它画一张。原文、设置都当字交过去，不会当程序跑。</summary>
    public static string Call(int id, string source, string look, string lookDark) => $"markioDraw({id}, {JsonSerializer.Serialize(source)}, {look}, {lookDark})";

    /// <summary>它回来的话。写得不对的是空的；说的不是这一张的，编号对不上。</summary>
    public static (int Id, DiagramDrawing? Drawing) Read(string answer)
    {
        using var data = JsonDocument.Parse(answer);
        var it = data.RootElement;
        var id = it.GetProperty("id").GetInt32();
        if (it.TryGetProperty("error", out _)) return (id, null);
        string Text(string key) => it.GetProperty(key).GetString()!;
        return (id, new DiagramDrawing(it.GetProperty("width").GetDouble(), it.GetProperty("height").GetDouble(), Text("svg"), Text("svgDark"), Convert.FromBase64String(Text("png")), Convert.FromBase64String(Text("pngDark"))));
    }

    public static string Of(Skin skin, double size, bool isDark)
    {
        string Hex(Use use) => Text(skin.Color(use, isDark));
        static string Text(Tone tone) => $"#{tone.R:x2}{tone.G:x2}{tone.B:x2}";
        // 写在颜色块上的字：纸和墨里挑看得清的那一个。
        Tone[] inks = [skin.Color(Use.Page, isDark), skin.Color(Use.Ink, isDark)];
        const double clear = 4.5;
        // 不深不浅的颜色，纸和墨都看不太清，就离字远一点。
        (Tone Block, Tone Ink) Block(int at)
        {
            var cover = skin.Cover(at, isDark);
            var ink = inks.MaxBy(one => one.Contrast(cover));
            var (far, block) = (inks[ink == inks[0] ? 1 : 0], cover);
            for (var share = 0.05; ink.Contrast(block) < clear && share < 1; share += 0.05) block = cover.Mixed(far, share);
            return (block, ink);
        }
        string On(int at) => Text(Block(at).Ink);
        // 饼图、甘特图里几块共用一种字的颜色：挑合得来的颜色多的那种字，合不来的颜色不用。
        var ink = inks.MaxBy(one => Enumerable.Range(0, 12).Count(at => one.Contrast(skin.Cover(at, isDark)) >= clear));
        var own = Enumerable.Range(0, 12).Select(at => skin.Cover(at, isDark)).Where(it => ink.Contrast(it) >= clear).Distinct().ToList();
        // 颜色少的主题，几块要分得开，再添几种淡一点的。
        var fits = own.Concat(own.Count < 4 ? own.SelectMany(it => (Tone[])[it.Mixed(ink, 0.2), it.Mixed(ink, 0.35)]).Where(it => ink.Contrast(it) >= clear) : []).Select(Text).Distinct().ToList();
        string Px(double share) => $"{(int)Math.Round(size * share)}px";
        var covers = Enumerable.Range(0, 12).Select(at => Text(Block(at).Block)).ToList();
        var fonts = string.Join(", ", skin.Fonts(Voice.Ui).Select(it => it.StartsWith('-') || it is "sans-serif" or "serif" or "monospace" ? it : $"\"{it}\"").Append("sans-serif").Distinct());
        var theme = new JsonObject
        {
            ["darkMode"] = isDark, ["background"] = Hex(Use.Page), ["fontFamily"] = fonts, ["fontSize"] = Px(0.88),
            ["taskBkgColor"] = fits[0], ["taskBorderColor"] = fits[0], ["activeTaskBkgColor"] = fits[1 % fits.Count], ["activeTaskBorderColor"] = fits[1 % fits.Count],
            ["pieOpacity"] = "1", ["pieTitleTextSize"] = Px(1), ["pieSectionTextSize"] = Px(0.85), ["pieLegendTextSize"] = Px(0.85),
            ["xyChart"] = new JsonObject
            {
                ["backgroundColor"] = Hex(Use.Page), ["titleColor"] = Hex(Use.Ink), ["xAxisLabelColor"] = Hex(Use.Ink2), ["yAxisLabelColor"] = Hex(Use.Ink2), ["xAxisTitleColor"] = Hex(Use.Ink), ["yAxisTitleColor"] = Hex(Use.Ink),
                ["xAxisLineColor"] = Hex(Use.Edge), ["yAxisLineColor"] = Hex(Use.Edge), ["xAxisTickColor"] = Hex(Use.Edge), ["yAxisTickColor"] = Hex(Use.Edge), ["plotColorPalette"] = string.Join(',', covers.Distinct()),
            },
        };
        foreach (var name in (string[])["taskTextColor", "taskTextLightColor", "pieSectionTextColor"]) theme[name] = Text(ink);
        foreach (var (use, names) in uses) foreach (var name in names.Split(' ')) theme[name] = Hex(use);
        for (var at = 0; at < 12; at++)
        {
            (theme[$"pie{at + 1}"], theme[$"cScale{at}"], theme[$"cScaleLabel{at}"]) = (fits[at % fits.Count], covers[at], On(at));
            if (at < 8) (theme[$"git{at}"], theme[$"gitBranchLabel{at}"], theme[$"fillType{at}"]) = (covers[at], On(at), covers[at]);
        }
        var look = new JsonObject
        {
            ["startOnLoad"] = false, ["securityLevel"] = "strict", ["suppressErrorRendering"] = true, ["theme"] = "base", ["themeVariables"] = theme, ["fontFamily"] = fonts, ["htmlLabels"] = false,
            // 时间线的轴用的是块里那种字的颜色，画在纸上看不见；下面那一排还会自己调亮，字就看不清了。
            ["themeCSS"] = $".lineWrapper line{{stroke:{Hex(Use.Ink2)}}}.eventWrapper{{filter:none}}",
        };
        foreach (var kind in (string[])["flowchart", "class", "state"]) look[kind] = new JsonObject { ["htmlLabels"] = false, ["useMaxWidth"] = false };
        foreach (var kind in (string[])["sequence", "gantt", "er", "pie", "mindmap", "timeline", "journey", "gitGraph"]) look[kind] = new JsonObject { ["useMaxWidth"] = false };
        look["gantt"]!["useWidth"] = 720;
        return look.ToJsonString();
    }

    /// <summary>它的哪几种颜色，用我们的哪一个。</summary>
    private static readonly (Use Use, string Names)[] uses =
    [
        (Use.Sunk, "primaryColor mainBkg actorBkg labelBoxBkgColor sectionBkgColor sectionBkgColor2"),
        (Use.Ink, "primaryTextColor tertiaryTextColor nodeTextColor textColor titleColor labelTextColor actorTextColor signalTextColor loopTextColor taskTextOutsideColor taskTextDarkColor pieTitleTextColor pieLegendTextColor"),
        (Use.Ink2, "lineColor signalColor"),
        (Use.Edge, "primaryBorderColor secondaryBorderColor nodeBorder clusterBorder noteBorderColor actorBorder actorLineColor labelBoxBorderColor activationBorderColor doneTaskBorderColor"),
        (Use.Wash, "secondaryColor noteBkgColor activationBkgColor"),
        (Use.WashInk, "secondaryTextColor noteTextColor"),
        (Use.Page, "tertiaryColor clusterBkg edgeLabelBackground altSectionBkgColor pieStrokeColor pieOuterStrokeColor"),
        (Use.Line, "tertiaryBorderColor gridColor doneTaskBkgColor"),
        (Use.Need, "todayLineColor"), (Use.Bad, "critBkgColor critBorderColor"),
    ];
}
