using System.Globalization;
using Harbor.Abstractions.Models;

namespace Harbor.Application.Models;

/// <summary>Display projection of one catalogue model for pickers and tables.</summary>
/// <param name="ModelId">Model id as served by the provider.</param>
/// <param name="ProviderId">Owning provider id.</param>
/// <param name="DisplayName">Human-readable model name.</param>
/// <param name="ContextWindow">Maximum input context in tokens.</param>
/// <param name="PriceText">Formatted <c>$in / $out</c> per-million price or <c>$0.00 / $0.00</c>.</param>
/// <param name="IsFree">True when the model is offered at no cost.</param>
/// <param name="IsLocalProvider">True when the provider is local and needs no key.</param>
public sealed record ModelCatalogDisplayRow(
    string ModelId,
    string ProviderId,
    string DisplayName,
    int ContextWindow,
    string PriceText,
    bool IsFree,
    bool IsLocalProvider);

/// <summary>
///     Projects provider-served <see cref="ModelInfo" /> rates into presentation
///     data in the core, so renderers never read the rate table or compute cost.
/// </summary>
public static class ModelCatalogDisplay
{
    /// <summary>Formats a free placeholder and the two published rates for one model.</summary>
    public static ModelCatalogDisplayRow Project(ModelInfo model, bool isLocalProvider)
    {
        ArgumentNullException.ThrowIfNull(model);
        bool isFree = IsFree(model, isLocalProvider);
        string priceText = isFree ? "$0.00 / $0.00" : FormatPrice(model);
        return new ModelCatalogDisplayRow(
            model.Id,
            model.ProviderId,
            model.DisplayName,
            model.ContextWindow,
            priceText,
            isFree,
            isLocalProvider);
    }

    /// <summary>
    ///     A model is free when its provider is local, its id carries the
    ///     <c>:free</c> suffix, or both published input and output prices are zero.
    /// </summary>
    public static bool IsFree(ModelInfo model, bool isLocalProvider)
    {
        ArgumentNullException.ThrowIfNull(model);
        return isLocalProvider
            || model.Id.EndsWith(":free", StringComparison.OrdinalIgnoreCase)
            || (model.Pricing.InputPerMillion == 0m && model.Pricing.OutputPerMillion == 0m);
    }

    /// <summary>Formats the two per-million rates as <c>$in / $out</c>.</summary>
    public static string FormatPrice(ModelInfo model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return "$" + FormatRate(model.Pricing.InputPerMillion)
            + " / $" + FormatRate(model.Pricing.OutputPerMillion);
    }

    private static string FormatRate(decimal rate) =>
        rate.ToString("0.00##", CultureInfo.InvariantCulture);
}
