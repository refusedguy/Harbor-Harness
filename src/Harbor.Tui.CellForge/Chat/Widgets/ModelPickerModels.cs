using System.Globalization;

namespace Harbor.Tui.CellForge.Widgets;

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

/// <summary>One model row supplied to <see cref="ModelPickerOverlay" />.</summary>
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
internal sealed class ModelPickerEntry
{
    internal ModelPickerEntry(ModelPickerModel model)
    {
        Model = model;
        DisplayName = string.IsNullOrWhiteSpace(model.DisplayName) ? model.ModelId : model.DisplayName;
        SearchText = DisplayName + " " + model.ModelId + " " + model.ProviderId;
        ContextText = ModelPickerFormat.FormatContextWindow(model.ContextWindow);
        PriceText = string.IsNullOrWhiteSpace(model.PriceText) ? "$0.00 / $0.00" : model.PriceText;
        IsFree = model.IsFree;
        AccessText = IsFree ? "FREE" : "paid";
    }

    internal ModelPickerModel Model { get; }
    internal string DisplayName { get; }
    internal string SearchText { get; }
    internal string ContextText { get; }
    internal string PriceText { get; }
    internal bool IsFree { get; }
    internal string AccessText { get; }
}

internal enum ModelPickerRailKind : byte
{
    All,
    Recent,
    Favorites,
    Provider,
}

internal sealed record ModelPickerRailItem(ModelPickerRailKind Kind, string ProviderId, string Label, int Count);
