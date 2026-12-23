using Harbor.Abstractions.Sessions;
using Harbor.Application.Skills;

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

    /// <summary>
    ///     Rendered description ceiling for one catalog entry. Matches the
    ///     workspace loader's cap so trigger phrases survive into the prompt.
    /// </summary>
    public const int MaxDescriptionLength = 160;

    /// <summary>Maximum number of skill entries rendered for a model window.</summary>
    public static int MaxEntriesForWindow(int contextWindow) =>
        contextWindow <= 8_192 ? SmallWindowMaxEntries
        : contextWindow <= 16_384 ? MediumWindowMaxEntries
        : contextWindow <= 32_768 ? LargeWindowMaxEntries
        : DefaultMaxEntries;

    /// <summary>
    ///     Deterministic stable ranking used by the rendered catalog. Built-in
    ///     skills rank ahead of workspace skills so a small-window entry cap
    ///     cannot omit the workflows shipped with the binary; each group keeps
    ///     ordinal name order so unsorted callers render the same total order.
    /// </summary>
    public static SkillDescriptor[] Rank(IReadOnlyList<SkillDescriptor> skills)
    {
        ArgumentNullException.ThrowIfNull(skills);
        var copy = new SkillDescriptor[skills.Count];
        for (int i = 0; i < skills.Count; i++)
        {
            copy[i] = skills[i];
        }

        Array.Sort(copy, static (left, right) =>
        {
            int byGroup = BuiltinGroup(left.Name).CompareTo(BuiltinGroup(right.Name));
            return byGroup != 0 ? byGroup : string.CompareOrdinal(left.Name, right.Name);
        });
        return copy;
    }

    private static int BuiltinGroup(string name)
    {
        IReadOnlyList<BuiltinSkill> builtins = BuiltinSkills.All;
        for (int i = 0; i < builtins.Count; i++)
        {
            if (string.Equals(builtins[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }
        }

        return 1;
    }
}
