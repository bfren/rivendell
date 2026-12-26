// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for the list of providers.
/// </summary>
/// <param name="Providers">The providers, in order of name.</param>
/// <param name="Empty">What to show in place of the list, if there are no providers.</param>
public sealed record ProviderListModel(ImmutableArray<ProviderRow> Providers, Maybe<EmptyList> Empty);

/// <summary>
/// One provider in the list.
/// </summary>
/// <param name="Name">The name, and whether it needs a key.</param>
/// <param name="Url">The form that edits it.</param>
/// <param name="Nameservers">The names of its nameservers.</param>
/// <param name="Zones">How many zones use it.</param>
/// <param name="ZonesUrl">The list of those zones, or <c>None</c> if there are none.</param>
public sealed record ProviderRow(string Name, string Url, string Nameservers, int Zones, Maybe<string> ZonesUrl);

/// <summary>
/// The list of providers, and the forms that add, edit and delete them.
/// </summary>
public static class ProviderPages
{
	private const string Kind =
		"kind";

	private const string NotifyIps =
		"notify-ips";

	private const string SupportsTsig =
		"supports-tsig";

	private const string TsigAsked =
		"tsig-asked";

	private const string Gone =
		"gone";

	// shown only while someone is choosing it, because it can't help them later (#225)
	private const string NoTsig =
		"This provider doesn't support TSIG. If someone broke into the remote, they could change this provider's " +
		"copy of your zones, and so send your visitors or your email somewhere else. That can't happen with a " +
		"provider that supports TSIG.";

	/// <summary>
	/// What to show when there are no providers.
	/// </summary>
	internal static readonly EmptyList NoProviders =
		new(
			"Add a provider",
			"Providers are external secondaries that copy zones from here and answer for them. Every zone needs one.",
			[new("Add a provider", Links.NewProvider)]);

	/// <summary>
	/// Return the list.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if the database can't be read.</returns>
	public static Task<Result<ProviderListModel>> ViewAsync(EditorDeps deps, CancellationToken ct) =>
		from providers in deps.Providers(ct)
		from zones in deps.Zones(ct)
		select new ProviderListModel(
			[.. providers.Select(x => ToRow(x, zones.Count(z => z.Providers.Any(p => p.Provider.Id == x.Id))))],
			providers.IsEmpty ? NoProviders : M.None);

	private static ProviderRow ToRow(Provider provider, int zones) =>
		new(
			Form.Label(provider),
			Links.Provider(provider),
			string.Join(", ", provider.NsNames.Select(ZonePages.Display)),
			zones,
			zones > 0 ? Links.ZonesAt(provider.Id) : M.None);

	/// <summary>
	/// Return the form that adds a provider. One that Rivendell knows has nothing else to fill in.
	/// </summary>
	/// <param name="values">What has been chosen and typed so far, when the form is loaded again for another one.</param>
	/// <returns>The form.</returns>
	public static FormModel New(FormValues values) =>
		NewForm(values);

	/// <summary>
	/// Add a provider.
	/// </summary>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <returns>The list of providers to go to, or the form again if it was refused.</returns>
	public static Task<Result<Submitted<FormModel>>> AddAsync(FormValues values, EditorDeps deps) =>
		SubmitAsync(ReadNew(values), x => deps.Publish(new AddProvider(x)), NewForm(values));

