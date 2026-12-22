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
/// <param name="KeyUrl">The form that changes the key's name, unless the provider always sets it.</param>
public sealed record ProviderSetup(
	string Provider,
	bool Open,
	ImmutableArray<SetupStep> Steps,
	Maybe<PageLink> KeyUrl);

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
/// What to do at each provider before it can copy a zone (#69), and the form that changes a key's name.
/// </summary>
public static class ProviderSetups
{
	/// <summary>
	/// Return the form that changes the name of a zone's key at a provider, for one that sets the name itself.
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
		select KeyForm(zone, chosen.Provider, chosen.Key.Name);

	/// <summary>
	/// Change the name of a zone's key at a provider. The secret stays the same.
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
			from name in Read(values).AsTask()
			from published in deps.Publish(new EditZone(zoneId, x => Rename(x, providerId, name), PublishReason.Edit))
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
		return new(
			provider.Name,
			Open: !Serves(provider, seen),
			key.Secret.Match(
				fNone: () => ImmutableArray.Create(new SetupStep(
					$"Rivendell doesn't have the secret of the key {key.Name}, so BIND lets nobody copy the zone with it. " +
					"Untick this provider in the zone's settings and save, then choose it again to make a new key.",
					[])),
				fSome: secret => Steps(zone, provider, key.Name, secret, primary)),
			provider.Kind == ProviderKind.Hetzner
				? M.None
				: new PageLink("Change the key's name", Links.ZoneKey(zone.Id, provider.Id)));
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

	// Hetzner's addresses are in SECONDARIES as it ships
	private static ImmutableArray<SetupStep> LetIn(Provider provider)
	{
		var addresses = provider.TransferIps.Concat(provider.NotifyIps)
			.Where(x => x.AddressFamily == AddressFamily.InterNetwork) // the relay has no IPv6
			.Distinct();
		return provider.Kind switch
		{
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

	private static Result<string> Read(FormValues values)
	{
		var name = values.Required(ProblemField.TsigKey);
		return Form.All(Form.Check(ProblemField.TsigKey, name), () => name);
	}

	private static Result<Zone> Rename(Zone zone, long providerId, string name) =>
		from chosen in Find(zone, providerId)
		select zone with
		{
			Providers = zone.Providers.Replace(chosen, chosen with { Key = chosen.Key with { Name = name } }),
		};

	private static FormModel KeyForm(Zone zone, Provider provider, string name) =>
		new(
			$"Key for {ZonePages.Display(zone.Name)} at {provider.Name}",
			Links.ZoneKey(zone.Id, provider.Id),
			"Save",
			Links.Zone(zone.Id),
			[
				new(ProblemField.TsigKey, "TSIG key name", FieldKind.Text, name)
				{
					Hint = "Change this only if the provider chooses the name itself, or refuses this one.",
				},
			])
		{
			Warning = "If the provider uses the key already, it can't copy the zone until it has the new name too.",
		};
}
