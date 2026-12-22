using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public sealed class MascotQuipsPersonalityTests
{
    private static readonly MascotCandidateId[] AllCandidates =
    [
        MascotCandidateId.Portopus,
        MascotCandidateId.HarborSeal,
        MascotCandidateId.BosunCat,
        MascotCandidateId.BeaconBuoy,
        MascotCandidateId.HermitShell,
    ];

    private static ManualTimeProvider Clock() =>
        new(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));

    private static MascotQuips ForCandidate(MascotCandidateId candidate, MascotQuipMode mode, string locale) =>
        new(mode, locale, MascotPack.ForCandidate(candidate), Clock());

    private static List<string> Collect(MascotQuips quips, MascotQuipEvent evt, int count = 3, int take = 5)
    {
        var texts = new List<string>();
        for (int i = 0; i < take; i++)
        {
            bool shown = quips.Trigger(evt, count, force: true);
            if (!shown)
            {
                break;
            }

            texts.Add(quips.CurrentText);
        }

        return texts;
    }

    [Test]
    public async Task AllCandidates_FiveDistinctPhrasesPerEventPerLocale()
    {
        foreach (MascotCandidateId candidate in AllCandidates)
        {
            foreach ((MascotQuipMode mode, string locale) in new[]
                     {
                         (MascotQuipMode.RuMemes, "auto"),
                         (MascotQuipMode.En, "en"),
                     })
            {
                foreach (MascotQuipEvent evt in Enum.GetValues<MascotQuipEvent>())
                {
                    MascotQuips quips = ForCandidate(candidate, mode, locale);
                    List<string> texts = Collect(quips, evt);
                    await Assert.That(texts.Count).IsEqualTo(5)
                        .Because($"{candidate} {locale} {evt} must offer 5 phrases");
                    await Assert.That(texts.Distinct().Count()).IsEqualTo(5)
                        .Because($"{candidate} {locale} {evt} phrases must be distinct");
                    foreach (string text in texts)
                    {
                        await Assert.That(text.Length).IsLessThanOrEqualTo(140);
                        await Assert.That(text).DoesNotContain("{");
                        await Assert.That(text).DoesNotContain("}");
                    }
                }
            }
        }
    }

    [Test]
    public async Task AllCandidates_FirstPhraseVoiceIsUniquePerCandidate()
    {
        foreach ((MascotQuipMode mode, string locale) in new[]
                 {
                     (MascotQuipMode.RuMemes, "auto"),
                     (MascotQuipMode.En, "en"),
                 })
        {
            foreach (MascotQuipEvent evt in Enum.GetValues<MascotQuipEvent>())
            {
                var firsts = new HashSet<string>(StringComparer.Ordinal);
                foreach (MascotCandidateId candidate in AllCandidates)
                {
                    MascotQuips quips = ForCandidate(candidate, mode, locale);
                    List<string> texts = Collect(quips, evt, take: 1);
                    await Assert.That(texts.Count).IsEqualTo(1);
                    await Assert.That(firsts.Add(texts[0])).IsTrue()
                        .Because($"{locale} {evt} first phrase repeats across candidates at {candidate}");
                }
            }
        }
    }

    [Test]
    public async Task Pluralization_RussianFormsForSubagentCounts()
    {
        (int Count, string Expected)[] cases =
        [
            (1, "1 помощник на борту"),
            (2, "2 помощника на борту"),
            (5, "5 помощников на борту"),
            (11, "11 помощников на борту"),
            (21, "21 помощник на борту"),
            (22, "22 помощника на борту"),
        ];
        foreach ((int count, string expected) in cases)
        {
            MascotQuips quips = ForCandidate(MascotCandidateId.Portopus, MascotQuipMode.RuMemes, "auto");
            await Assert.That(quips.Trigger(MascotQuipEvent.Subagents, count, force: true)).IsTrue();
            await Assert.That(quips.CurrentText).Contains(expected);
            await Assert.That(quips.CurrentText).DoesNotContain("1 помощников");
            await Assert.That(quips.CurrentText).DoesNotContain("2 помощников");
        }
    }

    [Test]
    public async Task Pluralization_EnglishAndTokenForms()
    {
        MascotQuips one = ForCandidate(MascotCandidateId.Portopus, MascotQuipMode.En, "en");
        await Assert.That(one.Trigger(MascotQuipEvent.Subagents, 1, force: true)).IsTrue();
        await Assert.That(one.CurrentText).Contains("1 subagent on deck");

        MascotQuips two = ForCandidate(MascotCandidateId.Portopus, MascotQuipMode.En, "en");
        await Assert.That(two.Trigger(MascotQuipEvent.Subagents, 2, force: true)).IsTrue();
        await Assert.That(two.CurrentText).Contains("2 subagents on deck");

        await Assert.That(MascotQuips.ApplyPluralTokens("{n|one|many}", 1)).IsEqualTo("one");
        await Assert.That(MascotQuips.ApplyPluralTokens("{n:one|many}", 3)).IsEqualTo("many");
        await Assert.That(MascotQuips.ApplyPluralTokens("{n} {n:помощник|помощника|помощников}", 12))
            .IsEqualTo("{n} помощников");
        await Assert.That(MascotQuips.RussianPluralIndex(1)).IsEqualTo(0);
        await Assert.That(MascotQuips.RussianPluralIndex(4)).IsEqualTo(1);
        await Assert.That(MascotQuips.RussianPluralIndex(11)).IsEqualTo(2);
        await Assert.That(MascotQuips.RussianPluralIndex(21)).IsEqualTo(0);
        await Assert.That(MascotQuips.RussianPluralIndex(22)).IsEqualTo(1);
        await Assert.That(MascotQuips.RussianPluralIndex(111)).IsEqualTo(2);
    }

    [Test]
    public async Task Pluralization_CustomPackPhrasesUseSameToken()
    {
        var spec = new MascotPackSpec
        {
            Id = "plural-demo",
            Name = "Plural Demo",
            Quips = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase)
            {
                ["ru"] = new Dictionary<string, IReadOnlyList<string>>
                {
                    ["subagents"] = ["{n} {n:помощник|помощника|помощников} на борту."],
                },
                ["en"] = new Dictionary<string, IReadOnlyList<string>>
                {
                    ["subagents"] = ["{n} {n:helper|helpers} aboard."],
                },
            },
        };
        var baked = MascotPackBaker.Bake(spec);
        await Assert.That(baked.IsSuccess).IsTrue();

        var ru = new MascotQuips(MascotQuipMode.En, "ru", baked.Value, Clock());
        await Assert.That(ru.Trigger(MascotQuipEvent.Subagents, 5, force: true)).IsTrue();
        await Assert.That(ru.CurrentText).IsEqualTo("5 помощников на борту.");

        var en = new MascotQuips(MascotQuipMode.En, "en", baked.Value, Clock());
        await Assert.That(en.Trigger(MascotQuipEvent.Subagents, 1, force: true)).IsTrue();
        await Assert.That(en.CurrentText).IsEqualTo("1 helper aboard.");
    }

    [Test]
    public async Task CandidateRouting_ExplicitOverrideAndCustomFallback()
    {
        MascotQuips explicitBosun = new(
            MascotQuipMode.RuMemes, "auto", MascotPack.BuiltIn, Clock(), MascotCandidateId.BosunCat);
        await Assert.That(explicitBosun.Trigger(MascotQuipEvent.Welcome, 0, force: true)).IsTrue();

        MascotQuips packBosun = ForCandidate(MascotCandidateId.BosunCat, MascotQuipMode.RuMemes, "auto");
        await Assert.That(packBosun.Trigger(MascotQuipEvent.Welcome, 0, force: true)).IsTrue();
        await Assert.That(explicitBosun.CurrentText).IsEqualTo(packBosun.CurrentText);

        var spec = new MascotPackSpec
        {
            Id = "fallback-demo",
            Name = "Fallback Demo",
            Quips = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = new Dictionary<string, IReadOnlyList<string>>
                {
                    ["boop"] = ["Custom boop only."],
                },
            },
        };
        MascotPack custom = MascotPackBaker.Bake(spec).Value;
        var quips = new MascotQuips(MascotQuipMode.En, "en", custom, Clock());
        await Assert.That(quips.Trigger(MascotQuipEvent.Boop, 0, force: true)).IsTrue();
        await Assert.That(quips.CurrentText).IsEqualTo("Custom boop only.");
        await Assert.That(quips.Trigger(MascotQuipEvent.Welcome, 0, force: true)).IsTrue();
        await Assert.That(quips.CurrentText.Length).IsGreaterThan(0);
        await Assert.That(quips.CurrentText).IsNotEqualTo("Custom boop only.");
    }

    [Test]
    public async Task PortopusRuMemes_KeepsFreshMemes()
    {
        var joined = new List<string>();
        foreach (MascotQuipEvent evt in Enum.GetValues<MascotQuipEvent>())
        {
            MascotQuips quips = ForCandidate(MascotCandidateId.Portopus, MascotQuipMode.RuMemes, "auto");
            joined.AddRange(Collect(quips, evt));
        }

        string all = string.Join("\n", joined);
        await Assert.That(all).Contains("Newtonsoft");
        await Assert.That(all).Contains("EF6");
        await Assert.That(all).Contains("node_modules");
        await Assert.That(all).Contains("ArrayPool");
        await Assert.That(all).Contains("3am");
    }
}
