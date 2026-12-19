using System.Resources;

namespace Harbor.Application.Resources;

internal static class CoreResources
{
    private static readonly ResourceManager Error = new("Harbor.Application.ErrorMessages", typeof(CoreResources).Assembly);

    public static string GetError(string name) => Error.GetString(name) ?? name;
}
