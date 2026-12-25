using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

/// <summary><c>scenes.json</c>：一台设备接上假的对面，一步一步地来，看最后两边各剩什么。</summary>
public class SceneTests : CloudBench
{
    private static JsonObject File { get; } = (JsonObject)JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(SyncCaseTests.Folder, "cases/scenes.json")))!;

    private static IEnumerable<JsonObject> Scenes => SyncCaseTests.Each(File["scenes"], "name", "on", "steps", "out");

    private static readonly string[] Kinds = ["onedrive", "onedrive-work", "dropbox"];

    public static TheoryData<string, string> All
    {
        get
        {
            var all = new TheoryData<string, string>();
            foreach (var one in Scenes) foreach (var kind in one["on"]!.AsArray()) all.Add(one["name"]!.GetValue<string>(), kind!.GetValue<string>());
            return all;
        }
    }

    /// <summary>没有假的对面时也要看得懂：不认识的字段、没有的动作都算错。</summary>
    internal static void Check(JsonObject file)
    {
        SyncCaseTests.Known(file, "about", "scenes");
        foreach (var one in SyncCaseTests.Each(file["scenes"], "name", "on", "steps", "out"))
        {
            Assert.All(one["on"]!.AsArray(), kind => Assert.Contains(kind!.GetValue<string>(), Kinds));
            foreach (var step in SyncCaseTests.Each(one["steps"], "write", "remove", "move", "there", "lag", "bump", "sync", "stuck", "reads", "here"))
            {
                Assert.Single(step);
                if (step["there"] is not { } there) continue;
                Assert.Single(SyncCaseTests.Known(there, "write", "remove", "move", "folder", "package", "here"));
                if (there["folder"] is { } folder) Assert.Single(SyncCaseTests.Known(folder, "remove", "move"));
            }
        }
    }

    private static Dictionary<string, string> Table(JsonNode node) => node.AsObject().ToDictionary(one => one.Key, one => one.Value!.GetValue<string>(), Paths.It);

    [GitTheory, MemberData(nameof(All))]
    public async Task 一步一步走(string name, string kind)
    {
        var scene = Scenes.Single(one => one["name"]!.GetValue<string>() == name);
        var server = Own(new FakeCloud(isOne: kind != "dropbox", isWork: kind == "onedrive-work", isMute: kind == "onedrive-work", isBusy: kind == "dropbox", more: "page=2"));
        // 平常一次几件，这里也一次几件：一件一件来的话，看不出有没有排着队写。
        var device = Device(server, width: 4);
        foreach (var step in scene["steps"]!.AsArray())
        {
            var (what, about) = (step!.AsObject().Single().Key, step.AsObject().Single().Value!);
            switch (what)
            {
                case "write": foreach (var (path, text) in Table(about)) device.Put(path, text); break;
                case "remove": foreach (var path in about.AsArray()) System.IO.File.Delete(device.Disk.File(path!.GetValue<string>())); break;
                case "move": Move(device, about[0]!.GetValue<string>(), about[1]!.GetValue<string>()); break;
                case "there": There(about.AsObject().Single()); break;
                case "lag": server.Lag(about.GetValue<int>()); break;
                case "bump": server.Bump(); break;
                case "sync":
                    server.ForgetRequests();
                    await Fine(device);
                    break;
                case "stuck":
                    // 说好这几篇过不去：说得出来，整处不停，别的照常。
                    var report = await device.Sync();
                    Assert.Null(report.Stopped);
                    Assert.Equal(about.AsArray().Select(path => path!.GetValue<string>()).Order(StringComparer.Ordinal), report.Troubles.Keys.Order(StringComparer.Ordinal));
                    break;
                case "reads": Assert.Equal(about.GetValue<int>(), Count(server, FakeCloud.IsRead)); break;
                case "here": Handy.Same(Table(about), device.Disk.All()); break;
            }
        }
        Handy.Same(Table(scene["out"]!), device.Disk.All());
        Same(server, device);

        void There(KeyValuePair<string, JsonNode?> one)
        {
            switch (one.Key)
            {
                case "write": foreach (var (path, text) in Table(one.Value!)) server.Put(text, path); break;
                case "remove": foreach (var path in one.Value!.AsArray()) server.Delete(path!.GetValue<string>()); break;
                case "move": server.Move(one.Value![0]!.GetValue<string>(), one.Value[1]!.GetValue<string>()); break;
                case "package": server.MakeBook(one.Value!.GetValue<string>()); break;
                case "here": Handy.Same(Table(one.Value!), server.All); break;
                default:
                    if (one.Value!["remove"] is { } folder) server.Delete(folder.GetValue<string>());
                    else server.Move(one.Value["move"]![0]!.GetValue<string>(), one.Value["move"]![1]!.GetValue<string>());
                    break;
            }
        }
    }
}
