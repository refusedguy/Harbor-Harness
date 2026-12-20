using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Harbor.Logging;

/// <summary>Best-effort process and OS metrics snapshot; unavailable fields are null.</summary>
public sealed record ProcessMetricsSnapshot
{
    /// <summary>Managed heap bytes from <see cref="GC.GetTotalMemory" />.</summary>
    public long? HeapBytes { get; init; }
    /// <summary>Resident working-set bytes.</summary>
    public long? WorkingSetBytes { get; init; }
    /// <summary>Peak resident working-set bytes.</summary>
    public long? PeakWorkingSetBytes { get; init; }
    /// <summary>Private committed bytes reported by the OS process API.</summary>
    public long? PrivateBytes { get; init; }
    /// <summary>Native thread count.</summary>
    public long? Threads { get; init; }
    /// <summary>Anonymous resident bytes from <c>RssAnon</c>.</summary>
    public long? RssAnonBytes { get; init; }
    /// <summary>File-backed resident bytes from <c>RssFile</c>.</summary>
    public long? RssFileBytes { get; init; }
    /// <summary>Swapped-out bytes from <c>VmSwap</c>.</summary>
    public long? SwapBytes { get; init; }
    /// <summary>Storage read bytes from <c>read_bytes</c>.</summary>
    public long? IoReadBytes { get; init; }
    /// <summary>Storage write bytes from <c>write_bytes</c>.</summary>
    public long? IoWriteBytes { get; init; }
    /// <summary>Logical read bytes from <c>rchar</c>.</summary>
    public long? IoRcharBytes { get; init; }
    /// <summary>Logical write bytes from <c>wchar</c>.</summary>
    public long? IoWcharBytes { get; init; }
    /// <summary>Read syscall count from <c>syscr</c>.</summary>
    public long? IoReadOps { get; init; }
    /// <summary>Write syscall count from <c>syscw</c>.</summary>
    public long? IoWriteOps { get; init; }
    /// <summary>Major page faults when reported by the OS.</summary>
    public long? MajorPageFaults { get; init; }
    /// <summary>Voluntary context switches.</summary>
    public long? ContextSwitchesVoluntary { get; init; }
    /// <summary>Involuntary context switches.</summary>
    public long? ContextSwitchesInvoluntary { get; init; }
    /// <summary>Total bytes allocated by the GC since process start.</summary>
    public long? GcAllocatedBytes { get; init; }
    /// <summary>Total GC pause duration in milliseconds.</summary>
    public double? GcPauseMilliseconds { get; init; }
    /// <summary>Gen 0 collection count.</summary>
    public long? GcGen0Collections { get; init; }
    /// <summary>Gen 1 collection count.</summary>
    public long? GcGen1Collections { get; init; }
    /// <summary>Gen 2 collection count.</summary>
    public long? GcGen2Collections { get; init; }
    /// <summary>cgroup v2 <c>memory.current</c> in bytes.</summary>
    public long? CgroupMemoryCurrentBytes { get; init; }
    /// <summary>cgroup v2 <c>memory.peak</c> in bytes.</summary>
    public long? CgroupMemoryPeakBytes { get; init; }
    /// <summary>cgroup v2 <c>memory.swap.current</c> in bytes.</summary>
    public long? CgroupMemorySwapBytes { get; init; }
    /// <summary>cgroup v2 <c>memory.stat</c> <c>anon</c> in bytes.</summary>
    public long? CgroupMemoryAnonBytes { get; init; }
    /// <summary>cgroup v2 <c>memory.stat</c> <c>file</c> in bytes.</summary>
    public long? CgroupMemoryFileBytes { get; init; }
    /// <summary>cgroup v2 <c>memory.stat</c> <c>kernel</c> in bytes.</summary>
    public long? CgroupMemoryKernelBytes { get; init; }
    /// <summary>cgroup v2 <c>memory.stat</c> <c>slab</c> in bytes.</summary>
    public long? CgroupMemorySlabBytes { get; init; }
    /// <summary>cgroup v2 <c>memory.stat</c> reclaimable slab bytes.</summary>
    public long? CgroupMemoryReclaimableBytes { get; init; }
}

/// <summary>
///     Fail-safe process and OS metrics reader. Linux reads bounded <c>/proc/self/io</c>,
///     <c>/proc/self/status</c> and cgroup v2 memory files; every platform gets the GC
///     counters and <see cref="Process" /> fallback. Never throws to callers.
/// </summary>
public static class ProcessMetrics
{
    private const int MaxFileBytes = 64 * 1024;
    private const string CgroupRoot = "/sys/fs/cgroup";

