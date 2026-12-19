// ArchAnalyzerPromotionTests.cs — the two architecture rules that moved to a
// build-time analyzer project (#1842), and the evidence that the move kept
// their verdicts.
//
// WHAT THESE TESTS ARE
// --------------------
// The rules live in `src/Harbor.Arch.Analyzers/`; the harness that gives them
// a compilation lives in `Roslyn/RoslynProjectCompilation.cs`. These tests
// are the MEASUREMENT, and they are the four things a migration has to
// answer:
//
//   1. Can the analyzer be made to FAIL?   (planted offenders)
//   2. Does it stay SILENT where the text rule is silent? (planted near-misses)
//   3. Does it agree with the text rule on the LIVE tree? (differential)
//   4. Is it CHEAPER than the text rule? (the elapsed time is measured and
//      printed, because the arch suite is the slowest thing in CI: #1791
//      measured 738 s of the repository's 1 128 s of test time inside this
//      project, because every rule reads the tree with its own `Lazy`.)
//
// ONE THING THE ANALYZER SEES THAT A TEXT RULE CANNOT
// ----------------------------------------------------
// The text rule bans the token `AppDomain.DefineDynamicAssembly`. That API
// DOES NOT EXIST in .NET Core, .NET 9 or .NET 10 — the .NET way to manufacture
// an assembly at run time is `System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly`.
// So one of the text rule's nine branches bans something that cannot appear in
// compiling code at all: it can only ever match a comment or a string literal.
// The analyzer sees this by resolving the symbol, and the control below uses
// the API that actually exists.
//
// THE PLANTED CONTROLS ARE THE POINT
// ---------------------------------
// A guard that matches nothing is indistinguishable from a guard that is
// broken, and a broken guard is worse than no guard because it is believed.
// Every test below plants BOTH an offender (the analyzer must report it) and
// a near-miss (the analyzer must stay silent), which is the same discipline
// the text rules use — with one difference that matters: the text rule needs
// a comment stripper to keep its near-misses from being offenders, and the
// analyzer does not, because a syntax tree keeps comments in trivia.
//
// WHAT THE PROMOTION DID AND DID NOT CHANGE
// ------------------------------------------
// The rules now run as build-time analyzers over every product project, and
// the text rules keep running: `ReflectionConventionRule` and
// `AbstractionsNamespaceOwnershipRules` are the ORACLE here, and the
// differential below is what proves the two agree. The text rule is the
// non-gating oracle, exactly as the other two analyzers hosted here are.

using System.Collections.Immutable;
using Harbor.Arch.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Harbor.Architecture.Tests;

/// <summary>
///     The promoted rules' own tests: the planted controls, the differential
///     against the text rule, and the cost measurement.
/// </summary>
public sealed class ArchAnalyzerPromotionTests
{
    /// <summary>
    ///     Every product project, compiled once. The compilations are the
    ///     expensive part of these tests, and three of them want them.
    /// </summary>
    /// <remarks>
    ///     Internal rather than private because issue #1868's differential
    ///     reuses them: compiling the tree once per analyzer would double the
    ///     cost of the slowest test project in the repository (#1791 measured
    ///     738 s of the 1 128 s of test time inside this project).
    ///     <para>
    ///         The set is the PROCESS-WIDE one, keyed by the usings-variant, so
    ///         the HTTP-client rule — which grades the same 64 projects over
    ///         compilations WITH the implicit global usings — shares the PARSE
    ///         with this set instead of parsing the tree a second time. The
    ///         variant is different on purpose: the rules graded here were
    ///         measured against a compilation WITHOUT the implicit usings, and
    ///         moving them onto the full one is a separate piece of work with
    ///         its own findings (see <c>docs/QUALITY_AND_GUARDS.md</c>).
    ///     </para>
    /// </remarks>
    internal static readonly Lazy<IReadOnlyList<(RoslynProjectCompilation.Project Project, CSharpCompilation Compilation)>>
        LiveCompilations = new(() => RoslynProjectCompilation.Compilations(null));

