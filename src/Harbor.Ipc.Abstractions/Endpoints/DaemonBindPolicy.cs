using System.Collections.Frozen;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CSharpFunctionalExtensions;

namespace Harbor.Ipc.Protocol;

// Issue #175 (OCP — string switch instead of Strategy): listen-address
// resolution is one strategy per id, resolved via a FrozenDictionary.
// A new listen target = a new IBindAddressStrategy — the failure text
// for unknown ids stays in one place.

/// <summary>
///     Bind-address strategy for one <c>HARBOR_LISTEN</c> id.
/// </summary>
public interface IBindAddressStrategy
{
    /// <summary>Canonical listen id (lowercase), as spelled in <c>HARBOR_LISTEN</c>.</summary>
    string ListenId { get; }

    /// <summary>Resolve the TCP bind address for this listen policy.</summary>
    Result<IPAddress> Resolve();
}

/// <summary>Loopback-only listener (<c>HARBOR_LISTEN=loopback</c>).</summary>
public sealed class LoopbackBindAddressStrategy : IBindAddressStrategy
{
    /// <inheritdoc />
    public string ListenId => "loopback";

    /// <inheritdoc />
    public Result<IPAddress> Resolve() => Result.Success(IPAddress.Loopback);
}

/// <summary>All-interfaces listener (<c>HARBOR_LISTEN=all</c>).</summary>
public sealed class AllBindAddressStrategy : IBindAddressStrategy
{
    /// <inheritdoc />
    public string ListenId => "all";

    /// <inheritdoc />
    public Result<IPAddress> Resolve() => Result.Success(IPAddress.Any);
}

/// <summary>Tailscale-interface listener (<c>HARBOR_LISTEN=tailscale0</c>).</summary>
public sealed class TailscaleBindAddressStrategy : IBindAddressStrategy
{
    /// <inheritdoc />
    public string ListenId => "tailscale0";

    /// <inheritdoc />
    public Result<IPAddress> Resolve()
    {
        IPAddress? ts = DaemonBindPolicy.FindTailscaleAddress();
        return ts is not null
            ? Result.Success(ts)
            : Result.Failure<IPAddress>(
                "listenOn=tailscale0 but no Tailscale interface with a 100.64/10 address was found. " +
                "Is 'tailscale up' running on this machine?");
    }
}

/// <summary>
///     Daemon listen policy: which interface(s) the IPC listener binds.
///     Resolved from <c>HARBOR_LISTEN</c> (or hosts.json-style config):
///     <c>uds</c> (default, local only) | <c>loopback</c> | <c>tailscale0</c>
///     | <c>all</c>.
/// </summary>
public static class DaemonBindPolicy
{
    /// <summary>Default TCP port when a networked listener is configured.</summary>
    public const int DefaultPort = HostsCatalog.DefaultPort;

    private static readonly FrozenDictionary<string, IBindAddressStrategy> BindStrategies =
        new IBindAddressStrategy[]
        {
            new LoopbackBindAddressStrategy(),
            new AllBindAddressStrategy(),
            new TailscaleBindAddressStrategy(),
        }.ToFrozenDictionary(s => s.ListenId, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Resolve the TCP bind address for a networked listen policy.
    /// </summary>
    /// <param name="listenOn">uds | loopback | tailscale0 | all (case-insensitive).</param>
    public static Result<IPAddress> ResolveBindAddress(string? listenOn)
    {
        string key = listenOn?.Trim() ?? string.Empty;
        if (BindStrategies.TryGetValue(key, out IBindAddressStrategy? strategy))
        {
            return strategy.Resolve();
        }

        return Result.Failure<IPAddress>(
            $"Unknown HARBOR_LISTEN value '{listenOn}'. Expected: uds | loopback | tailscale0 | all.");
    }

    /// <summary>True when the address is inside the Tailscale CGNAT range 100.64.0.0/10.</summary>
    public static bool IsTailscaleAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        // 100.64.0.0/10 → first 10 bits: 0110010 0xx
        return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    /// <summary>True for RFC1918 private addresses (LAN).</summary>
    public static bool IsPrivateLanAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10
               || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
               || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>
    ///     The machine's Tailscale unicast address (100.64/10), if the
    ///     interface is up. Scans by CGNAT range — name-agnostic across
    ///     platforms (tailscale0 on Linux, "Tailscale" adapters elsewhere).
    /// </summary>
    public static IPAddress? FindTailscaleAddress()
    {
        foreach (var nic in UpIpv4Interfaces())
        {
            foreach (var addr in nic.Addresses)
            {
                if (IsTailscaleAddress(addr)) return addr;
            }
        }

        return null;
    }

    /// <summary>All IPv4 unicast addresses of operational non-loopback interfaces.</summary>
    public static IReadOnlyList<IPAddress> LanAddresses()
    {
        var result = new List<IPAddress>();
        foreach (var (_, addresses) in UpIpv4Interfaces())
        {
            foreach (var addr in addresses)
            {
                if (!IPAddress.IsLoopback(addr) && IsPrivateLanAddress(addr)) result.Add(addr);
            }
        }

        return result;
    }

    /// <summary>
    ///     The address a daemon should ADVERTISE to peers (pairing QR,
    ///     hosts.json hints): tailscale (reachable from anywhere in the
    ///     tailnet, never from the internet) beats LAN beats loopback.
    ///     Null when the machine has no non-loopback IPv4 address.
    /// </summary>
    public static IPAddress? SelectAdvertiseAddress()
    {
        // 1. Tailscale first: 100.64/10 wins even when eth0/wlan0 also exist.
        var ts = FindTailscaleAddress();
        if (ts is not null) return ts;

        // 2. First RFC1918 LAN address.
        var lan = LanAddresses();
        if (lan.Count > 0) return lan[0];

        // 3. Loopback — same-machine clients only.
        return NetworkInterface.GetAllNetworkInterfaces().Length > 0 ? IPAddress.Loopback : null;
    }

    private static IEnumerable<(string Name, IReadOnlyList<IPAddress> Addresses)> UpIpv4Interfaces()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            var addresses = new List<IPAddress>();
            foreach (var info in nic.GetIPProperties().UnicastAddresses)
            {
                if (info.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(info.Address))
                {
                    addresses.Add(info.Address);
                }
            }

            if (addresses.Count > 0) yield return (nic.Name, addresses);
        }
    }}

