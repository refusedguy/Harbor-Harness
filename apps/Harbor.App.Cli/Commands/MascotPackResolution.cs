using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.App.Cli.Commands;

internal sealed class MascotPackResolution
{
    public string PackId { get; init; } = string.Empty;
    public string PackName { get; init; } = string.Empty;
    public MascotCandidateId Candidate { get; init; }
    public MascotSdfModel? SdfModel { get; init; }
    public bool UseSdf { get; init; }
    public MascotPack? BakedPack { get; init; }
    public string? Error { get; init; }

    internal static MascotPackResolution Resolve(string target)
    {
        if (MascotCandidates.TryParse(target, out MascotCandidateId candidate)
            && !target.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            string id = candidate switch
            {
                MascotCandidateId.Portopus => "portopus",
                MascotCandidateId.BeaconBuoy => "beacon-buoy",
                MascotCandidateId.BosunCat => "bosun-cat",
                MascotCandidateId.HermitShell => "hermit-shell",
                MascotCandidateId.HarborSeal => "seal",
                _ => "portopus",
            };
            return new MascotPackResolution
            {
                PackId = id,
                PackName = MascotCandidates.Name(candidate),
                Candidate = candidate,
                SdfModel = null,
                UseSdf = true,
                BakedPack = null,
                Error = null,
            };
        }

        CSharpFunctionalExtensions.Result<MascotPackConfig> loaded = MascotPackLoader.LoadFile(target);
        if (loaded.IsFailure)
        {
            return new MascotPackResolution { Error = loaded.Error };
        }

        CSharpFunctionalExtensions.Result<MascotPack> baked = MascotPackAdapter.Bake(loaded.Value);
        if (baked.IsFailure)
        {
            return new MascotPackResolution { Error = baked.Error };
        }

        MascotPack pack = baked.Value;
        if (pack.IsThreeD)
        {
            return new MascotPackResolution
            {
                PackId = pack.Id,
                PackName = pack.Name,
                Candidate = pack.ThreeDCandidate,
                SdfModel = pack.SdfModel,
                UseSdf = true,
                BakedPack = pack,
                Error = null,
            };
        }

        return new MascotPackResolution
        {
            PackId = pack.Id,
            PackName = pack.Name,
            Candidate = pack.ThreeDCandidate,
            SdfModel = null,
            UseSdf = false,
            BakedPack = pack,
            Error = null,
        };
    }
}
