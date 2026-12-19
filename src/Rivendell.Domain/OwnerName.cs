// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// The name a record belongs to, relative to its zone: <c>@</c>, <c>www</c>, <c>*.dev</c> or <c>_sip._tcp</c>.
/// Every instance is valid, because only <see cref="Parse"/> and <see cref="ParseIn"/>
/// create one.
/// </summary>
public sealed record OwnerName
{
	/// <summary>
	/// The zone itself, <c>@</c>.
	/// </summary>
	public static readonly OwnerName Apex =
		new("@");

	/// <summary>
	/// Gets the relative name, in lower case.
	/// </summary>
	public string Value { get; }

	private OwnerName(string value) =>
		Value = value;

	/// <summary>
	/// Parse a relative name. Case is ignored, and <c>*</c> is allowed only as the whole first label.
	/// </summary>
	/// <param name="text">The name, with no trailing dot.</param>
	/// <returns>The name, or a failure if it has an invalid label.</returns>
	public static Result<OwnerName> Parse(string text)
	{
		var name = text.Trim();
		if (name == Apex.Value)
		{
			return Apex;
		}

		var labels = name.Split('.');
		return labels.Skip(labels[0] == "*" ? 1 : 0).All(Label.IsValid)
			? new OwnerName(name.ToLowerInvariant())
			: R.Fail("'{Name}' is not a valid name in a zone", name).WithKind(FailureKind.Invalid);
	}

	/// <summary>
	/// Parse a name as people type it. It can be relative or include the zone's name, and nothing at all means the
	/// zone itself.
	/// </summary>
	/// <param name="text">
	/// The name, such as <c>www</c>, <c>www.example.com</c> or <c>www.example.com.</c> in <c>example.com</c>.
	/// </param>
	/// <param name="zone">The zone the name is typed in.</param>
	/// <returns>The relative name, or a failure if it has an invalid label or is in another zone.</returns>
	public static Result<OwnerName> ParseIn(string text, DomainName zone)
	{
		// without this, the full name would be published as www.example.com.example.com
		var name = text.Trim().ToLowerInvariant();
		var absolute = name.EndsWith('.') ? name : name + ".";
		return name.Length == 0 || absolute == zone.Value ? Apex
			: absolute.EndsWith("." + zone.Value, StringComparison.Ordinal)
				? Parse(absolute[..^(zone.Value.Length + 1)])
			: name.EndsWith('.') ? R.Fail("'{Name}' is not in {Zone}", name, zone.Value).WithKind(FailureKind.Invalid)
			: Parse(name);
	}

	/// <summary>
	/// Return the absolute name, which may be longer than DNS allows: <see cref="ZoneRules.Validate"/> checks that.
	/// </summary>
	/// <param name="zone">The zone this name is in.</param>
	/// <returns>The name, with its trailing dot. It may start with <c>*</c>, so it is plain text.</returns>
	public string In(DomainName zone) =>
		this == Apex ? zone.Value : Value + "." + zone.Value;

	/// <summary>
	/// Return the relative name.
	/// </summary>
	/// <returns><see cref="Value"/>.</returns>
	public override string ToString() =>
		Value;
}