    /// <summary>Capture one snapshot; never throws and returns null fields when unavailable.</summary>
    public static ProcessMetricsSnapshot Capture()
    {
        try
        {
            return CaptureCore();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return new ProcessMetricsSnapshot();
        }
    }

    private static ProcessMetricsSnapshot CaptureCore()
    {
        ProcessMetricsSnapshot portable = CapturePortable();
        if (!OperatingSystem.IsLinux()) return portable;

        string? cgroupDirectory = ResolveCgroupDirectory();
        string? cgroupCurrent = cgroupDirectory is null
            ? null
            : ReadBoundedText(Path.Combine(cgroupDirectory, "memory.current"));
        string? cgroupPeak = cgroupDirectory is null
            ? null
            : ReadBoundedText(Path.Combine(cgroupDirectory, "memory.peak"));
        string? cgroupSwap = cgroupDirectory is null
            ? null
            : ReadBoundedText(Path.Combine(cgroupDirectory, "memory.swap.current"));
        string? cgroupStat = cgroupDirectory is null
            ? null
            : ReadBoundedText(Path.Combine(cgroupDirectory, "memory.stat"));
        return ParseLinux(
            ReadBoundedText("/proc/self/io"),
            ReadBoundedText("/proc/self/status"),
            cgroupCurrent,
            cgroupPeak,
            cgroupSwap,
            cgroupStat,
            portable,
            ReadBoundedText("/proc/self/stat"));
    }

