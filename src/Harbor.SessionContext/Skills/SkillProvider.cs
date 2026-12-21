using Harbor.Abstractions.Sessions;
using Harbor.Application.Sessions;

namespace Harbor.Application.Skills;

/// <summary>
///     Default <see cref="ISkillProvider" /> backed by <see cref="WorkspaceContextSource" />.
/// </summary>
/// <remarks>
///     <para>
///         THE WORKSPACE PROVIDER. It reads the two fixed roots — the
///         project-local <c>&lt;workdir&gt;/.harbor/skills</c> and the global
///         <c>~/.harbor/skills</c> — and the project root wins on a name
///         collision. That layer rule stays HERE, inside the provider that
///         owns the two roots; it is not the registry's rule. The registry's
///         rule is about providers competing with each other, and a second
///         source (a plugin's catalog, a remote service) can be added without
///         touching this file — which is the whole point of the split.
///     </para>
///     <para>
///         The provider also carries each skill's INVOCATION POLICY, read
///         from the skill file's front-matter
///         (<c>model-invocable:</c> / <c>user-invocable:</c>, plus the
///         OpenCode spelling <c>disable-model-invocation: true</c>). A skill
///         that declares none of them is invocable by both surfaces, so the
///         flags change nothing for the skills that do not ask for it. A
///         folded or literal block scalar <c>description</c> is also joined
///         here so the prompt shows its prose instead of the YAML marker.
///     </para>
/// </remarks>
public sealed class SkillProvider : ISkillProvider
{
    /// <summary>The provider's name. Unique among the registered providers.</summary>
    public const string WorkspaceProviderName = "workspace";

    /// <summary>The provider's name. Unique among the registered providers.</summary>
    public string Name => WorkspaceProviderName;

    /// <summary>
    ///     The provider's rank. The workspace roots are the product's own
    ///     source, so they outrank a source that is layered on top of them —
    ///     but the number is declared, not implied by registration order.
    /// </summary>
    public int Priority => 100;

    /// <summary>How many lines of a skill file the front-matter policy is read from.</summary>
    private const int FrontMatterScanLines = 20;

    /// <summary>Same prompt-lean description cap the workspace loader uses.</summary>
    private const int MaxDescriptionChars = 160;

    private readonly object _policyGate = new();
    private readonly Dictionary<string, (IReadOnlyList<SkillDescriptor> Source, IReadOnlyList<SkillDescriptor> Enriched)>
        _policyCache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public IReadOnlyList<SkillDescriptor> GetSkills(string workingDirectory)
    {
        // The cached snapshot is the SAME list instance until the skills roots
        // change on disk, so its identity is the cache key: the front-matter
        // read below happens once per change, not once per turn.
        IReadOnlyList<SkillDescriptor> source = WorkspaceContextSource.GetOrLoadCached(workingDirectory).Skills;

        lock (_policyGate)
        {
            if (_policyCache.TryGetValue(workingDirectory, out (IReadOnlyList<SkillDescriptor> Source, IReadOnlyList<SkillDescriptor> Enriched) hit)
                && ReferenceEquals(hit.Source, source))
            {
                return hit.Enriched;
            }

            IReadOnlyList<SkillDescriptor> enriched = ApplyDeclaredPolicy(source);
            _policyCache[workingDirectory] = (source, enriched);
            return enriched;
        }
    }

    /// <inheritdoc />
    public string? ReadSkill(string workingDirectory, string name)
    {
        foreach (SkillDescriptor skill in GetSkills(workingDirectory))
        {
            if (!string.Equals(skill.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                return File.ReadAllText(skill.FilePath);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    ///     Read each skill's declared invocation policy and block-scalar
    ///     description from its file's front-matter. A file that declares no
    ///     policy field keeps the descriptor's own flags.
    /// </summary>
    private static IReadOnlyList<SkillDescriptor> ApplyDeclaredPolicy(IReadOnlyList<SkillDescriptor> skills)
    {
        if (skills.Count == 0)
        {
            return skills;
        }

        var enriched = new SkillDescriptor[skills.Count];
        for (int i = 0; i < skills.Count; i++)
        {
            SkillDescriptor skill = skills[i];
            enriched[i] = ReadDeclaredPolicy(skill) ?? skill;
        }

        return enriched;
    }

    private static SkillDescriptor? ReadDeclaredPolicy(SkillDescriptor skill)
    {
        bool? model = null;
        bool? user = null;
        bool? disableModel = null;
        string? description = null;

        try
        {
            using var reader = new StreamReader(skill.FilePath);
            var lines = new List<string>(FrontMatterScanLines);
            while (lines.Count < FrontMatterScanLines && reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }

            if (lines.Count == 0 || lines[0].TrimEnd() != "---")
            {
                // No front-matter at all: nothing can be declared.
                return null;
            }

            for (int i = 1; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.TrimEnd() == "---")
                {
                    break;
                }

                if (FrontMatter.GetFrontMatterField(line, "model-invocable") is { } modelField)
                {
                    model = ParseBoolean(modelField);
                }

                if (FrontMatter.GetFrontMatterField(line, "user-invocable") is { } userField)
                {
                    user = ParseBoolean(userField);
                }

                if (FrontMatter.GetFrontMatterField(line, "disable-model-invocation") is { } disableField)
                {
                    disableModel = ParseBoolean(disableField);
                }

                if (description is null
                    && FrontMatter.GetFrontMatterField(line, "description") is { } descriptionField
                    && IsBlockScalarMarker(descriptionField))
                {
                    description = ReadBlockScalar(lines, ref i, folded: descriptionField[0] == '>');
                }
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        // An explicit model-invocable wins; otherwise the OpenCode-compatible
        // disable-model-invocation: true hides the skill from the model.
        if (model is null && disableModel == true)
        {
            model = false;
        }

        if (model is null && user is null && description is null)
        {
            return null;
        }

        return skill with
        {
            ModelInvocable = model ?? skill.ModelInvocable,
            UserInvocable = user ?? skill.UserInvocable,
            Description = description is { Length: > 0 } ? description : skill.Description,
        };
    }

    private static bool IsBlockScalarMarker(string value)
    {
        int start = value[0] switch
        {
            '>' or '|' => 1,
            _ => 0,
        };
        if (start == 0)
        {
            return false;
        }

        for (int i = start; i < value.Length; i++)
        {
            if (value[i] is not ('+' or '-') && !char.IsWhiteSpace(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     Join the indented continuation lines of a YAML block scalar and
    ///     advance <paramref name="index" /> past them. A line at column zero
    ///     starts the next field rather than the scalar.
    /// </summary>
    private static string ReadBlockScalar(IReadOnlyList<string> lines, ref int index, bool folded)
    {
        var parts = new List<string>();
        int i = index + 1;
        for (; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.TrimEnd() == "---")
            {
                break;
            }

            if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                break;
            }

            string text = line.Trim();
            if (text.Length > 0)
            {
                parts.Add(text);
            }
        }

        index = i - 1;
        string joined = string.Join(folded ? " " : "\n", parts);
        return joined.Length <= MaxDescriptionChars ? joined : joined[..MaxDescriptionChars];
    }

    /// <summary>
    ///     Parse a front-matter boolean. Anything that is not recognisably
    ///     true or false is ignored, so a typo leaves the default in place
    ///     rather than silently disabling a skill.
    /// </summary>
    private static bool? ParseBoolean(string value)
    {
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("1", StringComparison.Ordinal))
        {
            return true;
        }

        if (value.Equals("false", StringComparison.OrdinalIgnoreCase) || value.Equals("0", StringComparison.Ordinal))
        {
            return false;
        }

        return null;
    }
}
