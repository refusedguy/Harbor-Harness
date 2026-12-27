using Harbor.Ui.App.State;
namespace Harbor.Tui.RendererTests;

using Harbor.Abstractions.Events;
using Harbor.Tui.AnsiPlain;
using Harbor.Tui.RendererTests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using Harbor.TestKit;

/// <summary>
///     Issue #840 — the <b>line</b> half of the compaction lifecycle, in the
///     AnsiPlain renderer. The Notifications arm left with that renderer, and
///     the NickConsoleEx arm left with the vendored backend.
/// </summary>
/// <remarks>
///     <para>
///         <b>This is a different guard from #839's, on purpose.</b> #773/#839
///         guarded the status <b>cell</b>: <c>HarborChatReducer.Reduce</c> and
///         <c>StatusBarViewModel.UpdateFromEventAsync</c> read a <b>status
///         string</b> off a projection. Both of those arms landed in #839, and
///         this file must not restate them — a reducer or view-model assertion
///         would be green on today's tree and would prove nothing here.
///     </para>
///     <para>
///         The gap in #840 is one shape up: <c>CompactionStartedEvent</c> and
///         <c>CompactionCompletedEvent</c> each reach a handler that WRITES
///         something, and <c>CompactionFailedEvent</c> reaches none. So every
///         assertion below reads a renderer's <b>output</b> — the bytes on the
///         plain writer, the composed cells of the headless driver, the argv
///         the notification runner recorded. Nothing here reads a projection.
///     </para>
///     <para>
///         <b>The wording is the contract.</b> <c>compaction failed: … —
///         continuing on truncated history</c> is #839's
///         <c>HarborChatReducer.OnCompactionFailed</c> string, asserted here as a
///         literal rather than read back from whatever formatter produces it: a
///         guard that compared the renderer to the formatter would pass on any
///         wording at all, which is exactly the thing that has to be pinned.
///     </para>
///     <para>
///         <b>Why the third member has to be told.</b>
///         <c>CompactionBehavior.PublishFailureAsync</c> publishes the failure
///         and returns <c>TruncationFallback: true</c> — the run CONTINUES on a
///         shortened history, and its own comment calls the fallback
///         "irreversible". Nothing about the run stopping tells the user their
///         context was cut, so if the renderers say nothing the degradation is
///         invisible in every surface at once.
///     </para>
/// </remarks>
public class CompactionLifecycleLineTests
{
    /// <summary>The single user-visible sentence a compaction failure owes the user.</summary>
    private const string FailureLine =
        "compaction failed: summarizer timed out — continuing on truncated history";

    private static CompactionFailedEvent Failure() => new("s1", "summarizer timed out");

    // ── AnsiPlain — the renderer AGENTS.md documents for pipes and CI ──────

    [Test]
    public async Task AnsiPlain_CompactionFailed_WritesTheTruncationWarning()
    {
        using var writer = new StringWriter();
        using var renderer = new PlainTuiRenderer(writer, HarborAppReducer.CreateStore());
        await renderer.InitializeAsync();

        await renderer.RenderAsync(Failure());

        string output = writer.ToString();
        await Assert.That(output).Contains(FailureLine)
            .Because("HARBOR_TUI=plain is the renderer a CI transcript diff compares "
                   + "against, so a compaction that silently truncated the history "
                   + "produced byte-identical output to a healthy run — the one "
                   + "surface where the loss is provable after the fact");
    }

    [Test]
    public async Task AnsiPlain_CompactionFailed_KeepsTheFailureOffTheSuccessLine()
    {
        using var writer = new StringWriter();
        using var renderer = new PlainTuiRenderer(writer, HarborAppReducer.CreateStore());
        await renderer.InitializeAsync();

        await renderer.RenderAsync(TestEvents.CompactionStarted());
        await renderer.RenderAsync(Failure());

        string output = writer.ToString();
        await Assert.That(output).Contains("[compacting context...]")
            .Because("the started sibling must still paint, or this fix replaced the "
                   + "lifecycle instead of completing it");
        await Assert.That(output).Contains(FailureLine)
            .Because("started-then-failed is the sequence a user actually hits, and it is "
                   + "the one that has to read as a story: the context was being "
                   + "compacted, that did not work, here is what happened to it");
        await Assert.That(output).DoesNotContain("[compacted:")
            .Because("a truncation is not a compaction: reusing the success marker would "
                   + "tell the reader pruned N messages when nothing was pruned");
    }

    /// <summary>
    ///     The form #839's guard cannot take: a <b>census</b>, not a status
    ///     string. Every <c>Compaction*</c> member of the <c>AgentEvent</c> union
    ///     is named here, and this test fails if the union grows a fourth one
    ///     that this renderer never narrates. #840 is not "the failure arm is
    ///     missing" — it is "the lifecycle has three members and one renderer
    ///     knows two", which is a fact about the union that no per-event
    ///     assertion keeps true once somebody adds the next member.
    /// </summary>
    [Test]
    public async Task AnsiPlain_EveryCompactionMember_NarratesItself()
    {
        var members = new Dictionary<string, Func<AgentEvent>>(StringComparer.Ordinal)
        {
            ["CompactionStartedEvent"] = () => TestEvents.CompactionStarted(),
            ["CompactionCompletedEvent"] = () =>
                TestEvents.CompactionCompleted(prunedMessageCount: 3, tokensSaved: 100),
            ["CompactionFailedEvent"] = () => Failure(),
        };

        string census = string.Join(
            ",",
            typeof(AgentEvent).Assembly
                .GetTypes()
                .Where(t => typeof(AgentEvent).IsAssignableFrom(t)
                            && t.Name.StartsWith("Compaction", StringComparison.Ordinal))
                .Select(t => t.Name)
                .Order(StringComparer.Ordinal));

        await Assert.That(census)
            .IsEqualTo(string.Join(",", members.Keys.Order(StringComparer.Ordinal)))
            .Because("this is the half of the gap no per-event assertion holds: a new "
                   + "Compaction* member of the AgentEvent union arriving with no arm in "
                   + "these renderers. Name it above and say who narrates it — left out, "
                   + "it reads as 'nobody says anything', which is this bug");

        foreach ((string name, Func<AgentEvent> make) in
                 members.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            using var writer = new StringWriter();
            using var renderer = new PlainTuiRenderer(writer, HarborAppReducer.CreateStore());
            await renderer.InitializeAsync();

            await renderer.RenderAsync(make());

            await Assert.That(writer.ToString()).IsNotEmpty()
                .Because($"{name} reaches a handler in this renderer only if that handler "
                       + "writes something; an empty writer IS the shape #840 is about, and "
                       + "no assertion reading a status string can see it");
        }
    }
}
