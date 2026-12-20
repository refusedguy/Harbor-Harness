using System.Diagnostics;
using Harbor.Abstractions.Permissions;
using Harbor.TestKit;
using TUnit.Core;

namespace Harbor.Abstractions.Tests;

// PermissionEvaluateAllocationGates — #97 hot-path leftovers:
// PermissionRuleset.Evaluate used to allocate a List<IArgSafetyPolicy> whenever a
// policy applied, and BashArgMatcher allocated lists, builders and token strings
// for every bash evaluation. The builtin policy set has two entries, so the
// applicable-policy set now lives in four inline slots, and the unquoted bash
// path tokenizes spans without allocating.
//
// GATE (PerfGate per-unit budget, #1747/#1948):
//   bytes per Evaluate call    <= budget   (machine-independent, HARD)
//   probe units per Evaluate   reported    (no CPU budget: the byte branch is the contract)
//
// The destructive bash deny and the default read allow are EXACT ZERO: neither
// path needs any heap object once the policy set and the unquoted matcher are
// allocation-free. The safe bash allow path still materializes the deny-target
// strings, so its budget is a tight constant well below the old list+builder
// chain. The time branch is deliberately unbounded (reported only): these
// evaluations are sub-microsecond and wall-clock noise on a shared runner would
// decide nothing.
[NotInParallel]
public sealed class PermissionEvaluateAllocationGates
{
    private const int CallsPerLeg = 100_000;

    /// <summary>
    ///     Safe bash Evaluate still returns deny-match target strings; keep its
    ///     per-call allocation tight against the pre-fix policy-list + matcher
    ///     chain.
    /// </summary>
    private const long MaxBytesPerBashAllow = 400;

    private enum Subject
    {
        DestructiveBashDeny,
        ReadAllow,
        SafeBashAllow,
    }

    private static PerfGateLeg DriveEvaluate(Subject subject, int calls)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++)
        {
            PermissionAction action = subject switch
            {
                Subject.DestructiveBashDeny => PermissionRuleset.Default.Evaluate("bash", "rm -rf /"),
                Subject.ReadAllow => PermissionRuleset.Default.Evaluate("read", "README.md"),
                _ => PermissionRuleset.Default.Evaluate("bash", "ls -la"),
            };

            PermissionAction expected = subject == Subject.ReadAllow
                ? PermissionAction.Allow
                : subject == Subject.DestructiveBashDeny
                    ? PermissionAction.Deny
                    : PermissionAction.Allow;
            if (action != expected)
                throw new InvalidOperationException($"Gate measured the wrong action for {subject}.");
        }

        long elapsed = Stopwatch.GetTimestamp() - started;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        return new PerfGateLeg(elapsed * 1000.0 / Stopwatch.Frequency, allocated);
    }

    private static async Task<PerfGateResult> MeasureAsync(
        string label,
        Subject subject,
        long maxBytesPerUnit,
        bool requirePositiveBytes)
    {
        PerfGateResult result = await PerfGate.MeasureAsync(
            work: calls => Task.FromResult(DriveEvaluate(subject, calls)),
            units: CallsPerLeg,
            options: new PerfGateOptions
            {
                Label = label,
                MaxBytesPerUnit = maxBytesPerUnit,
                RequirePositiveBytes = requirePositiveBytes,
            });
        await result.AssertWithinBudgetsAsync(label);
        return result;
    }

    [Test]
    [Timeout(240_000)]
    public async Task DefaultEvaluate_PerCallAllocations_StayWithinBudgets()
    {
        PerfGateResult deny = await MeasureAsync(
            "permission-evaluate-bash-deny", Subject.DestructiveBashDeny, 0, requirePositiveBytes: false);
        await Assert.That(deny.BytesPerUnit).IsEqualTo(0.0)
            .Because("destructive bash deny must take the span/static pre-evaluate path without allocating; measured "
                     + deny.BytesPerUnit + " B per Evaluate call.");

        PerfGateResult read = await MeasureAsync(
            "permission-evaluate-read-allow", Subject.ReadAllow, 0, requirePositiveBytes: false);
        await Assert.That(read.BytesPerUnit).IsEqualTo(0.0)
            .Because("the builtin path-guard policy must not allocate a policy list on the default allow path; measured "
                     + read.BytesPerUnit + " B per Evaluate call.");

        _ = await MeasureAsync(
            "permission-evaluate-bash-allow", Subject.SafeBashAllow, MaxBytesPerBashAllow, requirePositiveBytes: true);
    }
}
