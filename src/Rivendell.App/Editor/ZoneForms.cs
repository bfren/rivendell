// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for a zone's settings.
/// </summary>
/// <param name="Form">The form that changes them.</param>
/// <param name="Pending">Whether BIND has yet to be told about a change, such as a new key.</param>
/// <param name="Setups">How to set the zone up at each provider that is saved for it.</param>
public sealed record SettingsPage(FormModel Form, bool Pending, ImmutableArray<ProviderSetup> Setups);

/// <summary>
/// The forms that add a zone, change its settings and remove it.
/// </summary>
public static class ZoneForms
{
	private const uint NewDefaultTtl =
		3600;

	private const string Gone =
		"gone";

	// the nameservers that the settings form shows, ticked or not
	private const string Shown =
		"nameservers-shown";

	/// <summary>
	/// Return the form that adds a zone.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The form, or a failure if the database can't be read.</returns>
	public static Task<Result<FormModel>> NewAsync(EditorDeps deps, CancellationToken ct) =>
		from providers in deps.Providers(ct)
		select NewForm(providers, FormValues.Empty);

	/// <summary>
	/// Add a zone, with no records.
	/// </summary>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The new zone's page to go to, or the form again if it was refused, or a failure if the database can't be read.
	/// </returns>
	public static Task<Result<Submitted<FormModel>>> AddAsync(
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from providers in deps.Providers(ct)
		from submitted in SubmitAsync(
			from zone in ReadNew(providers, values).AsTask()
			from added in deps.Publish(new AddZone(zone, PublishReason.Edit))
				.MapFailureAsync(x => NameInUse(x, "zone"))
			select Links.Zone(added.Zones[0].Id),
			NewForm(providers, values))
		select submitted;

	/// <summary>
	/// Return the form that changes a zone's SOA, default TTL, providers and nameservers, and how to set it up at each
	/// provider.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The page, or a failure if there is no such zone or it can't be read.</returns>
	public static Task<Result<SettingsPage>> SettingsAsync(long zoneId, EditorDeps deps, CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from providers in deps.Providers(ct)
		from pending in deps.Pending(ct)
		from setups in ProviderSetups.AllAsync(zone, deps.Seen(zoneId), deps, ct)
		select new SettingsPage(SettingsForm(zone, providers, Settings(zone)), pending.Contains(zone.Name), setups);

	/// <summary>
	/// Change a zone's SOA, default TTL, providers and nameservers.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The settings again, which now say how to set up a provider that was added, or the form as it was typed if it was
	/// refused, or a failure if there is no such zone or it can't be read.
	/// </returns>
	public static Task<Result<Submitted<SettingsPage>>> SaveSettingsAsync(
		long zoneId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from providers in deps.Providers(ct)
		from pending in deps.Pending(ct)
		from setups in ProviderSetups.AllAsync(zone, deps.Seen(zoneId), deps, ct)
		from submitted in SubmitAsync(
			deps.Publish(new EditZone(zoneId, x => ReadSettings(x, providers, values), PublishReason.Edit))
				.MapAsync(_ => Links.Settings(zoneId)),
			SettingsForm(zone, providers, values),
			form => new SettingsPage(form, pending.Contains(zone.Name), setups))
		select submitted;

	/// <summary>
	/// Return the form that removes a zone.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The form, or a failure if there is no such zone or it can't be read.</returns>
	public static Task<Result<FormModel>> RemovalAsync(long zoneId, EditorDeps deps, CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		select RemovalForm(zone);

	/// <summary>
	/// Remove a zone, if the form says that its delegation has gone.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="values">What was ticked.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The list of zones to go to, or the form again if it was refused, or a failure if there is no such zone or it
	/// can't be read.
	/// </returns>
	public static Task<Result<Submitted<FormModel>>> RemoveAsync(
		long zoneId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from submitted in SubmitAsync(
			from gone in Form.All(
				values[Gone] == Form.Ticked ? [] : [new(M.None, Gone, "Tick this once it is true")],
				() => R.True).AsTask()
			from removed in deps.Publish(new RemoveZone(zoneId))
			select Links.Zones,
			RemovalForm(zone),
			"Removed")
		select submitted;

	/// <summary>
	/// Return where to go after a change, or the form with what stopped it.
	/// </summary>
	/// <param name="saving">Makes the change, and returns the page to go to.</param>
	/// <param name="form">The form, holding what was typed.</param>
	/// <param name="message">What to say has been done, in one word.</param>
	/// <returns>One or the other, and never a failure.</returns>
	internal static Task<Result<Submitted<FormModel>>> SubmitAsync(
		Task<Result<string>> saving,
		FormModel form,
		string message = "Saved") =>
		SubmitAsync(saving, form, x => x, message);

	/// <summary>
	/// Return where to go after a change, or the page with what stopped it.
	/// </summary>
	/// <typeparam name="TPage">The view model of the page the form is on.</typeparam>
	/// <param name="saving">Makes the change, and returns the page to go to.</param>
	/// <param name="form">The form, holding what was typed.</param>
	/// <param name="page">Returns the page that the form is on.</param>
	/// <param name="message">What to say has been done, in one word.</param>
	/// <returns>One or the other, and never a failure.</returns>
	private static async Task<Result<Submitted<TPage>>> SubmitAsync<TPage>(
		Task<Result<string>> saving,
		FormModel form,
		Func<FormModel, TPage> page,
		string message = "Saved") =>
		await saving switch
		{
			Ok<string>(var url) => new Done<TPage>(url, message),
			Failure failure => new Again<TPage>(page(form.With(Problems.In(failure)))),
		};

	/// <summary>
	/// Replace the database's message about a name that is in use.
	/// </summary>
	/// <param name="failure">The failure.</param>
	/// <param name="what">What has the name, such as <c>zone</c>.</param>
	/// <returns>A failure about the form's name field, or the same one if it is about something else.</returns>
	internal static Failure NameInUse(Failure failure, string what) =>
		failure.Kind == FailureKind.Conflict
			? failure.WithMessage(
				"{Problems}",
				new Problems([Taken(what)]))
			: failure;

	/// <summary>
	/// Return the problem with a name that is in use.
	/// </summary>
	/// <param name="what">What has the name, such as <c>zone</c>.</param>
	/// <returns>A problem with the form's name field.</returns>
	internal static Problem Taken(string what) =>
		new(M.None, ProblemField.Name, $"There is already a {what} with this name");

	/// <summary>
	/// Return the field for a new zone's name.
	/// </summary>
	/// <param name="values">What the form holds.</param>
	/// <returns>The field.</returns>
	internal static FormField NameField(FormValues values) =>
		new(ProblemField.Name, "Domain name", FieldKind.Text, values[ProblemField.Name])
		{
			Hint = "Such as example.com.",
		};

	/// <summary>
	/// Return what to know before adding a zone.
	/// </summary>
	/// <param name="providers">Every provider.</param>
	/// <returns>A warning if there are no providers, or nothing.</returns>
	internal static ImmutableArray<string> ProvidersWarning(ImmutableArray<Provider> providers) =>
		providers.IsEmpty ? ["There are no providers yet. Add one first: every zone needs one."] : [];

	private static FormModel NewForm(ImmutableArray<Provider> providers, FormValues values) =>
		new(
			"Add a zone",
			Links.NewZone,
			"Add",
			Links.Zones,
			[
				NameField(values),
				Form.Providers(providers, values),
			])
		{
			Warnings = ProvidersWarning(providers),
		};

	/// <summary>
	/// Read the name and providers of a new zone.
	/// </summary>
	/// <param name="providers">Every provider.</param>
	/// <param name="values">What was typed.</param>
	/// <returns>The zone, with no records and the usual settings, or a failure that holds the problems.</returns>
	internal static Result<Zone> ReadNew(ImmutableArray<Provider> providers, FormValues values)
	{
		var name = values.Required(ProblemField.Name).Bind(DomainName.Parse);
		var contact = name.Bind(x => DomainName.Parse("hostmaster." + x.Value));
		return Form.All(
			Form.Check(ProblemField.Name, contact), // fails if the name does, or if it leaves no room for the contact
			() =>
				from n in name
				from c in contact
				select new Zone(
					Id: 0,
					n,
					Serial: 0,
					NewDefaultTtl,
					new(c, Refresh: 3600, Retry: 600, Expire: 2419200, Minimum: 300), // expire is 4 weeks
					DnssecState.Off,
					Form.Chosen([], providers, values),
					Records: []));
	}

	private static FormValues Settings(Zone zone) =>
		new(ImmutableDictionary<string, string>.Empty
			.Add(ProblemField.Contact, ToEmail(zone.Soa.Rname))
			.Add(ProblemField.DefaultTtl, Form.Text(zone.DefaultTtl))
			.Add(ProblemField.Refresh, Form.Text(zone.Soa.Refresh))
			.Add(ProblemField.Retry, Form.Text(zone.Soa.Retry))
			.Add(ProblemField.Expire, Form.Text(zone.Soa.Expire))
			.Add(ProblemField.NegativeTtl, Form.Text(zone.Soa.Minimum))
			.Add(ProblemField.Providers, string.Join(',', zone.Providers.Select(x => Form.Text(x.Provider.Id)))));

	private static FormModel SettingsForm(Zone zone, ImmutableArray<Provider> providers, FormValues values)
	{
		var nameservers = Nameservers(zone, values);
		return new(
			$"Settings of {ZonePages.Display(zone.Name)}",
			Links.Settings(zone.Id),
			"Save",
			Links.Zone(zone.Id),
			[
				Form.Providers(providers, values) with
				{
					Hint = "Those added later go last. A provider that you untick loses its key for this zone at " +
						"once, and can't copy it any more. If you choose it again later, it gets a new " +
						"key, which you must enter there again.",
				},
				nameservers,
				new(Shown, string.Empty, FieldKind.Hidden, string.Join(',', nameservers.Choices.Select(x => x.Value))),
				Form.Ttl(ProblemField.DefaultTtl, "Default TTL", values[ProblemField.DefaultTtl]) with
				{
					Hint = "What a new record starts with. It does not change the records there are.",
					Width = 4,
				},
				new(ProblemField.Contact, "Contact", FieldKind.Text, values[ProblemField.Contact])
				{
					Hint = "An email address, which is public.",
					Width = 8,
				},
				Seconds(ProblemField.Refresh, "Refresh", "How often the providers check for changes."),
				Seconds(ProblemField.Retry, "Retry", "How long they wait after a check that failed."),
				Seconds(ProblemField.Expire, "Expire", "How long they serve the zone without a successful check."),
				Seconds(ProblemField.NegativeTtl, "Negative TTL", "How long a missing name is remembered."),
			]);

		FormField Seconds(string key, string label, string hint) =>
			new(key, label + " (seconds)", FieldKind.Number, values[key]) { Hint = hint, Width = 3 };
	}

	private static FormField Nameservers(Zone zone, FormValues values)
	{
		var published = zone.Providers.SelectMany(x => WithNameservers(x, values).Nameservers).ToArray();
		return new(ProblemField.Nameservers, "Nameservers", FieldKind.Ticks, string.Empty)
		{
			Choices =
			[
				.. from chosen in zone.Providers
					from name in chosen.Provider.NsNames.Distinct()
					group chosen.Provider.Name by name into x
					select new Choice(
						x.Key.Value,
						$"{ZonePages.Display(x.Key)} ({string.Join(", ", x)})",
						published.Contains(x.Key)),
			],
			Hint = "The zone's NS records, which the registrar must list too. If it allows only a few, untick the " +
				"rest: their providers still copy the zone. The first one ticked is named in the SOA record. Those " +
				"of a provider that you add are ticked once you save. Hurricane Electric refuses a zone until the " +
				"registrar lists its nameservers, so leave some of them ticked if you use it.",
		};
	}

	// one that the form didn't show stays as it was. The form may be older than it, or be sent twice when it adds a
	// provider, and that provider would then lose all of its NS records (#249)
	private static ZoneProvider WithNameservers(ZoneProvider chosen, FormValues values)
	{
		var shown = values.Items(Shown);
		var ticked = values.Items(ProblemField.Nameservers);
		return chosen with
		{
			Omitted =
			[
				.. chosen.Provider.NsNames.Where(x =>
					shown.Contains(x.Value) ? !ticked.Contains(x.Value) : chosen.Omitted.Contains(x)),
			],
		};
	}

	private static Result<Zone> ReadSettings(Zone zone, ImmutableArray<Provider> providers, FormValues values)
	{
		var defaultTtl = values.Number<uint>(ProblemField.DefaultTtl);
		var contact = values.Required(ProblemField.Contact).Bind(FromEmail);
		var refresh = values.Number<uint>(ProblemField.Refresh);
		var retry = values.Number<uint>(ProblemField.Retry);
		var expire = values.Number<uint>(ProblemField.Expire);
		var negativeTtl = values.Number<uint>(ProblemField.NegativeTtl);

		return Form.All(
			[
				.. Form.Check(ProblemField.DefaultTtl, defaultTtl),
				.. Form.Check(ProblemField.Contact, contact),
				.. Form.Check(ProblemField.Refresh, refresh),
				.. Form.Check(ProblemField.Retry, retry),
				.. Form.Check(ProblemField.Expire, expire),
				.. Form.Check(ProblemField.NegativeTtl, negativeTtl),
			],
			() =>
				from ttl in defaultTtl
				from rname in contact
				from r in refresh
				from t in retry
				from e in expire
				from n in negativeTtl
				select zone with
				{
					DefaultTtl = ttl,
					Soa = new(rname, r, t, e, n),
					Providers =
					[
						.. Form.Chosen(zone.Providers, providers, values)
							.Select(x => WithNameservers(x, values)),
					],
				});
	}

	private static FormModel RemovalForm(Zone zone) =>
		new(
			$"Remove {ZonePages.Display(zone.Name)}",
			Links.Zone(zone.Id, "/remove"),
			"Remove",
			Links.Zone(zone.Id),
			[Form.Tick(Gone, "The delegation has gone from the registrar", FormValues.Empty)])
		{
			Warnings =
			[
				"First remove the zone's nameservers at the registrar, and wait for the old ones to age out. Until " +
				"then, someone else could add the zone at a provider and answer for it. This also deletes the zone's " +
				"records, history and its keys at the providers, and Rivendell does not check the registrar for you.",
			],
		};

	// the first label of an RNAME is the part before the @
	private static string ToEmail(DomainName rname) =>
		rname.Value.TrimEnd('.').Split('.', 2) is [var local, var host] ? $"{local}@{host}" : rname.Value;

	private static Result<DomainName> FromEmail(string text) =>
		text.Split('@') is [var local, var host] && !local.Contains('.')
			? DomainName.Parse($"{local}.{host}")
			: R.Fail("Type an email address with no dot before the @").WithKind(FailureKind.Invalid);
}
