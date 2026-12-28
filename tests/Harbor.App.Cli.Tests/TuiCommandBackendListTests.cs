using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Configuration;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Application.Configuration;
using Harbor.Hosting;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     V9-11: the /tui picker and help list derive from the compiled backend
///     registry, and the legacy consoleex alias still resolves to cellforge.
/// </summary>
[NotInParallel]
public class TuiCommandBackendListTests
{
    [Test]
    public async Task Picker_UsesCompiledRegistryCanonicalIds()
    {
        string[] expected = TuiBackendRegistry.Build().Values
            .Select(static factory => factory.BackendId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToArray();

        IReadOnlyList<string> actual = new CliTuiBackends().AvailableIds();

        await Assert.That(actual.ToArray()).IsEquivalentTo(expected);
        await Assert.That(actual.Contains("cellforge")).IsTrue();
        await Assert.That(actual.Contains("plain")).IsTrue();
        await Assert.That(actual.Contains("ansi")).IsTrue();
        await Assert.That(actual.Contains("sixel")).IsFalse();
        await Assert.That(actual.Contains("notifications")).IsFalse();
    }

    [Test]
    public async Task ConsoleexAlias_ResolvesToCanonicalCellForge()
    {
        await Assert.That(new CliTuiBackends().ResolveCanonicalId("consoleex")).IsEqualTo("cellforge");
        await Assert.That(new CliTuiBackends().ResolveCanonicalId("cellforge")).IsEqualTo("cellforge");
    }

    [Test]
    public async Task ConfigSetTui_RecordsExplicitSelectionMarker()
    {
        var decision = ConfigValueSetter.Decide("tui", "ansi");

        await Assert.That(decision.IsSuccess).IsTrue();
        var config = HarborConfig.Default;
        decision.Value(config);

        await Assert.That(config.Tui).IsEqualTo("ansi");
        await Assert.That(config.TuiExplicit).IsTrue()
            .Because("/config set tui plain|ansi is explicit and must survive restart");
    }

    [Test]
    public async Task HelpTuiOptions_ListsCompiledIdsWithoutContribOnlyNames()
    {
        TextWriter original = Console.Out;
        var writer = new StringWriter();
        try
        {
            Console.SetOut(writer);
            HelpVerbs.PrintTuiOptions();
        }
        finally
        {
            Console.SetOut(original);
        }

        string output = writer.ToString();
        foreach (string id in new CliTuiBackends().AvailableIds())
        {
            await Assert.That(output).Contains(id);
        }
        await Assert.That(output.Contains("sixel")).IsFalse();
        await Assert.That(output.Contains("notifications")).IsFalse();
        await Assert.That(output.Contains("consoleex")).IsTrue();
    }
}
