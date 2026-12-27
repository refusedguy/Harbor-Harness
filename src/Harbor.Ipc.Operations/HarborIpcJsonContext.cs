using System.Text.Json.Serialization;
using Harbor.Abstractions.Permissions;

namespace Harbor.Ipc.Operations;

/// <summary>
///     AOT-safe JSON context for the permission map carried in
///     <see cref="HarborSettings.PermissionsJson" />. Uses the same shape the
///     daemon config store persists under <c>permissions</c>.
/// </summary>
[JsonSerializable(typeof(Dictionary<string, List<PermissionRule>>))]
internal sealed partial class HarborIpcJsonContext : JsonSerializerContext
{
}
