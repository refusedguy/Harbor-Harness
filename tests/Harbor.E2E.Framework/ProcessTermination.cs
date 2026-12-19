using System.Diagnostics;

namespace Harbor.E2E.Framework;

internal static class ProcessTermination
{
    public static Task StopAsync(Process? process)
    {
        if (process is { HasExited: false } p)
        {
            try { p.Kill(entireProcessTree: true); }
            catch
            { /* ignore */
            }
            try { p.WaitForExit(2000); }
            catch
            { /* ignore */
            }
        }
        return Task.CompletedTask;
    }
}
