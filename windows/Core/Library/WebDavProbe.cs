namespace Markio;

/// <summary>实测服务器会什么。光看它拒绝不拒绝不够：有的见了条件就一律拒绝，对的也要放行才算会。</summary>
internal sealed partial class WebDav
{
    public async Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel)
    {
        await Enter("", cancel);
        if (!isWriting) return new RemoteTraits();
        return await Answers.Agreed(traits => traits is { GuardsWrites: true, GuardsRemoval: true, GuardsMove: true, TellsTag: true }, async () =>
        {
            var trial = new Trial(this, Draft + Guid.NewGuid().ToString("N"), cancel);
            try
            {
                return await trial.Run();
            }
            finally
            {
                await trial.Clean();
            }
        });
    }

    private sealed class Trial(WebDav dav, string name, CancellationToken cancel)
    {
        private const string Wrong = "\"markio-0\"";
        private static readonly byte[] One = "1"u8.ToArray(), Two = "22"u8.ToArray();
        private readonly string a = name + "-a", b = name + "-b", c = name + "-c";

        public async Task<RemoteTraits> Run()
        {
            var first = await Ask("PUT", a, HttpAsk.Table(), One);
            if (!first.IsDone) throw Trouble.Of(first.Refusal("试着写一个文件"), "试着写一个文件");
            if (!await Holds(a, One) || await dav.Look(a, cancel) is not { } seen) throw Answers.Unreadable();
            var (tells, writes, removal) = (false, false, false);
            if (seen.Condition is { } tag)
            {
                tells = first.Header("ETag") == tag;
                writes = await GuardsWrites(tag);
                removal = await GuardsRemoval();
            }
            var canMove = await CanMove();
            var newMove = canMove && await GuardsNewMove();
            var move = newMove && await GuardsMove();
            return new RemoteTraits
            {
                TellsTag = tells, GuardsWrites = writes, GuardsRemoval = removal, CanMove = canMove, GuardsNewMove = newMove, GuardsMove = move,
                MayTear = !canMove || writes && !(move && newMove),
            };
        }

        public async Task Clean()
        {
            foreach (var left in (string[])[a, b, c]) await dav.Drop(left, cancel);
        }

        private Task<HttpReply> Ask(string method, string path, Dictionary<string, string> headers, byte[]? body = null) =>
            Answers.Settled(() => dav.Send(method, dav.Url(path), headers, body, cancel), cancel);

        private async Task<bool> Holds(string path, byte[] data) => (await Ask("GET", path, HttpAsk.Table())).Holds(data, One, Two);

        private Task<HttpReply> Write(byte[] data, string path, params ReadOnlySpan<(string, string)> condition) => Ask("PUT", path, HttpAsk.Table(condition), data);

        private async Task<Answer> Move(string from, string to, bool isOver = false, string? tag = null)
        {
            var headers = HttpAsk.Table(("Destination", dav.Url(to).AbsoluteUri), ("Overwrite", isOver ? "T" : "F"));
            if (tag is not null) headers["If"] = $"<{dav.Url(to).AbsoluteUri}> ([{tag}])";
            var reply = await Ask("MOVE", from, headers);
            return reply.Status == 207 ? Answer.Unclear : reply.Answer();
        }

        private async Task<bool> GuardsWrites(string tag) =>
            await Write(Two, a, ("If-Match", Wrong)).Is(Answer.Refused) && await Write(Two, a, ("If-None-Match", "*")).Is(Answer.Refused) && await Holds(a, One)
            && await Write(Two, a, ("If-Match", tag)).Is(Answer.Done) && await Holds(a, Two);

        private async Task<bool> GuardsRemoval()
        {
            if (!await Write(One, c).Is(Answer.Done) || (await dav.Look(c, cancel))?.Condition is not { } tag) return false;
            if (!await Ask("DELETE", c, HttpAsk.Table(("If-Match", Wrong))).Is(Answer.Refused) || !await Holds(c, One)) return false;
            return await Ask("DELETE", c, HttpAsk.Table(("If-Match", tag))).Is(Answer.Done);
        }

        private async Task<bool> CanMove() => await Write(One, a).Is(Answer.Done) && await Move(a, b) == Answer.Done && await Holds(b, One);

        private async Task<bool> GuardsNewMove() =>
            await Write(Two, c).Is(Answer.Done) && await Move(c, b) == Answer.Refused && await Holds(b, One) && await Holds(c, Two);

        private async Task<bool> GuardsMove() =>
            (await dav.Look(b, cancel))?.Condition is { } tag && await Move(c, b, isOver: true, Wrong) == Answer.Refused && await Holds(b, One)
            && await Move(c, b, isOver: true, tag) == Answer.Done && await Holds(b, Two);
    }
}
