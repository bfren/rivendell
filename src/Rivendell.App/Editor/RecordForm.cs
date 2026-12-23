// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// The form that adds, edits and deletes records, shown on the zone's page.
/// </summary>
public static class RecordForm
{
	/// <summary>
	/// The ID of a record that is being added.
	/// </summary>
	public const long NewId =
		-1;

	/// <summary>
	/// The ID of the element that the form for a new record opens in.
	/// </summary>
	public const string NewPlace =
		"record-new";

	/// <summary>
	/// The types that can be added and edited. The others are only shown (design §10).
	/// </summary>
	internal static readonly ImmutableArray<string> Types =
		["A", "AAAA", "CNAME", "MX", "TXT", "SRV", "CAA"];

	private const string Type =
		"type";

	// the address when the form was opened, to tell whether it has been edited since
	private const string Opened =
		"opened";

	// the address and TTL that were there when DDNS was ticked, and the address it filled in, or empty if it isn't ticked
	private const string TypedData =
		"typed-data";

	private const string TypedTtl =
		"typed-ttl";

	private const string FilledIn =
		"filled-in";

	private const string Comment =
		"comment";

	// ticked to change the TTL of every record with the same name and type
	private const string WholeSet =
		"whole-set";

	// the preference of an MX record too, so it is kept when the type changes
	private const string Priority =
		"priority";

	private const string Weight =
		"weight";

	private const string Port =
		"port";

	private const string Flags =
		"flags";

	private const string Tag =
		"tag";

