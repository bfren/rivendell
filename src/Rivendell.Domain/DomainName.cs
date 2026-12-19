using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// An absolute domain name: lower-case, with a trailing dot. Every instance is valid, because only
/// <see cref="Parse"/> and <see cref="ParseTarget"/> create one.
/// </summary>
public sealed record DomainName
{
    /// <summary>
    /// The DNS root, <c>.</c> — as a target it means "no service here" (RFC 7505, RFC 2782).
    /// </summary>
    public static readonly DomainName Root =
        new(".");

    /// <summary>
    /// The longest name allowed, without its trailing dot.
    /// </summary>
    public const int MaxLength =
        253;

    /// <summary>
    /// Gets the name, with its trailing dot.
    /// </summary>
    public string Value { get; }

    private DomainName(string value) =>
        Value = value;

    /// <summary>
    /// Parse a name that is already complete. The trailing dot is optional, and case is ignored.
    /// </summary>
    /// <param name="text">The name, such as <c>example.com</c> or <c>example.com.</c>.</param>
    /// <returns>The name, or a failure if it is too long, has an invalid label or is an IP address.</returns>
    public static Result<DomainName> Parse(string text)
    {
        var trimmed = text.Trim();
        if (trimmed == Root.Value)
        {
            return Root;
        }

        var name = trimmed.EndsWith('.') ? trimmed[..^1] : trimmed;
        var labels = name.Split('.');

        if (!labels.All(Label.IsValid))
        {
            return R.Fail("'{Name}' is not a valid domain name", trimmed).WithKind(FailureKind.Invalid);
        }

        if (name.Length > MaxLength)
        {
            return R.Fail("'{Name}' is longer than {Max} characters", trimmed, MaxLength)
                .WithKind(FailureKind.Invalid);
        }

        // no top-level domain is all digits, so this is an IPv4 address
        if (labels[^1].All(char.IsAsciiDigit))
        {
            return R.Fail("'{Name}' is an IP address, not a domain name", trimmed).WithKind(FailureKind.Invalid);
        }

        return new DomainName(name.ToLowerInvariant() + ".");
    }

    /// <summary>
    /// Parse a target as people type it. A name with no dot is relative to the zone, a name with a dot is already
    /// complete, and <c>@</c> is the zone itself.
    /// </summary>
    /// <param name="text">The target, such as <c>mail</c>, <c>mail.example.com</c> or <c>mail.example.com.</c>.</param>
    /// <param name="zone">The zone the target is typed in.</param>
    /// <returns>The absolute name, or a failure if it is not a valid name.</returns>
    public static Result<DomainName> ParseTarget(string text, DomainName zone) =>
        text.Trim() switch
        {
            "@" => zone,
            var name when name.Contains('.') => Parse(name),
            var name => Parse(name + "." + zone.Value),
        };

    /// <summary>
    /// Return the name, with its trailing dot.
    /// </summary>
    /// <returns><see cref="Value"/>.</returns>
    public override string ToString() =>
        Value;
}
