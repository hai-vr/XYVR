using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace XYVR.Core;

/// A label that the user puts on individuals.
public record ImmutableTag
{
    public required string guid { get; init; }
    public required string name { get; init; }
    /// As #rrggbb, or null when the tag has no color.
    public string? color { get; init; }
}

public enum TagProblem
{
    None,
    EmptyName,
    /// Another tag has this name. Names which only differ by their case are the same name.
    NameTaken,
    BadColor,
    NotFound
}

public record TagResult(TagProblem problem, ImmutableTag? tag = null);

public partial class TagRepository
{
    private readonly object _lock = new();
    private ImmutableArray<ImmutableTag> _tags;

    public TagRepository(IEnumerable<ImmutableTag> tags)
    {
        _tags = [..tags];
    }

    /// In the order they were created.
    public ImmutableArray<ImmutableTag> Tags
    {
        get { lock (_lock) return _tags; }
    }

    public TagResult Create(string? name, string? color)
    {
        lock (_lock)
        {
            var problem = Check(null, name, color, out var cleanName, out var cleanColor);
            if (problem != TagProblem.None) return new TagResult(problem);

            var tag = new ImmutableTag { guid = XYVRGuids.ForTag(), name = cleanName, color = cleanColor };
            _tags = _tags.Add(tag);
            return new TagResult(TagProblem.None, tag);
        }
    }

    public TagResult Update(string guid, string? name, string? color)
    {
        lock (_lock)
        {
            var existing = _tags.FirstOrDefault(tag => tag.guid == guid);
            if (existing == null) return new TagResult(TagProblem.NotFound);

            var problem = Check(guid, name, color, out var cleanName, out var cleanColor);
            if (problem != TagProblem.None) return new TagResult(problem);

            var updated = existing with { name = cleanName, color = cleanColor };
            _tags = _tags.Replace(existing, updated);
            return new TagResult(TagProblem.None, updated);
        }
    }

    public bool Delete(string guid)
    {
        lock (_lock)
        {
            var before = _tags.Length;
            _tags = _tags.RemoveAll(tag => tag.guid == guid);
            return _tags.Length != before;
        }
    }

    private TagProblem Check(string? ownGuid, string? name, string? color, out string cleanName, out string? cleanColor)
    {
        var checkedName = (name ?? "").Trim().Normalize();
        cleanName = checkedName;
        cleanColor = string.IsNullOrWhiteSpace(color) ? null : color.Trim().ToLowerInvariant();

        if (checkedName.Length == 0) return TagProblem.EmptyName;
        if (cleanColor != null && !HexColor().IsMatch(cleanColor)) return TagProblem.BadColor;
        if (_tags.Any(tag => tag.guid != ownGuid && string.Equals(tag.name, checkedName, StringComparison.OrdinalIgnoreCase))) return TagProblem.NameTaken;

        return TagProblem.None;
    }

    [GeneratedRegex(@"^#[0-9a-f]{6}\z")]
    private static partial Regex HexColor();
}