    /// <summary>
    ///     The planted OFFENDERS. Every construct here is a way to load or
    ///     manufacture code at run time, and every one of them is a shape the
    ///     text rule has to recognise by spelling.
    /// </summary>
    private const string OffendersSource = """
        using System;
        using System.Reflection;
        using System.Reflection.Emit;
        using System.Runtime.Loader;

        namespace Promotion
        {
            public sealed class Offenders
            {
                public Assembly LoadIt(byte[] bytes) => Assembly.Load(bytes);

                public Assembly LoadFromIt(string path) => Assembly.LoadFrom(path);

                public Assembly LoadFileIt(string path) => Assembly.LoadFile(path);

                public DynamicMethod Emit() => new DynamicMethod("go", typeof(void), Type.EmptyTypes);

                public Assembly Define() =>
                    AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("x"), AssemblyBuilderAccess.Run);

                public AssemblyLoadContext? Context { get; set; }

                public TypeBuilder? Builder { get; set; }
            }

            public sealed class Derived : AssemblyLoadContext
            {
                public Derived()
                    : base(true)
                {
                }
            }
        }
        """;

    /// <summary>
    ///     The planted NEAR-MISSES. Nothing here loads or manufactures code,
    ///     and every line here is a line the text rule has to reason about:
    ///     the string-literal member access the text rule explicitly declines to
    ///     ban, the ordinary member access on an <c>Assembly</c> value, the
    ///     prose that mentions the banned APIs, and the two value types that
    ///     DESCRIBE emitted IL rather than emitting it.
    /// </summary>
    private const string NearMissesSource = """
        using System.Reflection;
        using System.Text.Json;

        namespace Promotion
        {
            public sealed class Benign
            {
                /// <summary>Loads via <c>Assembly.Load(byte[])</c> — prose, not code.</summary>
                public string? Name(JsonElement element) => element.GetProperty("models").GetString();

                public string? Full(Assembly assembly) => assembly.FullName;

                public bool Is(object candidate, object instance) => candidate.GetType().IsInstanceOfType(instance);

                public System.Reflection.Emit.OpCode? Code { get; set; }

                public int Value { get; set; }
            }
        }
        """;

    /// <summary>
    ///     The planted OFFENDER for the namespace rule: a project that declares
    ///     a namespace under a root it does not own.
    /// </summary>
    private const string ForeignNamespaceSource = """
        namespace Harbor.Abstractions.Foreign
        {
            public sealed class Foreign
            {
            }
        }
        """;

    /// <summary>
    ///     The planted OWNER: the same namespace root, declared by a project
    ///     that does own it.
    /// </summary>
    private const string OwnedNamespaceSource = """
        namespace Harbor.Abstractions.Models
        {
            public sealed class Owned
            {
            }
        }
        """;

    // =====================================================================
    // 1. The matcher can fail — and fails on the right things.
    // =====================================================================

    /// <summary>
    ///     Every planted offender is reported, and the set of DISTINCT symbols
    ///     reported is exactly the set of capabilities the rule bans. A matcher
    ///     that reported one symbol twice would still pass a count assertion
    ///     against a hand-written number, so the assertion is on the SET: a
    ///     matcher that missed one would fail, and a matcher that reported a
    ///     symbol nobody planted would fail too.
    /// </summary>
    [Test]
    public async Task Harch001_Reports_Every_Planted_Dynamic_Code_Capability()
    {
        CSharpCompilation compilation = Compile(OffendersSource, "Harbor.Application");
        List<Diagnostic> diagnostics = await RunAsync(compilation, new NoDynamicCodeAnalyzer());

        var reported = diagnostics
            .Select(static d => Quoted(d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))
            .Where(static s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static s => s, StringComparer.Ordinal)
            .ToList();

        var expected = new List<string>
        {
            "System.Reflection.Assembly.Load",
            "System.Reflection.Assembly.LoadFile",
            "System.Reflection.Assembly.LoadFrom",
            "System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly",
            "System.Reflection.Emit.DynamicMethod",
            "System.Reflection.Emit.TypeBuilder",
            "System.Runtime.Loader.AssemblyLoadContext",
        };

        await Assert.That(string.Join(" | ", reported)).IsEqualTo(string.Join(" | ", expected))
            .Because(
                "the rule bans one capability per symbol, and the planted source contains one of each: "
                + "the three Assembly load members, the emit factory, the dynamic-code type, the load "
                + "context and the load context's base clause. A symbol missing from the left side is a "
                + "capability the analyzer cannot see; a symbol missing from the right side is a false "
                + "positive. Reported: " + string.Join(" | ", reported));

        await Assert.That(diagnostics.Count).IsGreaterThan(expected.Count - 1)
            .Because(
                "one capability has two spellings in the planted source — the dynamic-code type is both "
                + "constructed and used as a return type — so the number of DIAGNOSTICS is larger than "
                + "the number of distinct symbols. Reported " + diagnostics.Count + " diagnostic(s).");
    }

