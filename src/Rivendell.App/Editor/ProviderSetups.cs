// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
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
/// <param name="Id">The ID of the steps on the page, for a link to them.</param>
/// <param name="Provider">The provider's name.</param>
/// <param name="Notice">
/// Why to look at the steps, for the zone's page to put before a link to them, or <c>None</c> if there is no need to.
/// </param>
/// <param name="UpToDate">
/// Whether every nameserver of the provider is green, nothing is wrong with its key, and the registrar isn't known to
/// leave any of them out.
/// </param>
/// <param name="Refusal">Why home BIND last refused the provider, and what to do about it.</param>
/// <param name="Steps">What to do, in the order that works.</param>
/// <param name="KeyUrl">The form that makes a new key, or <c>None</c> if the provider doesn't support TSIG.</param>
public sealed record ProviderSetup(
	string Id,
	string Provider,
	Maybe<string> Notice,
	bool UpToDate,
	Maybe<string> Refusal,
	ImmutableArray<SetupStep> Steps,
	Maybe<PageLink> KeyUrl)
{
	/// <summary>
	/// Gets a value indicating whether to show the steps at once.
	/// </summary>
	public bool Open =>
		Notice is Some<string>;
}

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
	/// <returns>
	/// The form, or a failure if there is no such zone, it has no key at the provider or it can't be read.
	/// </returns>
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
	/// The zone's settings to go to, or the form again if it was refused, or a failure if there is no such zone, it has
	/// no key at the provider or it can't be read.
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
			select Links.Settings(zoneId),
			KeyForm(zone, chosen.Provider, values[ProblemField.TsigKey]))
		select submitted;

	/// <summary>
	/// Return how to set a zone up at each of its providers.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="seen">What the last status check found.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The view models, or a failure if the other zones can't be loaded. If BIND's log can't be read, they say so.
	/// </returns>
	internal static async Task<Result<ImmutableArray<ProviderSetup>>> AllAsync(
		Zone zone,
		Maybe<Observation> seen,
		EditorDeps deps,
		CancellationToken ct)
	{
		var log = await deps.Transfers(ct);
		return await deps.Zones(ct).MapAsync(zones => zone.Providers
			.Select(x => For(zone, x, IsShared(zones, zone, x.Key), deps.PrimaryAddress, seen, log))
			.ToImmutableArray());
	}

	// only keys from before #69, which each provider used for all its zones
	private static bool IsShared(ImmutableArray<Zone> zones, Zone zone, TsigKey key) =>
		zones
			.Where(x => x.Id != zone.Id)
			.SelectMany(x => x.Providers)
			.Any(x => x.Key.Name.Equals(key.Name, StringComparison.OrdinalIgnoreCase));

	private static ProviderSetup For(
		Zone zone,
		ZoneProvider chosen,
		bool shared,
		Maybe<IPAddress> primary,
		Maybe<Observation> seen,
		Result<ImmutableArray<TransferEntry>> log)
	{
		var (provider, key) = chosen;
		var problem = KeyProblem(zone, chosen, primary);
		var refused = log.ToMaybe().Bind(entries => TransferLog.LastRefusal(
			entries, zone.Name, chosen, shared, IsCurrent(zone, provider, seen)));
		// a provider that can't use its key still serves the zone until it next changes, so that says nothing
		Maybe<string> notice = problem is Some<string> ? $"{provider.Name} needs setting up:"
			: refused is Some<TransferEntry> ? $"Home refused {provider.Name}:"
			: Unserved(provider, seen) is Some<string>(var unserved) ? unserved
			: Unlisted(chosen, seen);
		return new(
			string.Create(CultureInfo.InvariantCulture, $"provider-{provider.Id}"),
			provider.Name,
			notice,
			UpToDate: notice is None && StatusView.IsUpToDate(zone, provider, seen),
			// a problem with the key here is why it was refused, and says what to do
			Refusal: problem is Some<string>
				? M.None
				: log.Match(
					fFail: f => M.Wrap($"BIND's log can't be read, so a refusal would not be shown here. {f}"),
					fOk: _ => refused.Map(x => Explain(x, provider, shared))),
			problem.Match(
				fNone: () => Steps(zone, chosen, primary),
				fSome: text => [new(text, [])]),
			provider.SupportsTsig ? new PageLink("Make a new key", Links.ZoneKey(zone.Id, provider.Id)) : M.None);
	}

	private static string Explain(TransferEntry refused, Provider provider, bool shared)
	{
		var why = refused.Outcome switch
		{
			TransferOutcome.Denied when !provider.SupportsTsig =>
				$"it asked for this zone from {refused.From}, which isn't one of its transfer addresses. If that " +
				"address is the provider's, add it to them under Providers.",
			TransferOutcome.UnknownKey when !provider.SupportsTsig =>
				$"it used the key {refused.Key}, but it is let in without one. Remove the key there, or say under " +
				"Providers that it supports TSIG.",
			TransferOutcome.Denied when refused.Key.Length == 0 =>
				"it asked for this zone without a key. Enter the TSIG key's name, algorithm and secret there, as below.",
			TransferOutcome.Denied =>
				$"it asked for this zone with the key {refused.Key}, which is not this zone's. Use the key below there.",
			TransferOutcome.UnknownKey =>
				$"it used the key name {refused.Key}, which home doesn't have. BIND doesn't say which zone that was " +
				"for, so it may be another one there. " + provider.Kind switch
				{
					ProviderKind.Hetzner =>
						"Hetzner makes the name from the zone and the primary (master), so check both there.",
					ProviderKind.HurricaneElectric => "Use the name below there.",
					ProviderKind.Other or ProviderKind.NineteenEightyFour or ProviderKind.Afraid =>
						"Use the name below there. If the provider chose the name itself, make a new key with that name.",
					_ => throw new InvalidOperationException($"{provider.Kind} is not a kind of provider."), // open
				},
			TransferOutcome.WrongSecret =>
				$"it used the wrong secret for the key {refused.Key}. Enter the secret below there." +
				(shared ? " Other zones use that key too, so the mistake may be in one of them." : ""),
			TransferOutcome.WrongClock =>
				"its clock and home's are too far apart. Check that the clock at home is right.",
			_ => throw new InvalidOperationException($"{refused.Outcome} is not a refusal."), // an enum is open
		};
		return $"Home refused {provider.Name} at {refused.At.ToString("u", F.DisplayCulture)}, because {why} " +
			"If you have put this right since then, ignore it: it goes once the provider is up to date.";
	}

	private static Maybe<string> KeyProblem(Zone zone, ZoneProvider chosen, Maybe<IPAddress> primary)
	{
		var (provider, key) = chosen;
		if (!provider.SupportsTsig)
		{
			return M.None;
		}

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

	// Hurricane Electric tries to copy the zone as soon as its form is sent, so home must answer first. It also refuses
	// a zone until its nameservers are listed at the registrar. Any other provider copies the zone before that, so that
	// it is never asked for a zone that it doesn't have (#112)
	private static ImmutableArray<SetupStep> Steps(
		Zone zone,
		ZoneProvider chosen,
		Maybe<IPAddress> primary)
	{
		var (provider, (keyName, storedSecret)) = chosen;
		var secret = storedSecret.UnwrapOr("");
		var name = ZonePages.Display(zone.Name);
		var listedFirst = provider.Kind == ProviderKind.HurricaneElectric;
		ImmutableArray<SetupStep> registrar =
			chosen.Nameservers.IsEmpty ? [] : [AtRegistrar(chosen, listedFirst)];
		var keyNamed = new SetupValue("TSIG key name", keyName);
		var algorithm = new SetupValue("TSIG algorithm", "hmac-sha256");
		// in the order of the provider's own form, and with its words (#191)
		ImmutableArray<SetupValue> key = provider.Kind switch
		{
			_ when !provider.SupportsTsig => [],
			ProviderKind.Hetzner => [new("TSIG key", secret), algorithm, keyNamed],
			ProviderKind.HurricaneElectric => [algorithm, keyNamed, new("TSIG secret", secret)],
			ProviderKind.Other or ProviderKind.NineteenEightyFour or ProviderKind.Afraid =>
				[keyNamed, algorithm, new("TSIG secret", secret)],
			_ => throw new InvalidOperationException($"{provider.Kind} is not a kind of provider."), // an enum is open
		};
		return
		[
			LetIn(provider),
			new(
				"On the remote, wait a minute and then run this in Rivendell's folder. Don't go on until it says " +
				$"\"home answers for {name}\".",
				[new("Command", $"./rv check {name}")]),
			.. listedFirst ? registrar : [],
			new(
				$"At {provider.Name}, add the zone as a secondary (slave) zone, with these." +
				(primary is None ? " The primary (master) is the remote's public IPv4 address." : ""),
				[
					new("Zone", name),
					.. primary.Map(x => new SetupValue(
						provider.Kind == ProviderKind.Hetzner ? "Primary" : "Primary (master)",
						x.ToString())),
					// 1984's form has only the two above
					.. provider.Kind == ProviderKind.NineteenEightyFour ? [] : new[] { new SetupValue("Port", "53") },
					.. key,
				]),
			new(
				"Wait for the provider's nameservers to turn green under Status on the zone's page." +
				(provider.Kind == ProviderKind.HurricaneElectric ? " This can take up to an hour." : "") +
				" If they don't, load this page again. If home refused the provider, the reason is above these steps. " +
				"If it isn't there, run this at home, in Rivendell's folder. It says what else may be wrong.",
				[new("Command", "./rv check")]),
			.. listedFirst ? [] : registrar,
		];
	}

	private static SetupStep AtRegistrar(ZoneProvider chosen, bool listedFirst) =>
		new(
			listedFirst
				? "If the domain has a DS record at your registrar, remove it first and wait for it to age " +
					"out, which can take a day or two. If it is in use, get another provider green and listed " +
					$"there before this one. Then add these nameservers there, because {chosen.Provider.Name} " +
					"refuses a zone until they are listed. Do the next step as soon as Registrar, under Status on the " +
					"zone's page, no longer says to add them. Until the zone is added, they can't answer for it, and " +
					$"anyone with an account at {chosen.Provider.Name} could add it and answer falsely. If you are " +
					"refused with \"You must delegate to one or more of the slave nameservers\", " +
					$"{chosen.Provider.Name} may not have seen the change yet. That can take a day or so, so wait and " +
					"try again."
				: "If the domain has a DS record at your registrar, remove it first and wait for it to age " +
					"out, which can take a day or two. If it is in use, check that every record is in Rivendell. " +
					"Once the provider's nameservers are green, add these at your registrar, and remove the old " +
					"host's. Registrar, under Status on the zone's page, says what is left to do. If it lists " +
					"another provider's nameservers too, leave those until the steps for that provider say to add " +
					"them.",
			[.. chosen.Nameservers.Select(x => new SetupValue("Nameserver", ZonePages.Display(x)))]);

	/// <summary>
	/// Return the addresses that the relay must let in for a provider.
	/// </summary>
	/// <param name="provider">The provider.</param>
	/// <returns>The addresses, which are only IPv4, because the relay has no IPv6.</returns>
	internal static ImmutableArray<IPAddress> AtRelay(Provider provider) =>
		[
			.. provider.TransfersFrom.Concat(provider.Notifies)
				.Where(x => x.AddressFamily == AddressFamily.InterNetwork)
				.Distinct(),
		];

	// rv knows the addresses of two of them, but either can be edited here. Hetzner's are in SECONDARIES as it ships, but
	// SystemView.LetIn says to take them out while no zone uses it (#254)
	private static SetupStep LetIn(Provider provider)
	{
		var addresses = AtRelay(provider);
		var known = KnownProviders.All
			.Where(x => x.Kind == provider.Kind)
			.SelectMany(x => x.TransfersFrom.Concat(x.Notifies));
		return provider.Kind switch
		{
			_ when addresses.Except(known).Any() => Step(string.Join(',', addresses)),
			ProviderKind.Hetzner => Step("hetzner"),
			ProviderKind.HurricaneElectric => Step("hurricane"),
			ProviderKind.Other or ProviderKind.NineteenEightyFour or ProviderKind.Afraid =>
				Step(string.Join(',', addresses)),
			_ => throw new InvalidOperationException($"{provider.Kind} is not a kind of provider."), // an enum is open
		};

		SetupStep Step(string who) =>
			new(
				$"On the remote, run this in Rivendell's folder. It adds {provider.Name} to SECONDARIES, so that the relay " +
				"lets it in. If \"Providers let in\" on the status page is green, skip it.",
				[new("Command", $"./rv provider {who}".TrimEnd())]);
	}

	// any serial will do: a provider that is only out of date has been set up. One that couldn't be checked may have been
	// set up long ago, and someone told that it wasn't could replace a key that works (#94)
	private static Maybe<string> Unserved(Provider provider, Maybe<Observation> seen)
	{
		var answers = seen
			.Map(x => provider.NsAddresses.FilterMap(address => x.Nameservers.GetValueOrNone(address)).Values().ToArray())
			.UnwrapOr([]);
		return answers.Any(x => x is Some<uint>) ? M.None
			: answers.Length > 0 ? $"{provider.Name} needs setting up:"
			: $"If {provider.Name} isn't set up yet,";
	}

	// listing them is the last step, so the steps stay open for it (#112). If the registrar couldn't be checked, they
	// may have been listed long ago
	private static Maybe<string> Unlisted(ZoneProvider chosen, Maybe<Observation> seen) =>
		seen.IsSomeAnd(x => x.Registrar.IsOkAnd(listed => chosen.Nameservers.Except(listed).Any()))
			? $"The registrar doesn't list all of {chosen.Provider.Name}'s nameservers yet:"
			: M.None;

	// one address is enough, because the provider copies the zone once and then shares it out. What was seen before the
	// last change says nothing about it
	private static bool IsCurrent(Zone zone, Provider provider, Maybe<Observation> seen) =>
		seen.IsSomeAnd(x => x.Serial == zone.Serial && provider.NsAddresses.Any(address => x.Nameservers
			.GetValueOrNone(address)
			.IsSomeAnd(found => ZoneStatus.Nameserver(found, x.Home) == Mark.Same)));

	private static Result<ZoneProvider> Find(Zone zone, long providerId) =>
		zone.Providers.FirstOrNone(x => x.Provider.Id == providerId && x.Provider.SupportsTsig)
			.ToResult(() => R
				.Fail("The zone {Zone} has no key at a provider with ID {Id}", zone.Name.Value, providerId)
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
			Links.Settings(zone.Id),
			provider.Kind == ProviderKind.Other
				? [
					new(ProblemField.TsigKey, "TSIG key name", FieldKind.Text, name)
					{
						Hint = "Only if the provider chooses the name itself. Leave it empty otherwise.",
					},
				]
				: [])
		{
			Warnings =
			[
				"This replaces the old key at once. The provider can't copy the zone until you enter the new one " +
				"there, which the zone's settings then show.",
			],
		};
}
