using Harbor.Logging;

namespace Harbor.Telemetry.Tests;

/// <summary>
///     Process/OS metrics parsing driven by fixture strings, so the Linux
///     /proc and cgroup reader is tested without depending on the host OS.
/// </summary>
[NotInParallel("telemetry")]
public class ProcessMetricsTests
{
    private const string ProcIo = """
        rchar: 123456
        wchar: 7890
        syscr: 42
        syscw: 17
        read_bytes: 4096
        write_bytes: 8192
        cancelled_write_bytes: 0
        majflt: 3
        """;

    private const string ProcStatus = """
        Name:	dotnet
        VmHWM:	   2048 kB
        VmRSS:	   1024 kB
        RssAnon:	    512 kB
        RssFile:	    384 kB
        RssShmem:	    128 kB
        VmSwap:	     64 kB
        Threads:	12
        voluntary_ctxt_switches:	100
        nonvoluntary_ctxt_switches:	7
        """;

    private const string CgroupStat = """
        anon 262144
        file 524288
        kernel 131072
        slab 65536
        slab_reclaimable 32768
        inactive_file 999
        """;

    [Test]
    public async Task LinuxFixtures_ParseAllProcAndCgroupFields()
    {
        var fallback = new ProcessMetricsSnapshot
        {
            HeapBytes = 4096,
            GcAllocatedBytes = 1_000_000,
            GcPauseMilliseconds = 1.5,
            GcGen0Collections = 4,
            GcGen1Collections = 2,
            GcGen2Collections = 1,
            WorkingSetBytes = 1,
            PeakWorkingSetBytes = 2,
            Threads = 3,
        };

        ProcessMetricsSnapshot snapshot = ProcessMetrics.ParseLinux(
            ProcIo,
            ProcStatus,
            "1048576\n",
            "2097152\n",
            "65536\n",
            CgroupStat,
            fallback);

        await Assert.That(snapshot.IoRcharBytes).IsEqualTo(123456L);
        await Assert.That(snapshot.IoWcharBytes).IsEqualTo(7890L);
        await Assert.That(snapshot.IoReadOps).IsEqualTo(42L);
        await Assert.That(snapshot.IoWriteOps).IsEqualTo(17L);
        await Assert.That(snapshot.IoReadBytes).IsEqualTo(4096L);
        await Assert.That(snapshot.IoWriteBytes).IsEqualTo(8192L);
        await Assert.That(snapshot.MajorPageFaults).IsEqualTo(3L);

        await Assert.That(snapshot.WorkingSetBytes).IsEqualTo(1024L * 1024L);
        await Assert.That(snapshot.PeakWorkingSetBytes).IsEqualTo(2048L * 1024L);
        await Assert.That(snapshot.RssAnonBytes).IsEqualTo(512L * 1024L);
        await Assert.That(snapshot.RssFileBytes).IsEqualTo(384L * 1024L);
        await Assert.That(snapshot.SwapBytes).IsEqualTo(64L * 1024L);
        await Assert.That(snapshot.Threads).IsEqualTo(12L);
        await Assert.That(snapshot.ContextSwitchesVoluntary).IsEqualTo(100L);
        await Assert.That(snapshot.ContextSwitchesInvoluntary).IsEqualTo(7L);

        await Assert.That(snapshot.CgroupMemoryCurrentBytes).IsEqualTo(1048576L);
        await Assert.That(snapshot.CgroupMemoryPeakBytes).IsEqualTo(2097152L);
        await Assert.That(snapshot.CgroupMemorySwapBytes).IsEqualTo(65536L);
        await Assert.That(snapshot.CgroupMemoryAnonBytes).IsEqualTo(262144L);
        await Assert.That(snapshot.CgroupMemoryFileBytes).IsEqualTo(524288L);
        await Assert.That(snapshot.CgroupMemoryKernelBytes).IsEqualTo(131072L);
        await Assert.That(snapshot.CgroupMemorySlabBytes).IsEqualTo(65536L);
        await Assert.That(snapshot.CgroupMemoryReclaimableBytes).IsEqualTo(32768L);

        await Assert.That(snapshot.HeapBytes).IsEqualTo(4096L);
        await Assert.That(snapshot.GcAllocatedBytes).IsEqualTo(1_000_000L);
        await Assert.That(snapshot.GcPauseMilliseconds).IsEqualTo(1.5);
        await Assert.That(snapshot.GcGen0Collections).IsEqualTo(4L);
        await Assert.That(snapshot.GcGen1Collections).IsEqualTo(2L);
        await Assert.That(snapshot.GcGen2Collections).IsEqualTo(1L);
    }

