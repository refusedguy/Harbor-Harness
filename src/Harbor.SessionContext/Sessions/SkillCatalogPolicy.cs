using Harbor.Abstractions.Sessions;

namespace Harbor.Application.Sessions;

/// <summary>
///     Bounds the model-facing skill catalog. Skill bodies stay lazy; only
///     name, short description and location are rendered, and the entry count
///     is capped by context window so a large skill tree cannot dominate the
///     first prompt.
/// </summary>
public static class SkillCatalogPolicy
{
    /// <summary>Catalog cap for the smallest profile, context windows up to 8k.</summary>
    public const int SmallWindowMaxEntries = 12;

    /// <summary>Catalog cap for windows up to 16k.</summary>
    public const int MediumWindowMaxEntries = 16;

    /// <summary>Catalog cap for windows up to 32k.</summary>
    public const int LargeWindowMaxEntries = 24;

    /// <summary>Catalog cap for windows above 32k.</summary>
    public const int DefaultMaxEntries = 32;

    /// <summary>Rendered description ceiling for one catalog entry.</summary>
    public const int MaxDescriptionLength = 120;

    /// <summary>Maximum number of skill entries rendered for a model window.</summary>
    public static int MaxEntriesForWindow(int contextWindow) =>
        contextWindow <= 8_192 ? SmallWindowMaxEntries
        : contextWindow <= 16_384 ? MediumWindowMaxEntries
        : contextWindow <= 32_768 ? LargeWindowMaxEntries
        : DefaultMaxEntries;

    /// <summary>
    ///     Deterministic stable ranking used by the rendered catalog. The input
    ///     is already ordinal by name for registry and workspace loads; this
    ///     method makes the order total for unsorted callers too.
    /// </summary>
    public static SkillDescriptor[] Rank(IReadOnlyList<SkillDescriptor> skills)
    {
        ArgumentNullException.ThrowIfNull(skills);
        var copy = new SkillDescriptor[skills.Count];
        for (int i = 0; i < skills.Count; i++)
        {
            copy[i] = skills[i];
        }

        Array.Sort(copy, static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return copy;
    }
}
