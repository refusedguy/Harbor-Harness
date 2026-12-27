using Harbor.Tui.CellForge.Brand;

namespace Harbor.App.Cli.Commands;

internal enum MascotSheetItemKind : byte
{
    State = 0,
    IdleMicro = 1,
    AnimBoop = 2,
    AnimCacheJackpot = 3,
    AnimDealWithIt = 4,
    AnimCompacting = 5,
    AnimSubagents = 6,
}

internal readonly record struct MascotSheetItem(
    string Label,
    MascotSheetItemKind Kind,
    MascotVisualState State,
    int MicroScene,
    float Time,
    bool StateSample);