    [Test]
    public async Task MalformedFixtures_AreIgnoredWithoutThrowing()
    {
        ProcessMetricsSnapshot snapshot = ProcessMetrics.ParseLinux(
            "read_bytes: nope\nrchar: 42\nunknown: 1\n",
            "VmRSS: ???\nThreads: x\nRssAnon: 12\n",
            "not-a-number",
            null,
            "",
            "anon nope\nfile 9\nextra\nslab_reclaimable 7\n",
            new ProcessMetricsSnapshot { WorkingSetBytes = 55, PeakWorkingSetBytes = 66, Threads = 7 });

        await Assert.That(snapshot.WorkingSetBytes).IsEqualTo(55L);
        await Assert.That(snapshot.PeakWorkingSetBytes).IsEqualTo(66L);
        await Assert.That(snapshot.Threads).IsEqualTo(7L);
        await Assert.That(snapshot.IoReadBytes).IsNull();
        await Assert.That(snapshot.IoRcharBytes).IsEqualTo(42L);
        await Assert.That(snapshot.RssAnonBytes).IsEqualTo(12L * 1024L);
        await Assert.That(snapshot.CgroupMemoryCurrentBytes).IsNull();
        await Assert.That(snapshot.CgroupMemoryPeakBytes).IsNull();
        await Assert.That(snapshot.CgroupMemorySwapBytes).IsNull();
        await Assert.That(snapshot.CgroupMemoryAnonBytes).IsNull();
        await Assert.That(snapshot.CgroupMemoryFileBytes).IsEqualTo(9L);
        await Assert.That(snapshot.CgroupMemoryReclaimableBytes).IsEqualTo(7L);
    }

    [Test]
    public async Task ProcStat_FallbackReportsMajorPageFaults()
    {
        const string stat = "1234 (dot net) S 1 2 3 4 5 6 7 8 9 10 11 12 13 14";
        ProcessMetricsSnapshot snapshot = ProcessMetrics.ParseLinux(
            procIo: null,
            procStatus: null,
            cgroupCurrent: null,
            cgroupPeak: null,
            cgroupSwap: null,
            cgroupStat: null,
            fallback: null,
            procStat: stat);

        await Assert.That(snapshot.MajorPageFaults).IsEqualTo(9L);
    }

    [Test]
    public async Task EmptyAndMissingFixtures_ReturnBaselineOrNulls()
    {
        ProcessMetricsSnapshot snapshot = ProcessMetrics.ParseLinux(null, null, null, null, null, null);
        await Assert.That(snapshot.WorkingSetBytes).IsNull();
        await Assert.That(snapshot.IoReadBytes).IsNull();
        await Assert.That(snapshot.CgroupMemoryCurrentBytes).IsNull();
        await Assert.That(snapshot.HeapBytes).IsNull();
    }

    [Test]
    public async Task Capture_IsFailSafeAndReturnsPortableGcCounters()
    {
        ProcessMetricsSnapshot first = ProcessMetrics.Capture();
        ProcessMetricsSnapshot second = ProcessMetrics.Capture();

        await Assert.That(first.HeapBytes).IsNotNull();
        await Assert.That(first.HeapBytes!.Value).IsGreaterThanOrEqualTo(0L);
        await Assert.That(first.WorkingSetBytes).IsNotNull();
        await Assert.That(first.WorkingSetBytes!.Value).IsGreaterThanOrEqualTo(0L);
        await Assert.That(first.PeakWorkingSetBytes).IsNotNull();
        await Assert.That(first.GcAllocatedBytes).IsNotNull();
        await Assert.That(first.GcAllocatedBytes!.Value).IsGreaterThanOrEqualTo(0L);
        await Assert.That(first.GcPauseMilliseconds).IsNotNull();
        await Assert.That(first.GcGen0Collections).IsNotNull();
        await Assert.That(first.GcGen1Collections).IsNotNull();
        await Assert.That(first.GcGen2Collections).IsNotNull();
        await Assert.That(second.GcAllocatedBytes!.Value).IsGreaterThanOrEqualTo(first.GcAllocatedBytes!.Value);
    }
}
