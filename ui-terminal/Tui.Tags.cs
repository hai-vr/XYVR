using Newtonsoft.Json;
using XYVR.Core;

namespace XYVR.UI.Terminal;

/// Tags of individuals: the color they give to names, and the menus to manage them.
internal sealed partial class Tui
{
    /// The color of the first of the tags of this individual which has one.
    private Color? TagColor(Individual? individual) => individual?.tags
        .Select(guid => _book.GetTag(guid)?.color)
        .Where(color => color != null)
        .Select(color => (Color?)XYVR.UI.Terminal.Palette.FromHex(color!))
        .FirstOrDefault();

    private Color NameColor(Individual individual, Color otherwise) => TagColor(individual) ?? otherwise;

    private void OpenTagsOfSelection()
    {
        if (SelectedIndividual() is { } individual) OpenTags(individual.guid);
        else Notify("Select a person first.");
    }

    /// The tags of this individual, in their order.
    private List<ImmutableTag> TagsOf(string individualGuid) => _book.Get(individualGuid)?.tags
        .Select(_book.GetTag)
        .OfType<ImmutableTag>()
        .ToList() ?? [];

    private void OpenTags(string individualGuid)
    {
        if (_book.Get(individualGuid) is not { } individual) return;

        var assigned = TagsOf(individualGuid);
        var items = assigned
            .Select((tag, index) => new MenuItem($"{index + 1}. {Name(tag.name)}  {tag.color ?? "no color"}…", () => Done(() => OpenTag(individualGuid, tag.guid))))
            .ToList();
        items.AddRange(_book.Tags
            .Where(tag => assigned.All(it => it.guid != tag.guid))
            .Select(tag => new MenuItem($"Add {Name(tag.name)}", () => SetTags(individualGuid, [..assigned.Select(it => it.guid), tag.guid]))));
        items.Add(new MenuItem("Create a new tag…", () => CreateTag(individualGuid)));

        Choose($"Tags of {Name(individual.displayName)}", items);
    }

    private void OpenTag(string individualGuid, string tagGuid)
    {
        var assigned = TagsOf(individualGuid).Select(it => it.guid).ToList();
        var index = assigned.IndexOf(tagGuid);
        if (index < 0 || _book.GetTag(tagGuid) is not { } tag) return;

        var items = new List<MenuItem>();
        if (index > 0) items.Add(new MenuItem("Move up", () => Move(-1)));
        if (index < assigned.Count - 1) items.Add(new MenuItem("Move down", () => Move(1)));
        items.Add(new MenuItem("Remove from this person", () => SetTags(individualGuid, assigned.Where(it => it != tagGuid).ToList())));
        items.Add(new MenuItem("Rename for everyone…", async () =>
        {
            var name = await Ask($"New name of the tag {Name(tag.name)}");
            if (name != null) Report(await Task.Run(() => _app.AppBff.UpdateTag(tagGuid, name, tag.color ?? "")));
            OpenTags(individualGuid);
        }));
        items.Add(new MenuItem("Change the color…", async () =>
        {
            var color = await Ask($"Color of the tag {Name(tag.name)}", hint: "As #rrggbb, such as #ff8800. Leave empty for no color.");
            if (color != null) Report(await Task.Run(() => _app.AppBff.UpdateTag(tagGuid, tag.name, color)));
            OpenTags(individualGuid);
        }));
        items.Add(new MenuItem("Delete for everyone…", () => Done(() => Confirm($"Delete the tag {Name(tag.name)} from everyone?", "Yes, delete it", async () =>
        {
            await Task.Run(() => _app.AppBff.DeleteTag(tagGuid));
            OpenTags(individualGuid);
        }))));

        Choose($"Tag {Name(tag.name)}", items);
        return;

        Task Move(int by)
        {
            (assigned[index], assigned[index + by]) = (assigned[index + by], assigned[index]);
            return SetTags(individualGuid, assigned);
        }
    }

    private async Task SetTags(string individualGuid, List<string> tagGuids)
    {
        await Task.Run(() => _app.AppBff.SetIndividualTags(individualGuid, JsonConvert.SerializeObject(tagGuids)));
        // The backend has sent the new state by now, but it is applied after what is already queued.
        Post(() => OpenTags(individualGuid));
    }

    private async Task CreateTag(string individualGuid)
    {
        var name = await Ask("Name of the new tag");
        if (string.IsNullOrWhiteSpace(name)) return;

        var result = Report(await Task.Run(() => _app.AppBff.CreateTag(name, "")));
        if (result.tag != null) Post(() => _ = SetTags(individualGuid, [..TagsOf(individualGuid).Select(it => it.guid), result.tag.guid]));
    }

    private TagResult Report(string json)
    {
        var result = Parse<TagResult>(json);
        if (result.problem != TagProblem.None)
        {
            Notify(result.problem switch
            {
                TagProblem.EmptyName => "A tag needs a name.",
                TagProblem.NameTaken => "Another tag already has this name.",
                TagProblem.BadColor => "Not a color. Use #rrggbb, or leave empty for none.",
                _ => "This tag no longer exists."
            });
        }

        return result;
    }
}
