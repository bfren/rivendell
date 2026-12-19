using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// The name a record belongs to, relative to its zone: <c>@</c>, <c>www</c>, <c>*.dev</c> or <c>_sip._tcp</c>.
/// Every instance is valid, because only <see cref="Parse"/> creates one.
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
