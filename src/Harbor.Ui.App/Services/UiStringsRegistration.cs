using Harbor.Ui.App.Strings;
using Harbor.Ui.Framework.Strings;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Ui.App.Services;

/// <summary>
///     Composition-root seam for the UI string catalogue (issue #1573):
///     <c>services.AddUiStrings()</c> registers <see cref="IUiStrings" /> as one
///     singleton per host, so migrated call sites resolve locale + lookups
///     through DI instead of the static <c>UiStrings</c> process-global.
/// </summary>
/// <remarks>
///     Hosted beside the catalogue in <c>Harbor.Ui.App</c>: hosts compose
///     through the application layer without binding the generic
///     <c>Harbor.Ui.Framework.Abstractions</c> contracts directly.
/// </remarks>
public static class UiStringsRegistration
{
    /// <summary>
    ///     Registers the catalogue as one singleton under
    ///     <see cref="IUiStrings" />. A root that needs a pinned fake registers
    ///     <see cref="IUiStrings" /> itself before this call
    ///     (<c>AddSingleton&lt;IUiStrings&gt;(new UiStringsCatalog("ru"))</c>).
    /// </summary>
    public static IServiceCollection AddUiStrings(this IServiceCollection services) =>
        services.AddSingleton<IUiStrings, UiStringsCatalog>();
}