/// <summary>
///     The daemon's pre-shared key store: <c>~/.harbor/daemon.psk</c>.
///     The key is the second authentication factor for networked listeners
///     (defence in depth even inside a tailnet) and travels to clients via
///     QR pairing. Validation semantics mirror
///     <c>Harbor.Transport.Remote.PsAuthHandler.Validate</c> — constant-time.
/// </summary>
public static class PskStore
{
    /// <summary>Default key file location: <c>~/.harbor/daemon.psk</c>.</summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".harbor", "daemon.psk");

    /// <summary>Generate a fresh 256-bit base64 PSK (same shape as PsAuthHandler.GeneratePsk).</summary>
    public static string Generate()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes);
    }

    private const UnixFileMode RestrictedPskMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Load the PSK from <paramref name="path"/>. Missing file → failure (callers decide policy).</summary>
    public static Result<string> Load(string path)
    {
        try
        {
            if (!Path.Exists(path))
            {
                return Result.Failure<string>($"No PSK file at {path}.");
            }

            string key = File.ReadAllText(path).Trim();
            return key.Length == 0
                ? Result.Failure<string>($"PSK file at {path} is empty.")
                : Result.Success(key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Result.Failure<string>($"Cannot read PSK file ({path}): {ex.Message}");
        }
    }

    /// <summary>
    ///     Persist a PSK atomically: write a temp sibling restricted from
    ///     creation (0600 on POSIX) and rename it over the destination, so no
    ///     world-readable window exists at the final path.
    /// </summary>
    public static Result Save(string path, string psk)
    {
        string temporaryPath = string.Empty;
        try
        {
            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath)!;
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = RestrictedPskMode;
            }

            using (var stream = new FileStream(temporaryPath, options))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(psk);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporaryPath, RestrictedPskMode);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
            temporaryPath = string.Empty;
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (temporaryPath.Length > 0)
            {
                try { File.Delete(temporaryPath); }
                catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    _ = cleanupEx.Message;
                }
            }

            return Result.Failure($"Cannot write PSK file ({path}): {ex.Message}");
        }
    }

    /// <summary>
    ///     Load the PSK; only when the file is genuinely absent on first daemon
    ///     run generate one and persist it so pairing stays stable across
    ///     restarts. Empty or unreadable files fail loudly instead of being
    ///     overwritten.
    /// </summary>
    public static Result<string> LoadOrBootstrap(string path)
    {
        if (Path.Exists(path))
        {
            return Load(path);
        }

        string generated = Generate();
        Result saved = Save(path, generated);
        return saved.IsSuccess
            ? Result.Success(generated)
            : Result.Failure<string>($"Cannot bootstrap PSK file at {path}: {saved.Error}");
    }

    /// <summary>
    ///     Constant-time comparison of a provided key against the expected
    ///     one. Mirrors PsAuthHandler.Validate; duplicated here so the IPC
    ///     stack does not take an ASP.NET FrameworkReference dependency.
    /// </summary>
    public static bool Matches(string? provided, string expected)
        => !string.IsNullOrEmpty(provided) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected));
}
