namespace Markio;

/// <summary>最底下一条左边那一句：存得怎么样、同步得怎么样。</summary>
/// <param name="Mend">点了去修的来源。</param>
public sealed record StatusLine(string Words, StatusLine.Tone Mood = StatusLine.Tone.Calm, Place? Mend = null)
{
    public enum Tone { Calm, Need, Bad }

    /// <summary>正看着的这一篇在哪个来源里，就说哪个的；停在书架上就说全部的。没什么可说的是空的。</summary>
    public static StatusLine? Of(AppModel model)
    {
        var editor = model.EditorOf(model.Doc);
        if (editor?.Trouble is { } trouble) return new StatusLine($"没存进去：{trouble.Message}", Tone.Bad);
        var places = model.Doc is { } id && model.Known(id) is { } card ? [.. model.Places.Where(place => place.Id == card.Place)] : model.Places;
        var all = places.Select(place => (Place: place, Status: model.Status.GetValueOrDefault(place.Id))).Where(one => one.Status is not null).ToList();
        if (all.Select(one => one.Status!.Progress).FirstOrDefault(work => work is not null) is { } progress) return new StatusLine($"正在同步 {progress.Done} / {progress.All}");
        if (all.Exists(one => one.Status!.IsSyncing)) return new StatusLine("正在同步");
        if (all.Find(one => one.Status!.Trouble is not null) is { Place: { } broken }) return new StatusLine(model.Complaint(broken), Tone.Need, broken);
        if (editor is { IsSaved: false }) return new StatusLine("还没存");
        if (all.Exists(one => one.Place.Origin is Origin.WebDav or Origin.S3 or Origin.Git && one.Status!.LastSynced is not null)) return new StatusLine("已同步");
        return editor is null ? null : new StatusLine("已存好");
    }
}
