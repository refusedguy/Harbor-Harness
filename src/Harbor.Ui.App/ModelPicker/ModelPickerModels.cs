using System.Globalization;

namespace Harbor.Ui.App.ModelPicker;

/// <summary>Loading phase of the unified model picker.</summary>
public enum ModelPickerPhase : byte
{
    /// <summary>The catalogue request is in flight.</summary>
    Loading,

    /// <summary>The catalogue loaded and can be filtered.</summary>
    Ready,

    /// <summary>The catalogue request failed; the host can retry.</summary>
    Error,
}

/// <summary>Which model slice the provider rail currently shows.</summary>
public enum ModelPickerScope : byte
{
    /// <summary>All providers.</summary>
    All,

    /// <summary>Providers whose models were selected most recently.</summary>
    Recent,

    /// <summary>Providers marked as favorites by the host.</summary>
    Favorites,

    /// <summary>One provider selected from the rail.</summary>
    Provider,
}

/// <summary>One provider rail entry supplied to the picker.</summary>
/// <param name="Id">Stable provider id.</param>
/// <param name="DisplayName">Human-readable provider name.</param>
/// <param name="RequiresApiKey">Whether the provider needs an API key.</param>
/// <param name="HasApiKey">Whether a key is present in config or the environment.</param>
/// <param name="IsLocal">Whether the provider runs locally and needs no key.</param>
public sealed record ModelPickerProviderInfo(
    string Id,
    string DisplayName,
    bool RequiresApiKey = true,
    bool HasApiKey = true,
    bool IsLocal = false);

/// <summary>One model row supplied to the picker.</summary>
/// <param name="ModelId">Model id as returned by the provider.</param>
/// <param name="ProviderId">Owning provider id.</param>
/// <param name="DisplayName">Human-readable model name.</param>
/// <param name="ContextWindow">Maximum input context in tokens.</param>
/// <param name="PriceText">Preformatted per-million price projected by the core.</param>
/// <param name="IsFree">True when the core classified the row as free.</param>
/// <param name="IsLocalProvider">True for a key-less local provider.</param>
public sealed record ModelPickerModel(
    string ModelId,
    string ProviderId,
    string DisplayName,
    int ContextWindow,
    string PriceText,
    bool IsFree,
    bool IsLocalProvider = false)
{
    /// <summary>Provider-qualified model id.</summary>
    public string CanonicalId => ProviderId + "/" + ModelId;
}

/// <summary>Display formatting shared by the picker and its tests.</summary>
public static class ModelPickerFormat
{
    /// <summary>Formats a context window as a compact token count (for example <c>128k</c> or <c>1M</c>).</summary>
    public static string FormatContextWindow(int tokens)
    {
        if (tokens <= 0)
        {
            return "-";
        }

        if (tokens >= 1_000_000)
        {
            double millions = tokens / 1_000_000.0;
            return millions.ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }

        long thousands = (tokens + 500L) / 1000L;
        if (thousands >= 1000)
        {
            double millions = thousands / 1000.0;
            return millions.ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }

        if (thousands > 0)
        {
            return thousands.ToString(CultureInfo.InvariantCulture) + "k";
        }

        return tokens.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>One catalog row with preformatted display columns and search text.</summary>
/// <param name="Model">The underlying model row.</param>
/// <param name="DisplayName">Fallback display name (model id when blank).</param>
/// <param name="SearchText">Name, id and provider text scored by fuzzy search.</param>
/// <param name="ContextText">Formatted context window column.</param>
/// <param name="PriceText">Formatted per-million price column.</param>
/// <param name="IsFree">True when the row is free.</param>
/// <param name="AccessText">Access column label (<c>FREE</c> or <c>paid</c>).</param>
public sealed record ModelPickerEntry(
    ModelPickerModel Model,
    string DisplayName,
    string SearchText,
    string ContextText,
    string PriceText,
    bool IsFree,
    string AccessText)
{
    /// <summary>Project one model row into its display columns.</summary>
    public static ModelPickerEntry FromModel(ModelPickerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        string displayName = string.IsNullOrWhiteSpace(model.DisplayName) ? model.ModelId : model.DisplayName;
        return new ModelPickerEntry(
            model,
            displayName,
            displayName + " " + model.ModelId + " " + model.ProviderId,
            ModelPickerFormat.FormatContextWindow(model.ContextWindow),
            string.IsNullOrWhiteSpace(model.PriceText) ? "$0.00 / $0.00" : model.PriceText,
            model.IsFree,
            model.IsFree ? "FREE" : "paid");
    }
}

/// <summary>Kind of provider rail entry.</summary>
public enum ModelPickerRailKind : byte
{
    /// <summary>All providers.</summary>
    All,

    /// <summary>Providers selected most recently.</summary>
    Recent,

    /// <summary>Favorite providers.</summary>
    Favorites,

    /// <summary>One provider.</summary>
    Provider,
}

/// <summary>One row on the provider rail.</summary>
/// <param name="Kind">Rail scope kind.</param>
/// <param name="ProviderId">Provider id for provider rows; empty otherwise.</param>
/// <param name="Label">Visible label.</param>
/// <param name="Count">Number of models in this rail scope.</param>
public sealed record ModelPickerRailItem(ModelPickerRailKind Kind, string ProviderId, string Label, int Count);