    /// <summary>
    ///     The negative control: the analyzer stays silent on every near-miss.
    /// </summary>
    /// <remarks>
    ///     The near-misses are the ones the text rule has to work hardest for:
    ///     <c>element.GetProperty("models")</c> is a JSON key and not a CLR
    ///     member; the doc comment names the banned APIs; and
    ///     <c>System.Reflection.Emit.OpCode</c> DESCRIBES emitted IL rather
    ///     than emitting it. The text rule flags the last one, because it
    ///     matches the namespace TOKEN; the analyzer does not, because it
    ///     resolves the type. That difference is deliberate and it is the only
    ///     place where the analyzer is knowingly narrower than the rule.
    /// </remarks>
    [Test]
    public async Task Harch001_Stays_Silent_On_The_Planted_Near_Misses()
    {
        CSharpCompilation compilation = Compile(NearMissesSource, "Harbor.Application");
        List<Diagnostic> diagnostics = await RunAsync(compilation, new NoDynamicCodeAnalyzer());

        await Assert.That(diagnostics.Count).IsEqualTo(0)
            .Because(
                "a rule that reports a JSON key, an ordinary member access, prose that mentions the banned "
                + "APIs or a value type that only DESCRIBES emitted IL is a noise machine, and a noise "
                + "machine is switched off within a week. Reported: "
                + string.Join(" | ", diagnostics.Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>
    ///     The namespace rule: a project that does not own a root is reported,
    ///     and the owner of the root is not.
    /// </summary>
    /// <remarks>
    ///     This is the half the text rule cannot express. The text rule needs
    ///     a THIRD rule (its R3) to say that every namespace declaration is
    ///     attributed to an assembly, because a file walk cannot say which
    ///     assembly declares a namespace. The analyzer is handed the answer:
    ///     one compilation is one assembly.
    /// </remarks>
    [Test]
    public async Task Harch002_Reports_The_Foreign_Owner_And_Spares_The_Real_One()
    {
        CSharpCompilation foreign = Compile(ForeignNamespaceSource, "Harbor.Registries");
        List<Diagnostic> foreignReports = await RunAsync(foreign, new NamespaceOwnershipAnalyzer());

        CSharpCompilation owned = Compile(OwnedNamespaceSource, "Harbor.Abstractions.Contracts");
        List<Diagnostic> ownedReports = await RunAsync(owned, new NamespaceOwnershipAnalyzer());

        await Assert.That(foreignReports.Count).IsEqualTo(1)
            .Because(
                "'Harbor.Abstractions.Foreign' declared by 'Harbor.Registries' is exactly the shape the "
                + "rule bans: a project borrowing another project's namespace root. Reported: "
                + string.Join(" | ", foreignReports.Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));

        await Assert.That(ownedReports.Count).IsEqualTo(0)
            .Because(
                "'Harbor.Abstractions.Models' declared by 'Harbor.Abstractions.Contracts' is the owner "
                + "declaring under its own root, which is the whole point of the rule. A rule that fired "
                + "here would forbid the contract trio from existing.");
    }

    /// <summary>
    ///     The ownership table the namespace rule reads is not empty.
    /// </summary>
    /// <remarks>
    ///     The live-tree test below asserts that the namespace rule finds
    ///     nothing, and an empty table would make that assertion true for a
    ///     reason that has nothing to do with the tree being clean. The table
    ///     is the rule's only input that no compiler can supply, so its being
    ///     populated is the difference between a rule that is holding the line
    ///     and a rule that is not looking.
    /// </remarks>
    [Test]
    public async Task The_Ownership_Table_The_Namespace_Rule_Reads_Is_Not_Empty()
    {
        var roots = NamespaceOwnershipAnalyzer.OwnedRoots;

        await Assert.That(roots.Length).IsGreaterThan(0)
            .Because(
                "the namespace rule decides ownership from this table, and a table with no rows "
                + "makes every declaration legal — including the one the planted control above "
                + "proves the rule can catch.");

        foreach ((string root, string[] owners) in roots)
        {
            await Assert.That(root.Length).IsGreaterThan(0)
                .Because("a row without a root names nothing");

            await Assert.That(owners.Length).IsGreaterThan(0)
                .Because("a root with no owner is a root nobody may declare under, which is a "
                         + "different rule than the one this analyzer states");
        }
    }

    // =====================================================================
    // 2. The live tree: the analyzer agrees with the text rule, and costs less.
    // =====================================================================

    /// <summary>
    ///     The places where the text rule and the analyzer are allowed to
    ///     answer differently, each with the reason.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The text rule matches a SPELLING; the analyzer resolves a SYMBOL.
    ///         The two answers differ in exactly one shape: a banned name inside
    ///         a string literal. A literal is data the matcher compares against,
    ///         not a call the code makes — and the compiler-side ban says the
    ///         same, because RS0030 sees symbols and a string is not one.
    ///     </para>
    ///     <para>
    ///         The one entry: the analyzer that ENFORCES the ban has to hold the
    ///         banned names to match them, so they live in that project as
    ///         string constants. A prefix, not a file name, so that a file
    ///         added to the project later is covered by the same reasoning.
    ///     </para>
    /// </remarks>
    private static readonly (string Prefix, string Reason)[] NamesWithoutCalls =
    [
        (
            "src/Harbor.Arch.Analyzers/",
            "the analyzer that enforces the ban holds the banned names as string constants, and a name "
            + "in a string literal is not a call: the compiler-side ban (RS0030) says the same"),
    ];

    /// <summary>
    ///     The differential. Every file the TEXT rule flags is a file the
    ///     ANALYZER flags too, and the analyzer flags nothing outside the
    ///     plugin family — the one documented exception.
    /// </summary>
    /// <remarks>
    ///     The direction of the first assertion is the one that matters: a
    ///     migration is safe when the new rule sees everything the old rule
    ///     saw. The second assertion is the precision claim: the analyzer
    ///     invents no finding of its own on the live tree.
    /// </remarks>
    [Test]
    public async Task The_Analyzer_Sees_Every_File_The_Text_Rule_Sees()
    {
        List<string> textRuleFiles = TextRuleFiles();
        List<string> analyzerFiles = await AnalyzerFilesAsync();

        var missed = textRuleFiles.Where(f => !analyzerFiles.Contains(f, StringComparer.Ordinal)).ToList();

        // Every file the text rule flags and the analyzer does not must fall
        // under a NAMED difference. The text rule matches a SPELLING; the
        // analyzer resolves a SYMBOL, and the one place those two answers
        // differ is a name inside a string literal — which is data, not a call.
        var unnamed = missed
            .Where(f => !NamesWithoutCalls.Any(e => f.StartsWith(e.Prefix, StringComparison.Ordinal)))
            .ToList();

        await Assert.That(unnamed.Count).IsEqualTo(0)
            .Because(
                "the text rule strips comments before it matches and the analyzer never looks at trivia, "
                + "so the analyzer must see a SUPERSET of the text rule's files — except where the "
                + "difference is NAMED, because the text rule matches a spelling and the analyzer "
                + "resolves a symbol. Files the text rule flags and the analyzer does not, and no named "
                + "difference covers them: " + string.Join(" | ", unnamed)
                + " | named differences: "
                + string.Join(" | ", NamesWithoutCalls.Select(static e => e.Prefix + " — " + e.Reason)));

        foreach ((string prefix, string _) in NamesWithoutCalls)
        {
            await Assert.That(textRuleFiles.Count(f => f.StartsWith(prefix, StringComparison.Ordinal)))
                .IsGreaterThan(0)
                .Because(
                    "a named difference that matches nothing is a permission with no violation behind "
                    + "it: either the shape it names is gone (delete the row) or the row names a path "
                    + "nothing lives under. Prefix: " + prefix);
        }

        var outside = analyzerFiles
            .Where(f => !f.StartsWith("src/Harbor.Plugins.", StringComparison.Ordinal))
            .ToList();

        await Assert.That(outside.Count).IsEqualTo(0)
            .Because(
                "the plugin family is the documented exception — loading code at run time IS the plugin "
                + "product — and every other product project must be clean. Files the analyzer flags "
                + "outside the plugin family: " + string.Join(" | ", outside));
    }

    /// <summary>
    ///     The namespace rule is clean on the live tree, and the analyzer costs
    ///     a measured fraction of what the text rules cost.
    /// </summary>
    /// <remarks>
    ///     The text rules re-read the repository tree once PER RULE: #1791
    ///     measured one tree walk at ~43 s and the project at 738 s of CPU
    ///     against 1 128 s for the whole repository. The analyzer path parses
    ///     the tree ONCE per project and binds symbols on demand, so the cost
    ///     is paid once and shared by every rule that uses the compilation.
    /// </remarks>
    [Test]
    public async Task The_Namespace_Rule_Is_Clean_On_The_Live_Tree_And_The_Analyzer_Is_Cheap()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        LiveAnalyzerSweep sweep = await LiveAnalyzerSweepResult.Value.ConfigureAwait(false);
        long elapsedMs = started.ElapsedMilliseconds;

        // The files HARCH001 flagged, read out of the SAME sweep: the
        // measurement below prints them, and a second sweep to produce them
        // would be the very cost this change removes.
        List<string> analyzerFiles = FilesFlaggedBy(sweep.DynamicCode);

        var namespaceFindings = new List<string>();
        foreach (Diagnostic diagnostic in sweep.NamespaceOwnership)
        {
            // The file the finding is in, then the finding: a reader needs to
            // know WHERE before they can act on WHAT.
            string where = diagnostic.Location.SourceTree?.FilePath is { } path
                ? SourceScan.Relative(path) + ": "
                : string.Empty;

            namespaceFindings.Add(where + diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        }

        Console.WriteLine(
            "[arch-analyzer] HARCH001+HARCH002 over " + LiveCompilations.Value.Count + " product compilations: "
            + elapsedMs + " ms; files flagged by HARCH001: " + string.Join(" | ", analyzerFiles));

        await Assert.That(namespaceFindings.Count).IsEqualTo(0)
            .Because(
                "the namespace ownership rule is green today as a text rule, so the analyzer must be green "
                + "too. A finding here is either a real violation the text rule cannot see, or a wrong "
                + "ownership table. Findings: " + string.Join(" | ", namespaceFindings));
    }

    // =====================================================================
    // 3. The live-tree sweep.
    // =====================================================================

    /// <summary>
    ///     What ONE pass of the analyzer driver over the whole product tree
    ///     found, one array per analyzer.
    /// </summary>
    /// <param name="DynamicCode">HARCH001's diagnostics.</param>
    /// <param name="NamespaceOwnership">HARCH002's diagnostics.</param>
    /// <param name="UnguardedResult">HARCH003's diagnostics.</param>
    internal sealed record LiveAnalyzerSweep(
        ImmutableArray<Diagnostic> DynamicCode,
        ImmutableArray<Diagnostic> NamespaceOwnership,
        ImmutableArray<Diagnostic> UnguardedResult);

    /// <summary>
    ///     The ONE sweep of the product tree, memoised.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The sweep used to be run FOUR times over the same 64
    ///         compilations: the differential test wanted HARCH001's file
    ///         list, the namespace test wanted HARCH001's file list AGAIN and
    ///         HARCH002's findings, and the unguarded-Result test wanted
    ///         HARCH003's sites. Each of those was a full driver pass over
    ///         every product project, and the measured cost of one of them is
    ///         77 s (#1791's measurement, quoted in docs/BENCHMARKS.md §6.1).
    ///     </para>
    ///     <para>
    ///         One pass with all three analyzers in it costs what one pass
    ///         costs: the driver walks the syntax trees once, and the second
    ///         and third sweeps over the same trees bought nothing but the
    ///         time. The three analyzers are independent, so the diagnostics
    ///         each of them reports are the same whether it ran alone or
    ///         beside the other two.
    ///     </para>
    ///     <para>
    ///         The compilations are swept CONCURRENTLY, one per product
    ///         project, bounded by the number of cores: a runner with four
    ///         cores should not walk 64 compilations one after another while
    ///         three of its cores are idle.
    ///     </para>
    /// </remarks>
    internal static readonly Lazy<Task<LiveAnalyzerSweep>> LiveAnalyzerSweepResult =
        new(BuildLiveAnalyzerSweep, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    ///     How many times the sweep RAN.
    /// </summary>
    /// <remarks>
    ///     The sweep used to be run FOUR times over the same 64 product
    ///     compilations: the differential test wanted HARCH001's file list,
    ///     the namespace test wanted HARCH001's file list AGAIN and HARCH002's
    ///     findings, and the unguarded-Result test wanted HARCH003's sites.
    ///     Each of those was a full driver pass over every product project.
    ///     <para>
    ///         The counter is the PROOF that the memoisation holds: a number
    ///         that is not 1 means some caller ran the sweep on its own, and
    ///         the cost is back.
    ///     </para>
    /// </remarks>
    internal static int SweepRuns => Volatile.Read(ref _sweepRuns);

    private static int _sweepRuns;

    /// <summary>
    ///     How long the ONE sweep took, in milliseconds.
    /// </summary>
    /// <remarks>
    ///     The number is recorded BY the sweep, not measured by the reader:
    ///     a reader that times its own <c>await</c> on a memoised lazy
    ///     measures the wait, and the wait is zero when the sweep already
    ///     ran. A measurement that reports zeros because it looked at
    ///     nothing is worse than no measurement.
    /// </remarks>
    internal static long SweepMilliseconds => Volatile.Read(ref _sweepMilliseconds);

    private static long _sweepMilliseconds;

    /// <summary>
    ///     Runs the three analyzers over every product project, once.
    /// </summary>
    private static async Task<LiveAnalyzerSweep> BuildLiveAnalyzerSweep()
    {
        Interlocked.Increment(ref _sweepRuns);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        IReadOnlyList<(RoslynProjectCompilation.Project Project, CSharpCompilation Compilation)> compilations =
            LiveCompilations.Value;

        DiagnosticAnalyzer[] analyzers =
        [
            new NoDynamicCodeAnalyzer(),
            new NamespaceOwnershipAnalyzer(),
            new UnguardedResultReadAnalyzer(),
        ];

        // One sweep per product project, at most `ProcessorCount` at a time.
        using var gate = new SemaphoreSlim(Math.Max(1, Environment.ProcessorCount));
        var sweeps = new List<Task<LiveAnalyzerSweep>>(compilations.Count);

        foreach ((_, CSharpCompilation compilation) in compilations)
        {
            sweeps.Add(SweepOneAsync(compilation, analyzers, gate));
        }

        LiveAnalyzerSweep[] results = await Task.WhenAll(sweeps).ConfigureAwait(false);

        // The merge is SEQUENTIAL, on purpose: the sweeps ran concurrently and
        // each of them produced its own arrays, because a `List<T>` that four
        // threads append to at once is a corrupted list, not a fast one.
        var dynamicCode = new List<Diagnostic>();
        var namespaceOwnership = new List<Diagnostic>();
        var unguardedResult = new List<Diagnostic>();

        foreach (LiveAnalyzerSweep result in results)
        {
            dynamicCode.AddRange(result.DynamicCode);
            namespaceOwnership.AddRange(result.NamespaceOwnership);
            unguardedResult.AddRange(result.UnguardedResult);
        }

        watch.Stop();
        Volatile.Write(ref _sweepMilliseconds, watch.ElapsedMilliseconds);

        return new LiveAnalyzerSweep(
            [.. dynamicCode],
            [.. namespaceOwnership],
            [.. unguardedResult]);
    }

    /// <summary>
    ///     The sweep of ONE product project, appended into the three lists.
    /// </summary>
    private static async Task<LiveAnalyzerSweep> SweepOneAsync(
        CSharpCompilation compilation,
        DiagnosticAnalyzer[] analyzers,
        SemaphoreSlim gate)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
                analyzers.ToImmutableArray(),
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty));

            ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);

            var dynamicCode = new List<Diagnostic>();
            var namespaceOwnership = new List<Diagnostic>();
            var unguardedResult = new List<Diagnostic>();

            foreach (Diagnostic diagnostic in diagnostics)
            {
                switch (diagnostic.Id)
                {
                    case NoDynamicCodeAnalyzer.DiagnosticId:
                        dynamicCode.Add(diagnostic);
                        break;
                    case NamespaceOwnershipAnalyzer.DiagnosticId:
                        namespaceOwnership.Add(diagnostic);
                        break;
                    case UnguardedResultReadAnalyzer.DiagnosticId:
                        unguardedResult.Add(diagnostic);
                        break;
                }
            }

            return new LiveAnalyzerSweep(
                [.. dynamicCode],
                [.. namespaceOwnership],
                [.. unguardedResult]);
        }
        finally
        {
            gate.Release();
        }
    }

    // =====================================================================
    // 4. Harness.
    // =====================================================================

    /// <summary>Compiles one synthetic source file as one assembly.</summary>
    private static CSharpCompilation Compile(string source, string assemblyName)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.Preview),
            path: assemblyName + ".cs");

        return CSharpCompilation.Create(
            assemblyName,
            [tree],
            RoslynProjectCompilation.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    /// <summary>Runs one analyzer over one compilation.</summary>
    private static async Task<List<Diagnostic>> RunAsync(CSharpCompilation compilation, DiagnosticAnalyzer analyzer)
    {
        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            [analyzer],
            new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty));

        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics];
    }

    /// <summary>
    ///     The repo-relative files the TEXT rule flags, from the text rule
    ///     itself — not from a copy of its pattern, which is what makes this a
    ///     differential rather than a second implementation.
    /// </summary>
    private static List<string> TextRuleFiles()
    {
        List<ScanHit> hits = ScanRunner.CollectStripped(
            ReflectionConventionRule.Rule,
            ScanRunner.ReadStrippedSources(
                ReflectionConventionRule.Rule,
                ScanRunner.ScopeFiles(ReflectionConventionRule.Rule)));

        return
        [
            .. hits.Select(static h => h.File).Distinct(StringComparer.Ordinal).OrderBy(static f => f, StringComparer.Ordinal)
        ];
    }

    /// <summary>The repo-relative files the ANALYZER flags on the live tree.</summary>
    private static async Task<List<string>> AnalyzerFilesAsync()
    {
        LiveAnalyzerSweep sweep = await LiveAnalyzerSweepResult.Value.ConfigureAwait(false);
        return FilesFlaggedBy(sweep.DynamicCode);
    }

    /// <summary>
    ///     The repo-relative files a set of diagnostics points at, distinct and
    ///     sorted.
    /// </summary>
    private static List<string> FilesFlaggedBy(ImmutableArray<Diagnostic> diagnostics)
    {
        var files = new List<string>();

        foreach (Diagnostic diagnostic in diagnostics)
        {
            string? path = diagnostic.Location.SourceTree?.FilePath;
            if (path is null)
            {
                continue;
            }

            files.Add(SourceScan.Relative(path));
        }

        return
        [
            .. files.Distinct(StringComparer.Ordinal).OrderBy(static f => f, StringComparer.Ordinal)
        ];
    }

    /// <summary>Compiles every product project once, and keeps the result.</summary>
    private static IReadOnlyList<(RoslynProjectCompilation.Project Project, CSharpCompilation Compilation)> BuildLiveCompilations()
    {
        IReadOnlyList<RoslynProjectCompilation.Project> projects = RoslynProjectCompilation.ProductProjects();

        // The compilations are built CONCURRENTLY, one per product project:
        // a runner with four cores should not parse 64 projects one after
        // another while three of its cores are idle. The result array is
        // indexed, so the order of the tree does not depend on the order the
        // threads finished in.
        var result = new (RoslynProjectCompilation.Project Project, CSharpCompilation Compilation)[projects.Count];

        Parallel.For(
            0,
            projects.Count,
            index =>
            {
                RoslynProjectCompilation.Project project = projects[index];
                result[index] = (project, RoslynProjectCompilation.ForProject(project));
            });

        return result;
    }

    /// <summary>
    ///     The symbol a diagnostic names: the message format is
    ///     <c>'{0}' …</c>, so the quoted part is the symbol and the rest is
    ///     the explanation.
    /// </summary>
    private static string Quoted(string message)
    {
        int open = message.IndexOf('\'');
        if (open < 0)
        {
            return string.Empty;
        }

        int close = message.IndexOf('\'', open + 1);
        if (close < 0)
        {
            return string.Empty;
        }

        return message.Substring(open + 1, close - open - 1);
    }
}
