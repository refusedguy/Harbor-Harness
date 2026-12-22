using System;
using System.Numerics;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Brand v3 art-fix regressions: dark hidden Hermit-Shell with a visible
/// amber prompt, graphite/cyan Portopus identity in tinted states, lifted
/// Sleep tone and bounded Compacting width.
/// </summary>
public sealed class MascotArtFixTests
{
    private const int Width = 112;
    private const int Height = 72;

    [Test]
    public async Task Sleep_LiftsBrightness_AndCompactingKeepsMostWidth()
    {
        var sleep = new MascotSceneParams
        {
            Candidate = MascotCandidateId.BosunCat,
            State = MascotVisualState.Sleep,
            ReducedMotion = true,
        };
        MascotScenes.Prepare(ref sleep);
        await Assert.That(sleep.Brightness >= 0.72f && sleep.Brightness <= 0.80f).IsTrue();

        var compacting = new MascotSceneParams
        {
            Candidate = MascotCandidateId.HarborSeal,
            State = MascotVisualState.Compacting,
            ReducedMotion = true,
        };
        MascotScenes.Prepare(ref compacting);
        await Assert.That(compacting.ScaleX >= 0.84f).IsTrue();
    }

    [Test]
    public async Task HermitShell_HiddenStates_KeepShellDark_PromptAmber()
    {
        var idle = new MascotSceneParams
        {
            Candidate = MascotCandidateId.HermitShell,
            State = MascotVisualState.Idle,
            ReducedMotion = true,
        };
        MascotScenes.Prepare(ref idle);
        Vector3 idleShell = MascotScenes.BaseColor(MascotMaterial.Shell, idle);
        float idleLuma = (0.2126f * idleShell.X) + (0.7152f * idleShell.Y) + (0.0722f * idleShell.Z);
        await Assert.That(idleLuma).IsGreaterThan(0.45f);

        var approval = new MascotSceneParams
        {
            Candidate = MascotCandidateId.HermitShell,
            State = MascotVisualState.Approval,
            ReducedMotion = true,
        };
        MascotScenes.Prepare(ref approval);
        Vector3 hiddenShell = MascotScenes.BaseColor(MascotMaterial.Shell, approval);
        float hiddenLuma = (0.2126f * hiddenShell.X) + (0.7152f * hiddenShell.Y) + (0.0722f * hiddenShell.Z);
        await Assert.That(hiddenLuma).IsLessThan(0.25f);

        var input = new MascotRenderInput
        {
            Candidate = MascotCandidateId.HermitShell,
            State = MascotVisualState.Idle,
            ReducedMotion = true,
        };
        Vector3 glyphPoint = new(0.030f, 0.006f, 0.250f);
        uint prompt = MascotSdfRenderer.ApplyOverlay(0xFF000000u, true, glyphPoint, glyphPoint, idle, input);
        uint promptRgb = prompt & 0x00FF_FFFFu;
        int red = (int)((promptRgb >> 16) & 0xFFu);
        int green = (int)((promptRgb >> 8) & 0xFFu);
        await Assert.That(red).IsGreaterThan(200);
        await Assert.That(green).IsGreaterThan(180);

        uint[] idlePixels = RenderPixels(MascotCandidateId.HermitShell, MascotVisualState.Idle);
        uint[] approvalPixels = RenderPixels(MascotCandidateId.HermitShell, MascotVisualState.Approval);
        float idleTop = AverageTopHalfLuminance(idlePixels);
        float approvalTop = AverageTopHalfLuminance(approvalPixels);
        await Assert.That(approvalTop).IsGreaterThan(5f);
        await Assert.That(approvalTop).IsLessThan(idleTop * 0.92f);
    }

    [Test]
    public async Task Portopus_ApprovalRetainsCyanHelmetIdentity()
    {
        uint[] idlePixels = RenderPixels(MascotCandidateId.Portopus, MascotVisualState.Idle);
        uint[] approvalPixels = RenderPixels(MascotCandidateId.Portopus, MascotVisualState.Approval);
        int idleTeal = CountTeal(idlePixels);
        int approvalTeal = CountTeal(approvalPixels);
        await Assert.That(idleTeal).IsGreaterThan(20);
        await Assert.That(approvalTeal).IsGreaterThan(20);
        await Assert.That(approvalTeal * 100).IsGreaterThanOrEqualTo(idleTeal * 40);
    }

    private static uint[] RenderPixels(MascotCandidateId candidate, MascotVisualState state)
    {
        var renderer = new MascotHiResRenderer(Width, Height);
        renderer.Render(new MascotHiResScene(
            Candidate: candidate,
            State: state,
            Time: 0f,
            ReducedMotion: true,
            ArtStyle: MascotArtStyle.BalatroArcade));
        ReadOnlySpan<uint> pixels = renderer.Pixels;
        var copy = new uint[pixels.Length];
        pixels.CopyTo(copy);
        return copy;
    }

    private static float AverageTopHalfLuminance(uint[] pixels)
    {
        float sum = 0f;
        int count = 0;
        int half = Height / 2;
        for (int y = 0; y < half; y++)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x++)
            {
                uint argb = pixels[row + x];
                if ((argb >> 24) == 0)
                {
                    continue;
                }

                float r = (argb >> 16) & 0xFFu;
                float g = (argb >> 8) & 0xFFu;
                float b = argb & 0xFFu;
                sum += (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
                count++;
            }
        }

        return count == 0 ? 0f : sum / count;
    }

    private static int CountTeal(uint[] pixels)
    {
        int count = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            uint argb = pixels[i];
            if ((argb >> 24) == 0)
            {
                continue;
            }

            int r = (int)((argb >> 16) & 0xFFu);
            int g = (int)((argb >> 8) & 0xFFu);
            int b = (int)(argb & 0xFFu);
            if (g > 90 && b > 90 && g > r + 20 && b > r + 15)
            {
                count++;
            }
        }

        return count;
    }
}
