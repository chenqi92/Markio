using System.Text.RegularExpressions;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Design;

public partial class MotionGateTests
{
    [GeneratedRegex(@"(?<!\bMotion)\.ChangeView\s*\(", RegexOptions.Singleline)]
    private static partial Regex DirectChangeView();

    [Fact]
    public void 全部界面动画与平滑滚动都经过唯一开关Motion()
    {
        var appDir = Path.Combine(Skins.Root, "windows", "App");
        var files = Directory.GetFiles(appDir, "*.cs", SearchOption.AllDirectories)
            .Where(it => !it.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                      && !it.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Order()
            .ToList();
        Assert.Contains(files, it => Path.GetFileName(it) == "Motion.cs");

        var violations = new List<string>();
        foreach (var file in files)
        {
            if (Path.GetFileName(file) == "Motion.cs") continue;
            var name = Path.GetRelativePath(appDir, file);
            var text = StripComments(File.ReadAllText(file));
            if (text.Contains("AnimationsEnabled", StringComparison.Ordinal)) violations.Add($"{name}: 直接读取 AnimationsEnabled");
            if (Regex.IsMatch(text, @"\b(Storyboard|DoubleAnimation|ColorAnimation|ObjectAnimationUsingKeyFrames)\b")) violations.Add($"{name}: 绕过 Motion 直接使用 Storyboard/Animation");
            if (text.Contains("VisualTransition", StringComparison.Ordinal) && Path.GetFileName(file) != "Flat.cs") violations.Add($"{name}: 绕过 Motion 直接使用 VisualTransition");
            if (Path.GetFileName(file) == "Flat.cs" && !text.Contains("Motion.IsReduced", StringComparison.Ordinal)) violations.Add($"{name}: VisualTransition 未受 Motion.IsReduced 控制");
            foreach (Match match in DirectChangeView().Matches(text))
            {
                var argSlice = ExtractCallArguments(text, match.Index + match.Length);
                var args = SplitTopLevelArgs(argSlice);
                if (args.Count < 4 || args[3].Trim() != "true") violations.Add($"{name}: 存在未经过 Motion 的平滑滚动 ChangeView({argSlice.Trim()})");
            }
        }
        Assert.Empty(violations);
    }

    private static string StripComments(string source) =>
        Regex.Replace(source, @"//.*?$|/\*.*?\*/", "", RegexOptions.Multiline | RegexOptions.Singleline);

    private static string ExtractCallArguments(string text, int openParenAfterIndex)
    {
        var depth = 1;
        for (var i = openParenAfterIndex; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return text[openParenAfterIndex..i];
        }
        return text[openParenAfterIndex..];
    }

    private static List<string> SplitTopLevelArgs(string raw)
    {
        var list = new List<string>();
        var (depth, start) = (0, 0);
        for (var i = 0; i < raw.Length; i++)
        {
            switch (raw[i])
            {
                case '(' or '[' or '{': depth++; break;
                case ')' or ']' or '}': depth--; break;
                case ',' when depth == 0:
                    list.Add(raw[start..i]);
                    start = i + 1;
                    break;
            }
        }
        if (start <= raw.Length) list.Add(raw[start..]);
        return list;
    }
}
