namespace Harbor.Abstractions.Models;

/// <summary>
///     Shared non-negative guard for the contract value objects that count
///     monotonic usage or cache figures.
/// </summary>
internal static class NonNegative
{
    internal static int Require(int value, string name) =>
        value >= 0 ? value : throw new ArgumentOutOfRangeException(name);

    internal static long Require(long value, string name) =>
        value >= 0 ? value : throw new ArgumentOutOfRangeException(name);
}