    private static ProcessMetricsSnapshot CapturePortable()
    {
        long? heap = null;
        long? allocated = null;
        double? pauseMs = null;
        long? gen0 = null, gen1 = null, gen2 = null;
        try { heap = GC.GetTotalMemory(forceFullCollection: false); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { }
        try { allocated = GC.GetTotalAllocatedBytes(precise: false); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { }
        try { pauseMs = Math.Round(GC.GetTotalPauseDuration().TotalMilliseconds, 3); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { }
        try
        {
            gen0 = GC.CollectionCount(0);
            gen1 = GC.CollectionCount(1);
            gen2 = GC.CollectionCount(2);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { }

        long? workingSet = null, peakWorkingSet = null, privateBytes = null, threads = null;
        try
        {
            using Process process = Process.GetCurrentProcess();
            workingSet = process.WorkingSet64;
            peakWorkingSet = process.PeakWorkingSet64;
            privateBytes = process.PrivateMemorySize64;
            threads = process.Threads.Count;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { }

        return new ProcessMetricsSnapshot
        {
            HeapBytes = heap,
            WorkingSetBytes = workingSet,
            PeakWorkingSetBytes = peakWorkingSet,
            PrivateBytes = privateBytes,
            Threads = threads,
            GcAllocatedBytes = allocated,
            GcPauseMilliseconds = pauseMs,
            GcGen0Collections = gen0,
            GcGen1Collections = gen1,
            GcGen2Collections = gen2,
        };
    }

    /// <summary>Parse Linux fixture text plus a portable fallback; exposed to telemetry tests.</summary>
    internal static ProcessMetricsSnapshot ParseLinux(
        string? procIo,
        string? procStatus,
        string? cgroupCurrent,
        string? cgroupPeak,
        string? cgroupSwap,
        string? cgroupStat,
        ProcessMetricsSnapshot? fallback = null,
        string? procStat = null)
    {
        ProcessMetricsSnapshot baseline = fallback ?? new ProcessMetricsSnapshot();
        IoFields io = ParseIo(procIo);
        StatusFields status = ParseStatus(procStatus);
        CgroupFields cgroup = ParseCgroup(cgroupCurrent, cgroupPeak, cgroupSwap, cgroupStat);

        return baseline with
        {
            WorkingSetBytes = status.WorkingSetBytes ?? baseline.WorkingSetBytes,
            PeakWorkingSetBytes = status.PeakWorkingSetBytes ?? baseline.PeakWorkingSetBytes,
            Threads = status.Threads ?? baseline.Threads,
            RssAnonBytes = status.RssAnonBytes,
            RssFileBytes = status.RssFileBytes,
            SwapBytes = status.SwapBytes,
            ContextSwitchesVoluntary = status.ContextSwitchesVoluntary,
            ContextSwitchesInvoluntary = status.ContextSwitchesInvoluntary,
            IoReadBytes = io.ReadBytes,
            IoWriteBytes = io.WriteBytes,
            IoRcharBytes = io.RcharBytes,
            IoWcharBytes = io.WcharBytes,
            IoReadOps = io.ReadOps,
            IoWriteOps = io.WriteOps,
            MajorPageFaults = io.MajorPageFaults ?? ParseMajorFaults(procStat),
            CgroupMemoryCurrentBytes = cgroup.CurrentBytes,
            CgroupMemoryPeakBytes = cgroup.PeakBytes,
            CgroupMemorySwapBytes = cgroup.SwapBytes,
            CgroupMemoryAnonBytes = cgroup.AnonBytes,
            CgroupMemoryFileBytes = cgroup.FileBytes,
            CgroupMemoryKernelBytes = cgroup.KernelBytes,
            CgroupMemorySlabBytes = cgroup.SlabBytes,
            CgroupMemoryReclaimableBytes = cgroup.ReclaimableBytes,
        };
    }

    private static string? ResolveCgroupDirectory()
    {
        try
        {
            string? relative = null;
            string? cgroupText = ReadBoundedText("/proc/self/cgroup");
            if (!string.IsNullOrEmpty(cgroupText))
            {
                foreach (ReadOnlySpan<char> rawLine in cgroupText.AsSpan().EnumerateLines())
                {
                    ReadOnlySpan<char> line = rawLine.Trim();
                    if (!line.StartsWith("0::", StringComparison.Ordinal)) continue;
                    relative = line[3..].Trim().TrimStart('/').ToString();
                    break;
                }
            }

            if (!string.IsNullOrEmpty(relative))
            {
                string candidate = Path.Combine(CgroupRoot, relative);
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { }

        try
        {
            return Directory.Exists(CgroupRoot) ? CgroupRoot : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private static string? ReadBoundedText(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1024, FileOptions.SequentialScan);
            byte[] buffer = new byte[Math.Min(MaxFileBytes, 4096)];
            int total = 0;
            while (total < MaxFileBytes)
            {
                int read = stream.Read(buffer, total, Math.Min(buffer.Length - total, MaxFileBytes - total));
                if (read <= 0) break;
                total += read;
                if (total == buffer.Length && buffer.Length < MaxFileBytes)
                {
                    int next = Math.Min(buffer.Length * 2, MaxFileBytes);
                    Array.Resize(ref buffer, next);
                }
            }

            return total == 0 ? null : Encoding.UTF8.GetString(buffer, 0, total);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private static IoFields ParseIo(string? text)
    {
        if (string.IsNullOrEmpty(text)) return default;
        var fields = new IoFields();
        foreach (ReadOnlySpan<char> rawLine in text.AsSpan().EnumerateLines())
        {
            ReadOnlySpan<char> line = rawLine.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            ReadOnlySpan<char> key = line[..colon].Trim();
            ReadOnlySpan<char> value = line[(colon + 1)..].Trim();
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) continue;
            if (key.SequenceEqual("read_bytes")) fields.ReadBytes = parsed;
            else if (key.SequenceEqual("write_bytes")) fields.WriteBytes = parsed;
            else if (key.SequenceEqual("rchar")) fields.RcharBytes = parsed;
            else if (key.SequenceEqual("wchar")) fields.WcharBytes = parsed;
            else if (key.SequenceEqual("syscr")) fields.ReadOps = parsed;
            else if (key.SequenceEqual("syscw")) fields.WriteOps = parsed;
            else if (key.SequenceEqual("majflt")) fields.MajorPageFaults = parsed;
        }

        return fields;
    }

    private static StatusFields ParseStatus(string? text)
    {
        if (string.IsNullOrEmpty(text)) return default;
        var fields = new StatusFields();
        foreach (ReadOnlySpan<char> rawLine in text.AsSpan().EnumerateLines())
        {
            ReadOnlySpan<char> line = rawLine.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            ReadOnlySpan<char> key = line[..colon].Trim();
            ReadOnlySpan<char> value = line[(colon + 1)..].Trim();
            if (key.SequenceEqual("VmRSS")) fields.WorkingSetBytes = ParseKilobytes(value);
            else if (key.SequenceEqual("VmHWM")) fields.PeakWorkingSetBytes = ParseKilobytes(value);
            else if (key.SequenceEqual("RssAnon")) fields.RssAnonBytes = ParseKilobytes(value);
            else if (key.SequenceEqual("RssFile")) fields.RssFileBytes = ParseKilobytes(value);
            else if (key.SequenceEqual("VmSwap")) fields.SwapBytes = ParseKilobytes(value);
            else if (key.SequenceEqual("Threads")) fields.Threads = ParseLong(value);
            else if (key.SequenceEqual("voluntary_ctxt_switches")) fields.ContextSwitchesVoluntary = ParseLong(value);
            else if (key.SequenceEqual("nonvoluntary_ctxt_switches")) fields.ContextSwitchesInvoluntary = ParseLong(value);
        }

        return fields;
    }

    private static CgroupFields ParseCgroup(string? current, string? peak, string? swap, string? stat)
    {
        var fields = new CgroupFields
        {
            CurrentBytes = current is null ? null : ParseLong(current.AsSpan().Trim()),
            PeakBytes = peak is null ? null : ParseLong(peak.AsSpan().Trim()),
            SwapBytes = swap is null ? null : ParseLong(swap.AsSpan().Trim()),
        };
        if (string.IsNullOrEmpty(stat)) return fields;

        foreach (ReadOnlySpan<char> rawLine in stat.AsSpan().EnumerateLines())
        {
            ReadOnlySpan<char> line = rawLine.Trim();
            if (line.IsEmpty) continue;
            int space = line.IndexOfAny(' ', '\t');
            if (space <= 0) continue;
            ReadOnlySpan<char> key = line[..space];
            ReadOnlySpan<char> valueText = line[space..].Trim();
            if (!long.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)) continue;
            if (key.SequenceEqual("anon")) fields.AnonBytes = value;
            else if (key.SequenceEqual("file")) fields.FileBytes = value;
            else if (key.SequenceEqual("kernel")) fields.KernelBytes = value;
            else if (key.SequenceEqual("slab")) fields.SlabBytes = value;
            else if (key.SequenceEqual("slab_reclaimable") || key.SequenceEqual("reclaimable")) fields.ReclaimableBytes = value;
        }

        return fields;
    }

    private static long? ParseKilobytes(ReadOnlySpan<char> value)
    {
        int end = 0;
        while (end < value.Length && !char.IsWhiteSpace(value[end])) end++;
        if (!long.TryParse(value[..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)) return null;
        ReadOnlySpan<char> unit = value[end..].Trim();
        if (unit.IsEmpty || (unit.Length == 2 && (unit[0] is 'k' or 'K') && (unit[1] is 'b' or 'B'))) return number * 1024;
        return number;
    }

    private static long? ParseLong(ReadOnlySpan<char> value)
    {
        int end = 0;
        while (end < value.Length && !char.IsWhiteSpace(value[end])) end++;
        return end > 0 && long.TryParse(value[..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)
            ? number
            : null;
    }

    private static long? ParseMajorFaults(string? stat)
    {
        if (string.IsNullOrEmpty(stat)) return null;
        int close = stat.LastIndexOf(')');
        if (close < 0 || close + 2 >= stat.Length) return null;
        ReadOnlySpan<char> rest = stat.AsSpan(close + 2);
        int field = 0;
        int index = 0;
        while (index < rest.Length)
        {
            while (index < rest.Length && char.IsWhiteSpace(rest[index])) index++;
            int start = index;
            while (index < rest.Length && !char.IsWhiteSpace(rest[index])) index++;
            if (index == start) break;
            if (field == 9)
            {
                return long.TryParse(rest[start..index], NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
                    ? value
                    : null;
            }

            field++;
        }

        return null;
    }

    private struct IoFields
    {
        internal long? ReadBytes, WriteBytes, RcharBytes, WcharBytes, ReadOps, WriteOps, MajorPageFaults;
    }

    private struct StatusFields
    {
        internal long? WorkingSetBytes, PeakWorkingSetBytes, RssAnonBytes, RssFileBytes, SwapBytes, Threads;
        internal long? ContextSwitchesVoluntary, ContextSwitchesInvoluntary;
    }

    private struct CgroupFields
    {
        internal long? CurrentBytes, PeakBytes, SwapBytes, AnonBytes, FileBytes, KernelBytes, SlabBytes, ReclaimableBytes;
    }
}
