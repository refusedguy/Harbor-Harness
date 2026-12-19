using System;

namespace Harbor.Abstractions.Contracts;

/// <summary>
///     Marks a concrete <see cref="Harbor.Terminal.Abstractions.ITuiRenderer" /> implementation with the
///     backend id it serves. The <c>RendererAdapterGenerator</c> that used to read this
///     marker and emit a <c>*Adapter</c> partial class was retired in Wave 2 — nothing in
///     the tree called the generated members — so the attribute is today only the
///     declaration of a renderer's backend, and it stays because it is published API.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class TuiRendererAttribute : Attribute
{
    /// <summary>
    ///     Gets or sets the backend kind identifying the output strategy
    ///     (e.g. "ansi", "plain", "cellforge").
    /// </summary>
    public string Backend { get; set; } = string.Empty;

    /// <summary>
    ///     Gets or sets the fully-qualified name of the context class that
    ///     implements <see cref="Harbor.Terminal.Abstractions.ITuiRenderContext" />.
    ///     Defaults to the annotated class's name + <c>"RenderContext"</c>.
    /// </summary>
    public string? ContextType { get; set; }

    /// <summary>
    ///     Gets or sets the fully-qualified name of the helper method used
    ///     to format tool arguments for display. If null, raw JSON is used.
    /// </summary>
    public string? ArgsFormatter { get; set; }
}