	/// <summary>
	/// Return a zone's page with the form open on it.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="recordId">The record to edit, or <see cref="NewId"/> to add one.</param>
	/// <param name="values">What has been filled in already, such as before the type was changed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if there is no such zone or record, or it can't be edited.</returns>
	public static Task<Result<ZonePage>> ViewAsync(
		long zoneId,
		long recordId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from start in Start(zone, recordId).AsTask()
		from home in deps.HomeAddress(ct)
		let filled = WithHomeAddress(start, start.With(values), home)
		let focus = values.Values.IsEmpty // when a field loads the form again, the cursor stays in that field
		from page in PageAsync(zone, recordId, filled, [], focus, deps, ct)
		select page;

	/// <summary>
	/// Add or change a record.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="recordId">The record to change, or <see cref="NewId"/> to add one.</param>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The zone's page to go to, or the form again if the change was refused, or a failure if there is no such zone or
	/// record, or it can't be edited.
	/// </returns>
	public static async Task<Result<Submitted<ZonePage>>> SaveAsync(
		long zoneId,
		long recordId,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct)
	{
		// DDNS may have been unticked just before saving, when the form had no time to load again
		var change = new EditZone(
			zoneId,
			zone =>
				from start in Start(zone, recordId)
				from changed in Put(zone, recordId, WithoutHomeAddress(start, values))
				select changed,
			PublishReason.Edit);
		return await deps.Publish(change) switch
		{
			Ok<Published> =>
				new Done<ZonePage>(Links.Zone(zoneId)),
			Failure failure =>
				await (
					from zone in deps.Zone(zoneId, ct)
					from start in Start(zone, recordId).AsTask()
					let sent = WithoutHomeAddress(start, values)
					from page in PageAsync(zone, recordId, sent, Problems.In(failure), focus: true, deps, ct)
					select (Submitted<ZonePage>)new Again<ZonePage>(page)),
		};
	}

	/// <summary>
	/// Delete a record.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="recordId">The record's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <returns>
	/// The zone's page to go to, or a failure if there is no such zone or record, it can't be edited or the zone can't
	/// be published without it.
	/// </returns>
	public static Task<Result<Submitted<ZonePage>>> DeleteAsync(long zoneId, long recordId, EditorDeps deps) =>
		deps.Publish(new EditZone(
			zoneId,
			zone =>
				from record in Find(zone, recordId)
				select zone with { Records = zone.Records.Remove(record) },
			PublishReason.Edit))
			.MapAsync(_ => (Submitted<ZonePage>)new Done<ZonePage>(Links.Zone(zoneId), "Deleted"));

	/// <summary>
	/// Check whether the form can edit a record.
	/// </summary>
	/// <param name="record">The record.</param>
	/// <returns>False for a delegation, and for a type or CAA tag with no fields of its own.</returns>
	internal static bool CanEdit(Record record) =>
		record.Data is not (Ns or Raw);

	/// <summary>
	/// Return the ID of the element that a record is in, which is also where its form opens.
	/// </summary>
	/// <param name="recordId">The record's ID, or <see cref="NewId"/>.</param>
	/// <returns>The ID.</returns>
	internal static string PlaceOf(long recordId) =>
		recordId == NewId ? NewPlace : "record-" + Form.Text(recordId);

	private static Task<Result<ZonePage>> PageAsync(
		Zone zone,
		long recordId,
		FormValues values,
		ImmutableArray<Problem> refused,
		bool focus,
		EditorDeps deps,
		CancellationToken ct) =>
		from type in TypeOf(zone, recordId, values).AsTask()
		from pending in deps.Pending(ct)
		from home in deps.HomeAddress(ct)
		let own = refused.Where(x => x.RecordId.Match(fNone: () => true, fSome: id => id == recordId))
		let form = Build(zone, recordId, type, values, home).With(own)
		let seen = deps.Seen(zone.Id)
		from setups in ProviderSetups.AllAsync(zone, seen, deps, ct)
		select ZonePages.Page(
			zone,
			pending.Contains(zone.Name),
			seen,
			setups,
			focus ? form.WithFocus() : form,
			recordId,
			refused);

	private static Result<Record> Find(Zone zone, long recordId) =>
		zone.Records.FirstOrNone(x => x.Id == recordId)
			.ToResult(() => R.Fail("The zone no longer has that record").WithKind(FailureKind.NotFound))
			.Bind(x => CanEdit(x)
				? R.Wrap(x)
				: R.Fail("{Type} records can't be changed here yet", RDataText.TypeOf(x.Data))
					.WithKind(FailureKind.Invalid));

	// the type of a saved record can't be changed, so what the form says about it is ignored
	private static Result<string> TypeOf(Zone zone, long recordId, FormValues values) =>
		recordId != NewId ? Find(zone, recordId).Map(x => RDataText.TypeOf(x.Data))
			: Types.Contains(values[Type]) ? values[Type]
			: R.Fail("'{Type}' is not a type that can be added", values[Type]).WithKind(FailureKind.Invalid);

	// what the form holds when it is opened
	private static Result<FormValues> Start(Zone zone, long recordId)
	{
		return recordId == NewId
			? From(
				(Type, Types[0]),
				(ProblemField.Ttl, Form.Text(zone.DefaultTtl)),
				(Priority, "10"),
				(Weight, "0"),
				(Flags, "0"),
				(Tag, "issue"))
			: Find(zone, recordId).Map(x => From(
				[
					(ProblemField.Name, x.Name.Value),
					(ProblemField.Ttl, Form.Text(x.Ttl)),
					(ProblemField.Ddns, x.Ddns is Some<string> ? Form.Ticked : ""),
					(Comment, x.Comment.UnwrapOr("")),
					.. Fields(x.Data),
					(Opened, x.Data is A ? RDataText.Render(x.Data) : ""),
				]));
	}

	private static FormValues From(params IEnumerable<(string Key, string Value)> values) =>
		new(values.ToImmutableDictionary(x => x.Key, x => x.Value));

	// ticking DDNS fills in home's address and a short TTL (#102). A record that had it already is left alone
	private static FormValues WithHomeAddress(FormValues start, FormValues values, Maybe<IPAddress> home)
	{
		return UsesDdns(values) && start[ProblemField.Ddns] != Form.Ticked && values[TypedTtl].Length == 0
			? values.With(Fill())
			: WithoutHomeAddress(start, values);

		FormValues Fill()
		{
			var address = home.Match(fNone: () => values[ProblemField.Data].Trim(), fSome: x => x.ToString());
			return From(
				(TypedData, values[ProblemField.Data]),
				(TypedTtl, values[ProblemField.Ttl]),
				(FilledIn, address),
				(ProblemField.Data, address),
				(ProblemField.Ttl, SuggestedTtl(start, values[ProblemField.Ttl])));
		}
	}

	// unticking DDNS, or choosing a type that doesn't have the box, puts back what was there, but keeps what was changed
	// after ticking it
	private static FormValues WithoutHomeAddress(FormValues start, FormValues values) =>
		UsesDdns(values) || values[TypedTtl].Length == 0
			? values
			: values.With(From(
				(ProblemField.Data, values[ProblemField.Data].Trim() == values[FilledIn]
					? values[TypedData]
					: values[ProblemField.Data]),
				(ProblemField.Ttl, values[ProblemField.Ttl] == SuggestedTtl(start, values[TypedTtl])
					? values[TypedTtl]
					: values[ProblemField.Ttl]),
				(TypedData, ""),
				(TypedTtl, ""),
				(FilledIn, "")));

	// a saved record's form doesn't send its type, and only an A record has the box
	private static bool UsesDdns(FormValues values) =>
		values[Type] is "A" or "" && values[ProblemField.Ddns] == Form.Ticked;

	// the same TTL if it isn't the one the form started with, so was chosen, or if it is short already
	private static string SuggestedTtl(FormValues start, string ttl) =>
		ttl == start[ProblemField.Ttl]
		&& M.Parse<uint>(ttl, CultureInfo.InvariantCulture).IsSomeAnd(x => x > RecordTtl.Ddns)
			? Form.Text(RecordTtl.Ddns)
			: ttl;

	private static (string Key, string Value)[] Fields(RData data) =>
		data switch
		{
			Mx(var preference, var exchange) =>
				[(Priority, Form.Text(preference)), (ProblemField.Data, exchange.Value)],
			Txt(var text) =>
				[(ProblemField.Data, text)],
			Srv(var priority, var weight, var port, var target) =>
				[
					(Priority, Form.Text(priority)),
					(Weight, Form.Text(weight)),
					(Port, Form.Text(port)),
					(ProblemField.Data, target.Value),
				],
			Caa(var flags, var tag, var value) =>
				[(Flags, Form.Text(flags)), (Tag, tag), (ProblemField.Data, value)],
			A or Aaaa or Cname or Ns or Raw =>
				[(ProblemField.Data, RDataText.Render(data))],
		};

	private static FormModel Build(
		Zone zone,
		long recordId,
		string type,
		FormValues values,
		Maybe<IPAddress> home)
	{
		var url = Links.Record(zone.Id, recordId);
		// loading the form of a saved record that uses DDNS would tick the box again, as browsers don't send an empty one
		var ddnsUrl = zone.Records.Any(x => x.Id == recordId && x.Ddns is Some<string>) ? M.None : M.Wrap(url);
		return new(
			recordId == NewId ? "Add a record" : $"Edit the {type} record",
			url,
			"Save",
			Links.Zone(zone.Id),
			[
				.. recordId == NewId
					? [Form.Select(Type, "Type", type, Types.Select(x => (x, x))) with { ReloadUrl = url, Width = 3 }]
					: ImmutableArray<FormField>.Empty,
				new(ProblemField.Name, "Name", FieldKind.Text, values[ProblemField.Name])
				{
					Hint =
						$"Relative to {ZonePages.Display(zone.Name)}. Leave it empty, or type @, for the zone itself.",
					Width = recordId == NewId ? 5 : 8, // a saved record's type can't be changed, so it has no field
				},
				Form.Ttl(ProblemField.Ttl, "TTL", values[ProblemField.Ttl]) with { Width = 4 },
				.. WholeSetField(zone, recordId, type, values),
				.. DataFields(type, ddnsUrl, home is Some<IPAddress>, values),
				new(Comment, "Comment", FieldKind.Text, values[Comment]) { Hint = "Never published." },
			])
		{
			Place = PlaceOf(recordId),
		};
	}

	private static ImmutableArray<FormField> DataFields(
		string type,
		Maybe<string> ddnsUrl,
		bool homeIsKnown,
		FormValues values)
	{
		return type switch
		{
			"A" =>
				[
					Data("IPv4 address") with { Width = 4 },
					Ddns(),
					Hidden(Opened),
					Hidden(TypedData),
					Hidden(TypedTtl),
					Hidden(FilledIn),
				],
			"AAAA" => [Data("IPv6 address")],
			"CNAME" => [Target()],
			"MX" => [Number(Priority, "Preference"), Target() with { Width = 10 }],
			"TXT" =>
				[
					Data("Text", "Without quotes. Long text is split up when it is published.") with
					{
						Kind = FieldKind.LongText,
					},
				],
			"SRV" =>
				[
					Number(Priority, "Priority"),
					Number(Weight, "Weight"),
					Number(Port, "Port"),
					Target() with { Width = 6 },
				],
			"CAA" =>
				[
					Form.Select(
						Flags,
						"Flags",
						values[Flags],
						[("0", "0"), ("128", "128: refuse if the tag is not understood")]) with { Width = 4 },
					Form.Select(
						Tag,
						"Tag",
						values[Tag],
						[
							("issue", "issue: who can issue certificates"),
							("issuewild", "issuewild: who can issue wildcard certificates"),
							("iodef", "iodef: where to report a refused request"),
						]) with { Width = 4 },
					Data("Value", "Such as letsencrypt.org, or mailto:me@example.com for iodef.") with { Width = 4 },
				],
			_ => [],
		};

		FormField Data(string label, string hint = "") =>
			new(ProblemField.Data, label, FieldKind.Text, values[ProblemField.Data]) { Hint = hint };

		FormField Target() =>
			Data("Target", "A name with no dot is in this zone. A name with a dot is already complete.");

		FormField Number(string key, string label) =>
			new(key, label, FieldKind.Number, values[key]) { Width = 2 };

		FormField Hidden(string key) =>
			new(key, "", FieldKind.Hidden, values[key]);

		FormField Ddns() =>
			Form.Tick(ProblemField.Ddns, "Use my home IP address (DDNS)", values) with
			{
				Hint = (homeIsKnown
						? "The address is then home's, and is updated whenever that changes. "
						: "Home's address has not been seen yet, so type any address: home's replaces it once it is seen. ")
					+ $"The TTL should be {Form.Duration(RecordTtl.Ddns)}, so that everyone soon sees a new address.",
				Width = 8,
				ReloadUrl = ddnsUrl, // to fill in the address and TTL, or put back what was there
			};
	}

	// asks before changing other records, because a set can have only one TTL (design §4.6)
	private static ImmutableArray<FormField> WholeSetField(Zone zone, long recordId, string type, FormValues values)
	{
		var others =
			from name in OwnerName.ParseIn(values[ProblemField.Name], zone.Name)
			from ttl in values.Number<uint>(ProblemField.Ttl)
			select zone.Records.Count(x => x.Id != recordId && InSet(x, name, type) && x.Ttl != ttl);

		return others.UnwrapOr(0) is > 0 and var count
			? [Form.Tick(WholeSet, $"Change the TTL of the other {type} records at this name too ({count})", values)]
			: [];
	}

	private static bool InSet(Record record, OwnerName name, string type) =>
		record.Name == name && RDataText.TypeOf(record.Data) == type;

	private static Result<Zone> Put(Zone zone, long recordId, FormValues values) =>
		from type in TypeOf(zone, recordId, values)
		from record in Read(zone.Name, recordId, type, values)
		let current = WithCurrentAddress(zone, record, values)
		let others = zone.Records.Where(x => x.Id != recordId)
		select zone with
		{
			Records =
			[
				.. values[WholeSet] == Form.Ticked
					? others.Select(x => InSet(x, record.Name, type) ? x with { Ttl = record.Ttl } : x)
					: others,
				current,
			],
		};

	// DDNS may have changed the address since the form was opened, so one that wasn't edited is left as it is now
	private static Record WithCurrentAddress(Zone zone, Record record, FormValues values) =>
		record.Data is A && values[ProblemField.Data].Trim() == values[Opened]
			? zone.Records
				.FirstOrNone(x => x.Id == record.Id)
				.Match(fNone: () => record, fSome: x => record with { Data = x.Data })
			: record;

	private static Result<Record> Read(DomainName zone, long recordId, string type, FormValues values)
	{
		var name = OwnerName.ParseIn(values[ProblemField.Name], zone);
		var ttl = values.Number<uint>(ProblemField.Ttl);
		var (data, problems) = ReadData(type, values, zone);

		return Form.All(
			[.. Form.Check(ProblemField.Name, name), .. Form.Check(ProblemField.Ttl, ttl), .. problems],
			() =>
				from n in name
				from t in ttl
				from d in data
				select new Record(
					recordId,
					n,
					t,
					d,
					Ddns: d is A && values[ProblemField.Ddns] == Form.Ticked ? HomeIp.Source : M.None,
					Comment: values[Comment].Trim() is { Length: > 0 } comment ? comment : M.None));
	}

	private static (Result<RData> Data, IEnumerable<Problem> Problems) ReadData(
		string type,
		FormValues values,
		DomainName zone)
	{
		var text = values.Required(ProblemField.Data);
		var priority = values.Number<ushort>(Priority);
		var weight = values.Number<ushort>(Weight);
		var port = values.Number<ushort>(Port);
		var target = text.Bind(x => DomainName.ParseTarget(x, zone));

		return type switch
		{
			"A" or "AAAA" =>
				Checked(text.Bind(x => RDataText.Parse(type, x))),
			"CNAME" =>
				Checked(from t in target select (RData)new Cname(t)),
			"MX" =>
				(
					from p in priority from t in target select (RData)new Mx(p, t),
					[.. Form.Check(Priority, priority), .. Form.Check(ProblemField.Data, target)]),
			"SRV" =>
				(
					from p in priority
					from w in weight
					from o in port
					from t in target
					select (RData)new Srv(p, w, o, t),
					[
						.. Form.Check(Priority, priority),
						.. Form.Check(Weight, weight),
						.. Form.Check(Port, port),
						.. Form.Check(ProblemField.Data, target),
					]),
			"CAA" =>
				Checked(
					from f in values.Number<byte>(Flags)
					select (RData)new Caa(f, values[Tag], values[ProblemField.Data].Trim())),
			// TXT: not trimmed, because space around it is part of the text. A line break is only from pasting, but
			// ReplaceLineEndings would take out other characters too
			_ =>
				Checked(text.Map(_ => (RData)new Txt(values[ProblemField.Data].Replace("\r", "").Replace("\n", "")))),
		};

		static (Result<RData>, IEnumerable<Problem>) Checked(Result<RData> data) =>
			(data, Form.Check(ProblemField.Data, data));
	}
}
