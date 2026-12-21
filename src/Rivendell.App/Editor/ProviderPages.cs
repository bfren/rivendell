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
/// <param name="Name">The name.</param>
/// <param name="Url">The form that edits it.</param>
/// <param name="Nameservers">The names of its nameservers.</param>
/// <param name="TsigKey">The name of its TSIG key.</param>
/// <param name="Zones">The names of the zones that use it.</param>
public sealed record ProviderRow(string Name, string Url, string Nameservers, string TsigKey, string Zones);

/// <summary>
/// The list of providers, and the form that adds and edits them.
/// </summary>
public static class ProviderPages
{
	private const string NsAddresses =
		"ns-addresses";

	private const string TransferIps =
		"transfer-ips";

	private const string NotifyIps =
		"notify-ips";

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
			[
				.. providers.Select(x => new ProviderRow(
					x.Name,
					Links.Provider(x),
					string.Join(", ", x.NsNames.Select(ZonePages.Display)),
					x.TsigKey,
					string.Join(
						", ",
						zones.Where(z => z.Providers.Any(p => p.Id == x.Id)).Select(z => ZonePages.Display(z.Name))))),
			],
			providers.IsEmpty ? NoProviders : M.None);

	/// <summary>
	/// Return the form that adds a provider.
	/// </summary>
	/// <returns>The form.</returns>
	public static FormModel New() =>
		NewForm(FormValues.Empty);

	/// <summary>
	/// Add a provider.
	/// </summary>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <returns>The list of providers to go to, or the form again if it was refused.</returns>
	public static Task<Result<Submitted<FormModel>>> AddAsync(FormValues values, EditorDeps deps) =>
		SubmitAsync(values, x => deps.Publish(new AddProvider(x)), NewForm(values));

	/// <summary>
	/// Return the form that edits a provider.
	/// </summary>
	/// <param name="providerId">The provider's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The form, or a failure if there is no such provider or the database can't be read.</returns>
	public static Task<Result<FormModel>> EditAsync(long providerId, EditorDeps deps, CancellationToken ct) =>
		from provider in FindAsync(providerId, deps, ct)
		select EditForm(provider, Values(provider));

	/// <summary>
	/// Change a provider, and publish every zone that uses it.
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
			values, x => deps.Publish(new EditProvider(providerId, _ => x)), EditForm(provider, values))
		select submitted;

	private static Task<Result<Submitted<FormModel>>> SubmitAsync(
		FormValues values,
		Func<Provider, Task<Result<Published>>> publish,
		FormModel form) =>
		ZoneForms.SubmitAsync(
			from provider in Read(values).AsTask()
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
		from provider in providers.FirstOrNone(x => x.Id == providerId)
			.ToResult(() => R.Fail("There is no provider with ID {Id}", providerId).WithKind(FailureKind.NotFound))
			.AsTask()
		select provider;

	private static FormModel NewForm(FormValues values) =>
		Build("Add a provider", Links.NewProvider, values);

	private static FormModel EditForm(Provider provider, FormValues values) =>
		Build($"Edit {provider.Name}", Links.Provider(provider), values) with
		{
			Warning = "Saving this publishes every zone that uses the provider.",
		};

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
					"Published as each zone's NS records."),
				Field(NsAddresses, "Nameserver addresses", FieldKind.Lines, "For checking that they are up to date."),
				Field(
					TransferIps,
					"Transfer addresses",
					FieldKind.Lines,
					"Where it copies zones from. The relay, the tunnel and BIND must each list these."),
				Field(NotifyIps, "Notify addresses", FieldKind.Lines, "Where to say that a zone has changed."),
				Field(
					ProblemField.TsigKey,
					"TSIG key name",
					FieldKind.Text,
					"Only the name. The secret stays in BIND's own configuration."),
			]);

		FormField Field(string key, string label, FieldKind kind, string hint) =>
			new(key, label, kind, values[key]) { Hint = hint };
	}

	private static FormValues Values(Provider provider)
	{
		return new(ImmutableDictionary<string, string>.Empty
			.Add(ProblemField.Name, provider.Name)
			.Add(ProblemField.Nameservers, Lines(provider.NsNames))
			.Add(NsAddresses, Lines(provider.NsAddresses))
			.Add(TransferIps, Lines(provider.TransferIps))
			.Add(NotifyIps, Lines(provider.NotifyIps))
			.Add(ProblemField.TsigKey, provider.TsigKey));

		static string Lines<T>(ImmutableArray<T> items) =>
			string.Join('\n', items);
	}

	private static Result<Provider> Read(FormValues values)
	{
		var name = values.Required(ProblemField.Name);
		var nsNames = List(ProblemField.Nameservers, DomainName.Parse);
		var nsAddresses = List(NsAddresses, Address);
		var transferIps = List(TransferIps, Address);
		var notifyIps = List(NotifyIps, Address);

		return
			from provider in Form.All(
				[
					.. Form.Check(ProblemField.Name, name),
					.. Form.Check(ProblemField.Nameservers, nsNames),
					.. Form.Check(NsAddresses, nsAddresses),
					.. Form.Check(TransferIps, transferIps),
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
						n,
						names,
						addresses,
						transfers,
						notifies,
						values[ProblemField.TsigKey].Trim()))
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
