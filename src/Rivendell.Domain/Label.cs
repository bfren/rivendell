// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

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

	/// <summary>
	/// Check whether BIND accepts a name for a host: no underscores, and no hyphen at either end of a label. It
	/// refuses to load a whole zone that breaks this (<c>check-names</c>), though <c>named-checkzone</c> only warns.
	/// </summary>
	/// <param name="name">A valid absolute name, which may start with <c>*</c>.</param>
	/// <returns><see langword="true"/> for a host name, or for the root.</returns>
	internal static bool IsHostName(string name) =>
		name == DomainName.Root.Value
		|| name.TrimEnd('.').Split('.').All(x => !x.Contains('_') && !x.StartsWith('-') && !x.EndsWith('-'));
}
