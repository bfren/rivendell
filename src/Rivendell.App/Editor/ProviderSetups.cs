// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// How to set a zone up at one of its providers.
/// </summary>
/// <param name="Provider">The provider's name.</param>
/// <param name="Open">Whether to show the steps at once, because the provider doesn't serve the zone yet.</param>
/// <param name="Steps">What to do, in the order that works.</param>
/// <param name="KeyUrl">The form that makes a new key.</param>
public sealed record ProviderSetup(
	string Provider,
	bool Open,
	ImmutableArray<SetupStep> Steps,
	PageLink KeyUrl);

/// <summary>
/// One thing to do.
/// </summary>
/// <param name="Text">What to do.</param>
/// <param name="Values">What to paste there.</param>
public sealed record SetupStep(string Text, ImmutableArray<SetupValue> Values);

/// <summary>
/// Something to paste.
/// </summary>
/// <param name="Label">What it is.</param>
/// <param name="Value">The text to copy.</param>
public sealed record SetupValue(string Label, string Value);

/// <summary>
/// What to do at each provider before it can copy a zone (#69), and the form that makes a new key.
/// </summary>
public static class ProviderSetups
{
	/// <summary>
	/// Return the form that replaces a zone's key at a provider, such as after a leak.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="providerId">The provider's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The form, or a failure if there is no such zone, it doesn't use the provider or it can't be read.</returns>
	public static Task<Result<FormModel>> KeyAsync(
		long zoneId,
		long providerId,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from chosen in Find(zone, providerId).AsTask()
		select KeyForm(zone, chosen.Provider, name: "");

	/// <summary>
	/// Replace a zone's key at a provider with a new one. Only its name can be chosen, and only for a provider that is
	/// not a known one.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="providerId">The provider's ID.</param>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The zone's page to go to, or the form again if it was refused, or a failure if there is no such zone, it doesn't
	/// use the provider or it can't be read.
	/// </returns>
	public static Task<Result<Submitted<FormModel>>> SaveKeyAsync(
		long zoneId,
		long providerId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from chosen in Find(zone, providerId).AsTask()
		from submitted in ZoneForms.SubmitAsync(
			from zones in deps.Zones(ct)
			from key in NewKey(zones, zone, chosen.Provider, values[ProblemField.TsigKey].Trim(), deps.MakeSecret).AsTask()
			from published in deps.Publish(new EditZone(zoneId, x => SetKey(x, providerId, key), PublishReason.Edit))
			select Links.Zone(zoneId),
			KeyForm(zone, chosen.Provider, values[ProblemField.TsigKey]))
		select submitted;

	/// <summary>
	/// Return how to set a zone up at one of its providers.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="chosen">The provider and the key.</param>
	/// <param name="primary">The remote's public IPv4 address, if it has been set.</param>
	/// <param name="seen">What the last status check found.</param>
	/// <returns>The view model.</returns>
	internal static ProviderSetup For(
		Zone zone,
		ZoneProvider chosen,
		Maybe<IPAddress> primary,
		Maybe<Observation> seen)
	{
		var (provider, key) = chosen;
		var problem = KeyProblem(zone, chosen, primary);
		return new(
			provider.Name,
			// a provider that can't use its key still serves the zone until it next changes, so that says nothing
			Open: problem is Some<string> || !Serves(provider, seen),
			problem.Match(
				fNone: () => Steps(zone, provider, key.Name, key.Secret.UnwrapOr(""), primary),
				fSome: text => [new(text, [])]),
			new PageLink("Make a new key", Links.ZoneKey(zone.Id, provider.Id)));
	}

	private static Maybe<string> KeyProblem(Zone zone, ZoneProvider chosen, Maybe<IPAddress> primary)
	{
		var (provider, key) = chosen;
		if (key.Secret is None)
		{
			return $"Rivendell doesn't have the secret of the key {key.Name}, so BIND lets nobody copy the zone with it. " +
				"Put its file back in v/keys and restart Rivendell, or make a new key.";
		}

		// Hetzner always uses the name with the address that it copies from, so the ID isn't used
		return provider.Kind == ProviderKind.Hetzner
			&& TsigKey.NameFor(provider.Kind, zone.Name, primary, Guid.Empty)
				.IsOkAnd(x => !x.Equals(key.Name, StringComparison.OrdinalIgnoreCase))
			? $"The remote's address has changed since the key {key.Name} was made, and Hetzner's name for it has " +
				"changed too. Make a new key."
			: M.None;
	}

	// Hurricane Electric tries to copy the zone as soon as its form is sent, so the provider comes last
	private static ImmutableArray<SetupStep> Steps(
		Zone zone,
		Provider provider,
		string keyName,
		string secret,
		Maybe<IPAddress> primary)
	{
		var name = ZonePages.Display(zone.Name);
		return
		[
			.. LetIn(provider),
			new(
				"On the remote, wait a minute and then run this in /data/rivendell. Don't go on until it says " +
				$"\"home answers for {name}\".",
				[new("Command", $"./rv check {name}")]),
			new(
				$"At {provider.Name}, add the zone as a secondary (slave) zone, with these." +
				(provider.Kind == ProviderKind.Hetzner ? " Hetzner doesn't ask for the key's name." : "") +
				(primary is None ? " The primary (master) is the remote's public IPv4 address." : ""),
				[
					new("Zone", name),
					.. primary.Match(
						fNone: () => Enumerable.Empty<SetupValue>(),
						fSome: x => [new("Primary (master)", x.ToString())]),
					new("Port", "53"),
					new("TSIG key name", keyName),
					new("TSIG algorithm", "hmac-sha256"),
					new("TSIG secret", secret),
				]),
			new(
				"Wait for the provider's nameservers to turn green under Status." +
				(provider.Kind == ProviderKind.HurricaneElectric ? " This can take up to an hour." : "") +
				" If they don't, run this at home, in /data/rivendell. It says why the provider was refused.",
				[new("Command", "./rv check")]),
		];
	}

	// Hetzner's addresses are in SECONDARIES as it ships, and rv knows Hurricane Electric's. Either can be edited here
	private static ImmutableArray<SetupStep> LetIn(Provider provider)
	{
		var addresses = provider.TransfersFrom.Concat(provider.Notifies)
			.Where(x => x.AddressFamily == AddressFamily.InterNetwork) // the relay has no IPv6
			.Distinct()
			.ToArray();
		var known = KnownProviders.All
			.Where(x => x.Kind == provider.Kind)
			.SelectMany(x => x.TransfersFrom.Concat(x.Notifies));
		return provider.Kind switch
		{
			_ when addresses.Except(known).Any() => [Step(string.Join(',', addresses))],
			ProviderKind.Hetzner => [],
			ProviderKind.HurricaneElectric => [Step("hurricane")],
			ProviderKind.Other => [Step(string.Join(',', addresses))],
			_ => throw new InvalidOperationException($"{provider.Kind} is not a kind of provider."), // an enum is open
		};

		SetupStep Step(string who) =>
			new(
				$"On the remote, run this in /data/rivendell. It adds {provider.Name} to SECONDARIES, so that the relay " +
				"lets it in. Once is enough for every zone.",
				[new("Command", $"./rv provider {who}".TrimEnd())]);
	}

	// any serial will do: a provider that is only out of date has been set up
	private static bool Serves(Provider provider, Maybe<Observation> seen) =>
		seen.IsSomeAnd(x => provider.NsAddresses.Any(address => x.Nameservers
			.GetValueOrNone(address)
			.IsSomeAnd(found => found.IsOkAnd(serial => serial is Some<uint>))));

	private static Result<ZoneProvider> Find(Zone zone, long providerId) =>
		zone.Providers.FirstOrNone(x => x.Provider.Id == providerId)
			.ToResult(() => R
				.Fail("The zone {Zone} does not use a provider with ID {Id}", zone.Name.Value, providerId)
				.WithKind(FailureKind.NotFound));

	// zones never share a key, and BIND would refuse two with one name
	private static Result<TsigKey> NewKey(
		ImmutableArray<Zone> zones,
		Zone zone,
		Provider provider,
		string name,
		Func<string> makeSecret)
	{
		if (name.Length == 0 || provider.Kind != ProviderKind.Other)
		{
			return TsigKey.NotMade; // publishing makes it
		}

		var used = zones
			.SelectMany(x => x.Providers.Where(p => x.Id != zone.Id || p.Provider.Id != provider.Id))
			.Any(x => x.Key.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
		return Form.All(
			used ? [new(M.None, ProblemField.TsigKey, "Another key has this name")] : [],
			() => R.Wrap(new TsigKey(name, makeSecret())));
	}

	private static Result<Zone> SetKey(Zone zone, long providerId, TsigKey key) =>
		from chosen in Find(zone, providerId)
		select zone with
		{
			Providers = zone.Providers.Replace(chosen, chosen with { Key = key }),
		};

	private static FormModel KeyForm(Zone zone, Provider provider, string name) =>
		new(
			$"New key for {ZonePages.Display(zone.Name)} at {provider.Name}",
			Links.ZoneKey(zone.Id, provider.Id),
			"Make a new key",
			Links.Zone(zone.Id),
			provider.Kind == ProviderKind.Other
				? [
					new(ProblemField.TsigKey, "TSIG key name", FieldKind.Text, name)
					{
						Hint = "Only if the provider chooses the name itself. Leave it empty otherwise.",
					},
				]
				: [])
		{
			Warning = "This replaces the old key at once. The provider can't copy the zone until you enter the new one " +
				"there, which the zone's page then shows.",
		};
}
