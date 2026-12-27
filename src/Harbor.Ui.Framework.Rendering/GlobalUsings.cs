// ADR-088 F6: the canonical width table and Ensure guard live in the
// Harbor.Extensions leaf (ADR-007 keeps its Harbor.Abstractions.Extensions
// namespace). Aliasing them here keeps UnicodeWidth.cs free of the old
// Harbor.Abstractions root text while the Rendering project references only
// Harbor.Extensions and Harbor.DesignSystem.
global using UnicodeTable = Harbor.Abstractions.Extensions.UnicodeDisplayWidth;
global using Ensure = Harbor.Abstractions.Extensions.Ensure;
