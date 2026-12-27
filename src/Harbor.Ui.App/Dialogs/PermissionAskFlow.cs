using System.Text.Json;
using Harbor.Abstractions.Permissions;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Dialogs;

/// <summary>
///     Shared renderer-neutral permission-ask helpers: request description,
///     resolution mapping and the plain/line fallback reply parser. Both the
///     CellForge card asker and the plain asker are thin adapters over this
///     path instead of carrying their own copies.
/// </summary>
public static class PermissionAskFlow
{
    public const int MaxDetailChars = 96;
    public const string PlainPrompt = "[y] allow  [a] always  [n] deny: ";

    /// <summary>One-line request target: rule pattern plus compact JSON args.</summary>
    public static string Describe(PermissionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string args = request.Args.ValueKind is JsonValueKind.Object or JsonValueKind.Array
            ? request.Args.GetRawText()
            : string.Empty;
        args = args.Replace("\n", " ", StringComparison.Ordinal).Replace("  ", " ", StringComparison.Ordinal);
        if (args.Length > MaxDetailChars)
        {
            args = args[..(MaxDetailChars - 1)] + "…";
        }

        return $"{request.Pattern} {args}".Trim();
    }

    /// <summary>Map a coordinator resolution onto the public permission response.</summary>
    public static PermissionResponse Map(ApprovalResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        return resolution switch
        {
            { Approved: true, PersistDecision: true } => new(PermissionAction.Allow, PersistDecision: true),
            { Approved: true } => new(PermissionAction.Allow, false),
            _ => new(PermissionAction.Deny, false),
        };
    }

    /// <summary>Fail-closed mapping for a cancelled/errored wait.</summary>
    public static PermissionResponse Deny() => new(PermissionAction.Deny, false);

    /// <summary>Parse one plain y/a/n reply; anything else denies fail-closed.</summary>
    public static PermissionResponse MapPlainReply(string? answer)
    {
        string reply = (answer ?? string.Empty).Trim();
        if (reply.StartsWith("a", StringComparison.OrdinalIgnoreCase))
        {
            return new PermissionResponse(PermissionAction.Allow, PersistDecision: true);
        }

        if (reply.StartsWith("y", StringComparison.OrdinalIgnoreCase))
        {
            return new PermissionResponse(PermissionAction.Allow, false);
        }

        return Deny();
    }

    /// <summary>One-line plain/mono presentation for the same request.</summary>
    public static string MiniLine(PermissionRequest request, int maxWidth, bool mono = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        return PermissionPresentation.BuildMiniLine(request.Permission, Describe(request), maxWidth: maxWidth, mono: mono);
    }
}
