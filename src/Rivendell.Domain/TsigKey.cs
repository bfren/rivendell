// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Domain;

/// <summary>
/// The TSIG key that lets one provider copy one zone. The algorithm is always hmac-sha256.
/// </summary>
/// <param name="Name">The name, or an empty string if the key has not been made yet.</param>
/// <param name="Secret">
/// The secret, in base64, or <c>None</c> if it was made before Rivendell kept secrets (#69) and has not been found.
/// </param>
public sealed record TsigKey(string Name, Maybe<string> Secret)
{
	/// <summary>
	/// The key of a provider that has just been chosen for a zone, until publishing the zone makes the real one, or of
	/// one that doesn't support TSIG.
	/// </summary>
	public static readonly TsigKey NotMade =
		new(string.Empty, M.None);

	/// <summary>
	/// Return the name for a new key.
	/// </summary>
	/// <param name="kind">The provider that will use it.</param>
	/// <param name="zone">The zone it is for.</param>
	/// <param name="primary">The remote's public IPv4 address, which the provider copies the zone from.</param>
	/// <param name="id">A random ID, so that nobody else's key at the same provider can have the name.</param>
	/// <returns>The name, or a failure if it needs the remote's address and there is none.</returns>
	public static Result<string> NameFor(ProviderKind kind, DomainName zone, Maybe<IPAddress> primary, Guid id) =>
		kind switch
		{
			// Hetzner sets the name itself, and its form doesn't ask for it
			ProviderKind.Hetzner => primary
				.ToResult(() => R
					.Fail(
						"The name of a key for Hetzner has the remote's public IPv4 address in it, which Rivendell doesn't know. " +
						"Set Rivendell__PrimaryAddress in docker-compose.yml.")
					.WithKind(FailureKind.Invalid))
				.Map(x => $"{zone.Value}{x}"),
			ProviderKind.HurricaneElectric
				or ProviderKind.NineteenEightyFour
				or ProviderKind.Afraid
				or ProviderKind.Other => $"{id:D}.{zone.Value.TrimEnd('.')}",
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of provider"), // an enum is open
		};
}