	/// <summary>
	/// Return the form that edits a provider.
	/// </summary>
	/// <param name="providerId">The provider's ID.</param>
	/// <param name="values">What has been typed so far, if the form is loaded again, or nothing the first time.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The form, or a failure if there is no such provider or the database can't be read.</returns>
	public static Task<Result<FormModel>> EditAsync(
		long providerId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from provider in FindAsync(providerId, deps, ct)
		select EditForm(provider, values.Values.IsEmpty ? Values(provider) : values);

	/// <summary>
	/// Change a provider, and publish every zone whose file that changes.
	/// </summary>
	/// <param name="providerId">The provider's ID.</param>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The list of providers to go to, or the form again if it was refused, or a failure if there is no such provider
	/// or the database can't be read.
	/// </returns>
	public static Task<Result<Submitted<FormModel>>> SaveAsync(
		long providerId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from provider in FindAsync(providerId, deps, ct)
		from submitted in SubmitAsync(
			Read(values, IsKeyless(provider, values)),
			x => deps.Publish(new EditProvider(providerId, old => x with { Kind = old.Kind })),
			EditForm(provider, values))
		select submitted;

	/// <summary>
	/// Return the form that deletes a provider, or that says why it can't be deleted.
	/// </summary>
	/// <param name="providerId">The provider's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The form, or a failure if there is no such provider or the database can't be read.</returns>
	public static Task<Result<FormModel>> DeletionAsync(long providerId, EditorDeps deps, CancellationToken ct) =>
		from providers in deps.Providers(ct)
		from provider in Find(providers, providerId).AsTask()
		from zones in deps.Zones(ct)
		select DeletionForm(provider, providers, zones);

	/// <summary>
	/// Delete a provider and take it off every zone, if the form says that its nameservers have gone from the
	/// registrar.
	/// </summary>
	/// <param name="providerId">The provider's ID.</param>
	/// <param name="values">What was ticked.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The list of providers to go to, or the form again if it was refused, or a failure if there is no such provider
	/// or the database can't be read.
	/// </returns>
	public static Task<Result<Submitted<FormModel>>> DeleteAsync(
		long providerId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from providers in deps.Providers(ct)
		from provider in Find(providers, providerId).AsTask()
		from zones in deps.Zones(ct)
		let form = DeletionForm(provider, providers, zones)
		from submitted in ZoneForms.SubmitAsync(
			from gone in Form.All(
				form.Fields.IsEmpty || values[Gone] == Form.Ticked
					? []
					: [new(M.None, Gone, "Tick this once it is true")],
				() => R.True).AsTask()
			from deleted in deps.Publish(new DeleteProvider(providerId)).MapFailureAsync(Explain)
			select Links.Providers,
			form,
			"Deleted")
		select submitted;

	private static Task<Result<Submitted<FormModel>>> SubmitAsync(
		Result<Provider> read,
		Func<Provider, Task<Result<Published>>> publish,
		FormModel form) =>
		ZoneForms.SubmitAsync(
			from provider in read.AsTask()
			from published in publish(provider).MapFailureAsync(Explain)
			select Links.Providers,
			form);

	// problems with a zone are not about this form's fields, and only the whole message says which zone it is
	private static Failure Explain(Failure failure) =>
		failure.Kind == FailureKind.Conflict
			? ZoneForms.NameInUse(failure, "provider")
			: failure.WithMessage("{Failure}", failure.ToString());

	private static Task<Result<Provider>> FindAsync(long providerId, EditorDeps deps, CancellationToken ct) =>
		from providers in deps.Providers(ct)
		from provider in Find(providers, providerId).AsTask()
		select provider;

	/// <summary>
	/// Return the provider with an ID.
	/// </summary>
	/// <param name="providers">Every provider.</param>
	/// <param name="providerId">The provider's ID.</param>
	/// <returns>The provider, or a failure if there is no such provider.</returns>
	internal static Result<Provider> Find(ImmutableArray<Provider> providers, long providerId) =>
		providers.FirstOrNone(x => x.Id == providerId)
			.ToResult(() => R.Fail("There is no provider with ID {Id}", providerId).WithKind(FailureKind.NotFound));

	private static FormModel NewForm(FormValues values)
	{
		var kind = values[Kind] is { Length: > 0 } chosen ? chosen : Text(KnownProviders.All[0].Kind);
		var known = KnownProviders.All.FirstOrNone(x => Text(x.Kind) == kind);
		var keyless = known.Match(fNone: () => IsKeyless(values), fSome: x => !x.SupportsTsig);
		var form = Build("Add a provider", Links.NewProvider, values);
		var choice = Form.Select(
			Kind,
			"Provider",
			kind,
			[
				.. KnownProviders.All
					.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
					.Select(x => (Text(x.Kind), x.Name)),
				(Text(ProviderKind.Other), "Other"),
			]) with
		{
			Hint = "Add each provider once." +
				(keyless ? "" : " Rivendell makes a key for every zone that you choose it for."),
			ReloadUrl = Links.NewProvider,
		};
		return form with
		{
			Fields =
			[
				choice,
				.. kind == Text(ProviderKind.Other) ? WithTsig(form.Fields, Links.NewProvider, values) : [],
			],
			Warnings = keyless ? [NoTsig] : [],
		};
	}

	private static string Text(ProviderKind kind) =>
		kind.ToString();

	private static FormModel EditForm(Provider provider, FormValues values)
	{
		var url = Links.Provider(provider);
		var canChange = provider.Kind == ProviderKind.Other;
		var form = Build($"Edit {provider.Name}", url, values);
		return form with
		{
			Subject = provider.Name,
			Fields = canChange ? WithTsig(form.Fields, url, values) : form.Fields,
			Warnings =
			[
				"Saving new nameservers publishes every zone that uses the provider." +
				(canChange
					? " So does changing whether it supports TSIG, which also removes its keys or makes new ones."
					: ""),
				.. provider.SupportsTsig && IsKeyless(provider, values) ? [NoTsig] : ImmutableArray<string>.Empty,
			],
			// there even if it can't be deleted, because that page says why (#228)
			More = new FormLink("Delete", Links.ProviderDeletion(provider), Danger: true),
		};
	}

	private static FormModel DeletionForm(
		Provider provider,
		ImmutableArray<Provider> providers,
		ImmutableArray<Zone> zones)
	{
		var form = new FormModel(
			$"Delete {provider.Name}",
			Links.ProviderDeletion(provider),
			"Delete",
			Links.Provider(provider),
			Fields: []);

		// said at once, or someone would change the registrar first and only then be refused
		if (Publish.CheckDeletion(provider, providers, zones) is Failure refused)
		{
			return form with { Submit = "", Problems = [refused.ToString()] };
		}

		var name = provider.Name;
		var used = string.Join(", ", zones
			.Where(zone => zone.Providers.Any(x => x.Provider.Id == provider.Id))
			.Select(x => ZonePages.Display(x.Name)));
		// another provider can share an address, and must still be let in
		var addresses = string.Join(", ", ProviderSetups.AtRelay(provider)
			.Except(providers.Where(x => x.Id != provider.Id).SelectMany(x => ProviderSetups.AtRelay(x))));
		// the relay doesn't start without any address, such as when only the provider that it ships with was let in
		var relay = addresses.Length > 0
			? " Then, on the remote, take these out of SECONDARIES in .env in Rivendell's folder, if they are there: " +
				$"{addresses}. Run \"docker compose up -d --wait\" there, so that the relay stops letting them in. If " +
				"no other address would be left, let another provider in first, because the relay needs at least one."
			: "";
		// the zone's own NS records named it until now, and those last a day (ZoneFile.ApexNsTtl)
		return used.Length == 0
			? form with
			{
				Warnings =
				[
					$"No zone uses {name}. If any of your zones are still there, wait until a day or two after you " +
					"took it off them, here and at the registrar, before you delete them, because someone else could " +
					$"claim a zone that you delete.{relay}",
				],
			}
			: form with
			{
				Fields = [Form.Tick(Gone, $"{name}'s nameservers have gone from the registrar", FormValues.Empty)],
				Warnings =
				[
					$"These zones use {name}: {used}. First, check that each one has another provider that is green " +
					"under Status on the zone's page, and whose nameservers the registrar lists, or the domain will stop " +
					$"working. Then remove {name}'s nameservers at the registrar, and wait for the old ones to age " +
					"out, which can take a day or two. Rivendell does not check the registrar for you.",
					$"Deleting {name} takes it off those zones" +
					(provider.SupportsTsig ? ", deletes their keys for it," : "") + " and publishes them again. " +
					$"Afterwards, wait another day before you delete the zones at {name}, because some visitors are " +
					$"still sent there, and someone else could claim a zone that you delete.{relay}",
				],
			};
	}

	// beside the name, which is the first field
	private static ImmutableArray<FormField> WithTsig(ImmutableArray<FormField> fields, string url, FormValues values)
	{
		var ticked = new FormValues(values.Values.SetItem(SupportsTsig, IsKeyless(values) ? "" : Form.Ticked));
		return
		[
			fields[0] with { Width = 6 },
			new(TsigAsked, string.Empty, FieldKind.Hidden, Form.Ticked),
			Form.Tick(SupportsTsig, "Provider supports TSIG", ticked) with
			{
				Hint = "Untick this only if the provider has nowhere to enter a TSIG key.",
				ReloadUrl = url,
				Width = 6,
			},
			.. fields[1..],
		];
	}

	// a browser leaves out a box that isn't ticked, so without the hidden field, a form that never had the box would
	// let a provider in without a key
	private static bool IsKeyless(FormValues values) =>
		values[TsigAsked] == Form.Ticked && values[SupportsTsig] != Form.Ticked;

	// it can't be changed for a known provider, so its form has no box
	private static bool IsKeyless(Provider provider, FormValues values) =>
		provider.Kind == ProviderKind.Other ? IsKeyless(values) : !provider.SupportsTsig;

	private static FormModel Build(string title, string url, FormValues values)
	{
		return new(
			title,
			url,
			"Save",
			Links.Providers,
			[
				Field(ProblemField.Name, "Name", FieldKind.Text, "Such as Hetzner."),
				Field(
					ProblemField.Nameservers,
					"Nameserver names",
					FieldKind.Lines,
					"One on each line. Published as each zone's NS records."),
				Field(
					ProblemField.NsAddresses,
					"Nameserver addresses",
					FieldKind.Lines,
					"One on each line. For checking that they are up to date, and for transfers and notifies if you leave " +
					"those addresses empty."),
				Field(
					ProblemField.TransferIps,
					"Transfer addresses",
					FieldKind.Lines,
					"One on each line. Where it copies zones from. The relay must let these in, as a zone's settings say how " +
					"to do. Leave it empty if they are the same as the nameserver addresses."),
				Field(
					NotifyIps,
					"Notify addresses",
					FieldKind.Lines,
					"One on each line. Where to say that a zone has changed. Leave it empty if they are the same as the " +
					"nameserver addresses."),
			]);

		FormField Field(string key, string label, FieldKind kind, string hint) =>
			new(key, label, kind, values[key]) { Hint = hint, Width = kind == FieldKind.Lines ? 6 : 12 };
	}

	private static FormValues Values(Provider provider)
	{
		return new(ImmutableDictionary<string, string>.Empty
			.Add(ProblemField.Name, provider.Name)
			.Add(ProblemField.Nameservers, Lines(provider.NsNames))
			.Add(ProblemField.NsAddresses, Lines(provider.NsAddresses))
			.Add(ProblemField.TransferIps, Lines(provider.TransferIps))
			.Add(NotifyIps, Lines(provider.NotifyIps))
			.Add(TsigAsked, Form.Ticked)
			.Add(SupportsTsig, provider.SupportsTsig ? Form.Ticked : ""));

		static string Lines<T>(ImmutableArray<T> items) =>
			string.Join('\n', items);
	}

	private static Result<Provider> ReadNew(FormValues values) =>
		values[Kind] == Text(ProviderKind.Other)
			? Read(values, IsKeyless(values))
			: KnownProviders.All.FirstOrNone(x => Text(x.Kind) == values[Kind]).Match(
				fNone: () => Form.All<Provider>(
					[new(M.None, Kind, "Choose one of these")], () => R.Fail("There is no provider to add")),
				fSome: R.Wrap);

	private static Result<Provider> Read(FormValues values, bool keyless)
	{
		var name = values.Required(ProblemField.Name);
		var nsNames = List(ProblemField.Nameservers, DomainName.Parse);
		var nsAddresses = List(ProblemField.NsAddresses, Address);
		var transferIps = List(ProblemField.TransferIps, Address);
		var notifyIps = List(NotifyIps, Address);

		return
			from provider in Form.All(
				[
					.. Form.Check(ProblemField.Name, name),
					.. Form.Check(ProblemField.Nameservers, nsNames),
					.. Form.Check(ProblemField.NsAddresses, nsAddresses),
					.. Form.Check(ProblemField.TransferIps, transferIps),
					.. Form.Check(NotifyIps, notifyIps),
				],
				() =>
					from n in name
					from names in nsNames
					from addresses in nsAddresses
					from transfers in transferIps
					from notifies in notifyIps
					select new Provider(
						Id: 0,
						ProviderKind.Other,
						n,
						names,
						addresses,
						transfers,
						notifies,
						SupportsTsig: !keyless))
			from valid in Form.All(ZoneRules.ValidateProvider(provider), () => R.Wrap(provider))
			select valid;

		Result<ImmutableArray<T>> List<T>(string key, Func<string, Result<T>> parse) =>
			values.Items(key).Select(parse).Collect().Map(x => x.ToImmutableArray());
	}

	// as strict as an address in a record, because these are written into zones.conf
	private static Result<IPAddress> Address(string text) =>
		RDataText.Parse(text.Contains(':') ? "AAAA" : "A", text) switch
		{
			Ok<RData>(A(var address)) => address,
			Ok<RData>(Aaaa(var address)) => address,
			_ => R.Fail("'{Address}' is not an IP address", text).WithKind(FailureKind.Invalid),
		};
}
