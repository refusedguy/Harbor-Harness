using System.Text;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;

namespace Harbor.Ui.App.Streaming;

/// <summary>One member of a gathered-context read group: stable id + tool name.</summary>
/// <param name="Id">Tool call id shared with the member card.</param>
/// <param name="ToolName">Stable tool name (decides read vs search counting).</param>
public readonly record struct ReadGroupMember(string Id, string ToolName);

/// <summary>
///     Renderer-neutral state of one collapsed read-only context-gathering run
///     ([UX3] #263, opencode pattern): member identity/counts, expansion and the
///     transition-computed header fragment. CellForge's <c>ReadGroupBlock</c>
///     binds to this object for paint/measure and owns only member views and
///     hit-test geometry.
/// </summary>
public sealed class ReadGroupState
{
    private const char GroupGlyph = '◇';

    /// <summary>Expanded per-member row budget (mirrors the tool-card body budget).</summary>
    public const int MaxExpandedMembers = 20;

    private readonly List<ReadGroupMember> _members = new();

    // ENG10 #282: transition-computed counts fragment (" · 2 read · 1 search").
    // Membership only grows via AddMember, so the text is rebuilt there —
    // paint only slices a span over it (no per-frame StringBuilder).
    private string _countsText = string.Empty;

    /// <summary>Create an empty group with a stable id (<c>readgroup-N</c>).</summary>
    public ReadGroupState(string id)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
    }

    /// <summary>Stable group id for toggle routing.</summary>
    public string Id { get; }

    /// <summary>Member ids/tools in arrival order.</summary>
    public IReadOnlyList<ReadGroupMember> Members => _members;

    /// <summary>Collapsed group header glyph.</summary>
    public static char Glyph => GroupGlyph;

    /// <summary>True after a feed toggle/set-expanded (semantic card state).</summary>
    public bool IsExpanded { get; private set; }

    /// <summary>
    ///     Read-only context tools coalesced by this group (opencode gather set).
    ///     Read off the tool's own declared <see cref="ToolCategory.Read" /> class
    ///     rather than a hand-written list (#595); a tool with no category is not
    ///     folded in.
    /// </summary>
    public static bool IsReadOnlyTool(string toolName) =>
        ToolCategories.TryClassify(toolName, out ToolCategory category)
        && category == ToolCategory.Read;

    /// <summary>Append one member and rebuild the counts fragment.</summary>
    public void AddMember(string id, string toolName)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(toolName);
        _members.Add(new ReadGroupMember(id, toolName));
        RebuildCountsText();
    }

    /// <summary>True when the group contains the tool call id.</summary>
    public bool ContainsMember(string toolCallId)
    {
        for (int i = 0; i < _members.Count; i++)
        {
            if (string.Equals(_members[i].Id, toolCallId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Flips <see cref="IsExpanded" /> (feed Enter/click path).</summary>
    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Sets <see cref="IsExpanded" /> explicitly (host-driven focus path).</summary>
    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    /// <summary>True while the group has member rows hidden by the collapse.</summary>
    public bool HasCollapsibleContent => _members.Count > 0;

    /// <summary>
    ///     Collapsed header (<c>◇ gathered context · 2 read · 1 search</c>);
    ///     zero-count parts are omitted.
    /// </summary>
    public string HeaderText() => "◇ gathered context" + _countsText;

    /// <summary>Transition-computed counts fragment, sliced span-wise by paint.</summary>
    public string CountsText => _countsText;

    private void RebuildCountsText()
    {
        int reads = CountReads();
        int search = _members.Count - reads;
        var sb = new StringBuilder();
        if (reads > 0)
        {
            sb.Append(" · ");
            sb.Append(reads);
            sb.Append(" read");
        }

        if (search > 0)
        {
            sb.Append(" · ");
            sb.Append(search);
            sb.Append(" search");
        }

        _countsText = sb.ToString();
    }

    private int CountReads()
    {
        int reads = 0;
        for (int i = 0; i < _members.Count; i++)
        {
            if (string.Equals(_members[i].ToolName, WellKnownTools.Read, StringComparison.Ordinal))
            {
                reads++;
            }
        }

        return reads;
    }
}
