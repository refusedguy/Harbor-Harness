using System;
using System.Collections.Generic;
using System.Numerics;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Brand v3 art-direction behavior: all five built-in mascots keep distinct
/// silhouettes and state frames, fixed anchors, expressive eyes/stamps, idle
/// micro scenes and bounded geometry under the shared SDF renderer.
/// </summary>
public sealed class MascotArtDirectionTests
{
    private const int Cols = 28;
    private const int Rows = 9;
    private const int SceneRows = Rows - MascotSdfRenderer.WaterRows;

    [Test]
    public async Task AllFiveCandidates_IdleFramesAreDistinct()
    {
        var harness = new Harness();
        var hashes = new HashSet<ulong>();
        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            hashes.Add(harness.Hash((MascotCandidateId)candidate, MascotVisualState.Idle));
        }

        await Assert.That(hashes.Count).IsEqualTo(MascotCandidates.Count);
    }

    [Test]
    public async Task AllFiveCandidates_AllTwentyOneStatesProduceDistinctFrames()
    {
        var harness = new Harness();
        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            var candidateId = (MascotCandidateId)candidate;
            var hashes = new HashSet<ulong>();
            for (int state = 0; state < MascotVisualStateInfo.Count; state++)
            {
                var visualState = (MascotVisualState)state;
                hashes.Add(harness.Hash(candidateId, visualState));
            }

            await Assert.That(hashes.Count)
                .IsEqualTo(MascotVisualStateInfo.Count)
                .Because($"{MascotCandidates.Name(candidateId)} state frames must stay distinct");
        }
    }

    [Test]
    public async Task HarborSeal_ApprovalShowsStamp_AndAbortDives()
    {
        var harness = new Harness();
        Frame idle = harness.Render(MascotCandidateId.HarborSeal, MascotVisualState.Idle);
        Frame approval = harness.Render(MascotCandidateId.HarborSeal, MascotVisualState.Approval);
        Frame abort = harness.Render(MascotCandidateId.HarborSeal, MascotVisualState.Abort);

        await Assert.That(approval.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(abort.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(abort.Hash).IsNotEqualTo(approval.Hash);

        int idleStampArea = CountNonBlank(idle.Cells, 20, 25, 0, 3);
        int approvalStampArea = CountNonBlank(approval.Cells, 20, 25, 0, 3);
        await Assert.That(approvalStampArea).IsGreaterThan(idleStampArea + 4);

        int idleTop = CountNonBlank(idle.Cells, 0, Cols - 1, 0, 2);
        int abortTop = CountNonBlank(abort.Cells, 0, Cols - 1, 0, 2);
        await Assert.That(abortTop).IsLessThan(idleTop);
    }

    [Test]
    public async Task HermitShell_HidesInShell_AndUsesRoundedSpiralInsteadOfStalks()
    {
        var harness = new Harness();
        Frame idle = harness.Render(MascotCandidateId.HermitShell, MascotVisualState.Idle);
        Frame approval = harness.Render(MascotCandidateId.HermitShell, MascotVisualState.Approval);
        Frame error = harness.Render(MascotCandidateId.HermitShell, MascotVisualState.Error);
        Frame abort = harness.Render(MascotCandidateId.HermitShell, MascotVisualState.Abort);

        await Assert.That(approval.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(error.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(abort.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(approval.Hash).IsNotEqualTo(error.Hash);
        await Assert.That(error.Hash).IsNotEqualTo(abort.Hash);

        int visibleCells = CountNonBlank(idle.Cells, 0, Cols - 1, 0, SceneRows - 1);
        int hiddenCells = CountNonBlank(approval.Cells, 0, Cols - 1, 0, SceneRows - 1);
        await Assert.That(visibleCells).IsGreaterThan(0);
        await Assert.That(hiddenCells).IsGreaterThan(0);

        var scene = new MascotSceneParams
        {
            Candidate = MascotCandidateId.HermitShell,
            State = MascotVisualState.Idle,
            ReducedMotion = true,
        };
        MascotScenes.Prepare(ref scene);

        for (int side = -1; side <= 1; side += 2)
        {
            // The old eye-stalk tip position must no longer be eye material.
            _ = MascotScenes.Map(
                new Vector3(side * 0.105f, 0.265f, 0.145f),
                scene,
                out int oldStalkMaterial);
            await Assert.That(oldStalkMaterial is MascotMaterial.EyeStalk or MascotMaterial.EyeGlow).IsFalse();
        }

        // A tilted spiral shell is not mirror-symmetric like the old box/octahedron.
        float right = MascotScenes.Map(new Vector3(0.18f, 0.12f, 0.08f), scene, out _);
        float left = MascotScenes.Map(new Vector3(-0.18f, 0.12f, 0.08f), scene, out _);
        await Assert.That(MathF.Abs(right - left) > 0.004f).IsTrue();
    }

    [Test]
    public async Task BosunCat_SleepCurlsCompact_AndStreamingGogglesReplaceEyes()
    {
        var harness = new Harness();
        Frame idle = harness.Render(MascotCandidateId.BosunCat, MascotVisualState.Idle);
        Frame sleep = harness.Render(MascotCandidateId.BosunCat, MascotVisualState.Sleep);
        Frame streaming = harness.Render(MascotCandidateId.BosunCat, MascotVisualState.Streaming);
        Frame toolBash = harness.Render(MascotCandidateId.BosunCat, MascotVisualState.ToolBash);

        await Assert.That(sleep.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(streaming.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(toolBash.Hash).IsNotEqualTo(idle.Hash);
        await Assert.That(streaming.Hash).IsNotEqualTo(toolBash.Hash);

        int idleTop = TopMostSceneRow(idle.Cells);
        int sleepTop = TopMostSceneRow(sleep.Cells);
        await Assert.That(sleepTop).IsGreaterThanOrEqualTo(idleTop - 1);
        int idleBottom = BottomMostSceneRow(idle.Cells);
        int sleepBottom = BottomMostSceneRow(sleep.Cells);
        await Assert.That(Math.Abs(sleepBottom - idleBottom) <= 1).IsTrue();

        int idleMint = CountCyanCells(idle.Cells, 0, Cols - 1, 0, SceneRows - 1);
        int streamingMint = CountCyanCells(streaming.Cells, 0, Cols - 1, 0, SceneRows - 1);
        int bashMint = CountCyanCells(toolBash.Cells, 0, Cols - 1, 0, SceneRows - 1);
        await Assert.That(streamingMint).IsGreaterThan(idleMint);
        await Assert.That(bashMint).IsGreaterThan(idleMint);
    }

    [Test]
    public async Task Portopus_SubagentsHoldExactlyN_ClampedToEight()
    {
        var harness = new Harness();
        var hashes = new HashSet<ulong>();
        for (int count = 0; count <= 8; count++)
        {
            hashes.Add(harness.Hash(
                MascotCandidateId.Portopus,
                MascotVisualState.Subagents,
                subagents: count));
        }

        await Assert.That(hashes.Count).IsEqualTo(9);
        ulong one = harness.Hash(MascotCandidateId.Portopus, MascotVisualState.Subagents, subagents: 1);
        ulong two = harness.Hash(MascotCandidateId.Portopus, MascotVisualState.Subagents, subagents: 2);
        ulong eight = harness.Hash(MascotCandidateId.Portopus, MascotVisualState.Subagents, subagents: 8);
        ulong twelve = harness.Hash(MascotCandidateId.Portopus, MascotVisualState.Subagents, subagents: 12);
        await Assert.That(one).IsNotEqualTo(two);
        await Assert.That(eight).IsEqualTo(twelve);
    }

    [Test]
    public async Task IdleMicroScenes_AreDistinctAndReducedMotionIsStatic()
    {
        var harness = new Harness();
        float[] starts = [0f, 18f, 40f, 56f];
        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            var candidateId = (MascotCandidateId)candidate;
            var hashes = new HashSet<ulong>();
            for (int micro = 0; micro < MascotEngine.IdleMicroSceneCount; micro++)
            {
                hashes.Add(harness.Hash(
                    candidateId,
                    MascotVisualState.Idle,
                    time: starts[micro] + 1.0f,
                    reduced: false,
                    micro: micro));
            }

            await Assert.That(hashes.Count)
                .IsEqualTo(MascotEngine.IdleMicroSceneCount)
                .Because($"{MascotCandidates.Name(candidateId)} idle micro scenes must read differently");

            ulong first = harness.Hash(candidateId, MascotVisualState.Idle, time: 0f, reduced: true);
            ulong later = harness.Hash(candidateId, MascotVisualState.Idle, time: 137.5f, reduced: true);
            ulong again = harness.Hash(candidateId, MascotVisualState.Idle, time: 137.5f, reduced: true);
            await Assert.That(later).IsEqualTo(first);
            await Assert.That(again).IsEqualTo(first);
        }
    }

    [Test]
    public async Task Transform_KeepsFixedAnchorAndWaterlinePivot()
    {
        MascotVisualState[] states =
        [
            MascotVisualState.Idle,
            MascotVisualState.Compacting,
            MascotVisualState.Subagents,
            MascotVisualState.Approval,
            MascotVisualState.Error,
            MascotVisualState.Sleep,
            MascotVisualState.Boop,
            MascotVisualState.UserTyping,
            MascotVisualState.Undo,
        ];

        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            var candidateId = (MascotCandidateId)candidate;
            foreach (MascotVisualState state in states)
            {
                var scene = new MascotSceneParams
                {
                    Candidate = candidateId,
                    State = state,
                    ReducedMotion = true,
                };
                MascotScenes.Prepare(ref scene);
                await Assert.That(scene.Tilt).IsEqualTo(0f);
                await Assert.That(MathF.Abs(scene.OffsetY) <= 0.03f).IsTrue();

                Vector3 left = MascotScenes.ToModel(new Vector3(-0.42f, 0.10f, 0f), scene);
                Vector3 right = MascotScenes.ToModel(new Vector3(0.42f, 0.10f, 0f), scene);
                await Assert.That(MathF.Abs(left.X + right.X) < 1e-4f).IsTrue();

                Vector3 axis = MascotScenes.ToModel(new Vector3(0f, 0.10f, 0f), scene);
                await Assert.That(MathF.Abs(axis.X) < 1e-5f).IsTrue();
            }

            var squashed = new MascotSceneParams
            {
                Candidate = candidateId,
                State = MascotVisualState.Idle,
                Squash = 0.40f,
                ReducedMotion = true,
            };
            MascotScenes.Prepare(ref squashed);
            Vector3 pivot = MascotScenes.ToModel(
                new Vector3(0f, MascotScenes.WorldPivotY, 0f),
                squashed);
            await Assert.That(MathF.Abs(pivot.Y - MascotScenes.WorldPivotY) < 1e-4f).IsTrue();
            await Assert.That(MathF.Abs(pivot.X) < 1e-5f).IsTrue();
        }
    }

    [Test]
    public async Task DealWithItGlasses_OverlayAllFiveCandidates()
    {
        var harness = new Harness();
        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            var candidateId = (MascotCandidateId)candidate;
            ulong plain = harness.Hash(candidateId, MascotVisualState.Idle);
            ulong glasses = harness.Hash(candidateId, MascotVisualState.Idle, glasses: true);
            await Assert.That(glasses)
                .IsNotEqualTo(plain)
                .Because($"{MascotCandidates.Name(candidateId)} must show the glasses overlay");
        }
    }

    [Test]
    public async Task Geometry_StaysFiniteBoundedAndInsideSafeMargins()
    {
        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            var candidateId = (MascotCandidateId)candidate;
            for (int state = 0; state < MascotVisualStateInfo.Count; state++)
            {
                var scene = new MascotSceneParams
                {
                    Candidate = candidateId,
                    State = (MascotVisualState)state,
                    ReducedMotion = true,
                };
                MascotScenes.Prepare(ref scene);

                Vector3[] probes =
                [
                    new Vector3(0f, 0.10f, 0.10f),
                    new Vector3(0.20f, 0.18f, 0.20f),
                    new Vector3(-0.28f, -0.18f, 0.02f),
                ];
                for (int i = 0; i < probes.Length; i++)
                {
                    float distance = MascotScenes.Map(probes[i], scene, out _);
                    await Assert.That(float.IsFinite(distance)).IsTrue();
                    await Assert.That(distance > -1.5f && distance < 4f).IsTrue();
                }
            }

            var idle = new MascotSceneParams
            {
                Candidate = candidateId,
                State = MascotVisualState.Idle,
                ReducedMotion = true,
            };
            MascotScenes.Prepare(ref idle);
            for (int step = 0; step <= 6; step++)
            {
                float y = -0.30f + (step * 0.10f);
                for (int side = -1; side <= 1; side += 2)
                {
                    float sideDistance = MascotScenes.Map(new Vector3(side * 0.66f, y, 0.05f), idle, out _);
                    await Assert.That(float.IsFinite(sideDistance)).IsTrue();
                    await Assert.That(sideDistance > 0f).IsTrue();
                }
            }

            for (int step = 0; step <= 8; step++)
            {
                float x = -0.60f + (step * 0.15f);
                float topDistance = MascotScenes.Map(new Vector3(x, 0.342f, 0.05f), idle, out _);
                await Assert.That(float.IsFinite(topDistance)).IsTrue();
                await Assert.That(topDistance > 0f).IsTrue();
            }
        }
    }

    private sealed class Harness
    {
        private readonly MascotSdfRenderer _renderer = new(Cols, Rows, MascotColorMode.TrueColor);
        private readonly MascotParticleSystem _particles = new();

        public ulong Hash(
            MascotCandidateId candidate,
            MascotVisualState state = MascotVisualState.Idle,
            float time = 0f,
            bool reduced = true,
            int micro = 0,
            int subagents = 0,
            int tools = 0,
            float lookX = 0f,
            float lookY = 0f,
            bool glasses = false)
        {
            var input = new MascotRenderInput
            {
                Candidate = candidate,
                State = state,
                ColorMode = MascotColorMode.TrueColor,
                Time = time,
                LookX = lookX,
                LookY = lookY,
                ActiveTools = tools,
                ActiveSubagents = subagents,
                ReducedMotion = reduced,
                IdleMicroScene = micro,
                GlassesActive = glasses,
                GlassesSlide = glasses ? 1f : 0f,
            };
            _renderer.Render(input, _particles);
            return _renderer.FrameHash;
        }

        public Frame Render(
            MascotCandidateId candidate,
            MascotVisualState state = MascotVisualState.Idle,
            float time = 0f,
            bool reduced = true,
            int micro = 0,
            int subagents = 0,
            float lookX = 0f,
            float lookY = 0f)
        {
            var input = new MascotRenderInput
            {
                Candidate = candidate,
                State = state,
                ColorMode = MascotColorMode.TrueColor,
                Time = time,
                LookX = lookX,
                LookY = lookY,
                ActiveSubagents = subagents,
                ReducedMotion = reduced,
                IdleMicroScene = micro,
            };
            _renderer.Render(input, _particles);
            ulong hash = _renderer.FrameHash;
            var cells = new MascotCell[_renderer.Cells.Length];
            _renderer.Cells.CopyTo(cells);
            return new Frame(hash, cells);
        }
    }

    private readonly record struct Frame(ulong Hash, MascotCell[] Cells);

    private static bool IsNonBlank(MascotCell cell) =>
        cell.Rune != MascotCell.Space || !cell.Fg.IsDefault || !cell.Bg.IsDefault;

    private static int CountNonBlank(MascotCell[] cells, int minCol, int maxCol, int minRow, int maxRow)
    {
        int count = 0;
        for (int row = minRow; row <= maxRow; row++)
        {
            for (int col = minCol; col <= maxCol; col++)
            {
                if (IsNonBlank(cells[(row * Cols) + col]))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static int TopMostSceneRow(MascotCell[] cells)
    {
        for (int row = 0; row < SceneRows; row++)
        {
            for (int col = 0; col < Cols; col++)
            {
                if (IsNonBlank(cells[(row * Cols) + col]))
                {
                    return row;
                }
            }
        }

        return SceneRows;
    }

    private static int BottomMostSceneRow(MascotCell[] cells)
    {
        for (int row = SceneRows - 1; row >= 0; row--)
        {
            for (int col = 0; col < Cols; col++)
            {
                if (IsNonBlank(cells[(row * Cols) + col]))
                {
                    return row;
                }
            }
        }

        return -1;
    }

    private static int CountCyanCells(MascotCell[] cells, int minCol, int maxCol, int minRow, int maxRow)
    {
        int count = 0;
        for (int row = minRow; row <= maxRow; row++)
        {
            for (int col = minCol; col <= maxCol; col++)
            {
                MascotCell cell = cells[(row * Cols) + col];
                if (IsCyan(cell.Fg) || IsCyan(cell.Bg))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static bool IsCyan(MascotColor color)
    {
        if (!color.IsRgb)
        {
            return false;
        }

        (byte r, byte g, byte b) = color.RgbChannels;
        return g > 100 && b > 100 && g > r + 25 && b > r + 20;
    }
}
