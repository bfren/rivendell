namespace Rivendell.Domain;

/// <summary>
/// The parts of a name between the dots.
/// </summary>
internal static class Label
{
    /// <summary>
    /// Check a label: 1 to 63 letters, digits, hyphens or underscores.
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns><see langword="true"/> if it is valid.</returns>
    internal static bool IsValid(string label) =>
        label.Length is >= 1 and <= 63
        && label.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
