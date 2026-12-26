// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// A link beside a form's buttons, to something related, such as what is worth reading before it is sent.
/// </summary>
/// <param name="Text">What the link says.</param>
/// <param name="Url">Where it goes.</param>
/// <param name="Danger">Whether it leads to something that can't be undone.</param>
public sealed record FormLink(string Text, string Url, bool Danger = false);

/// <summary>
/// A form, ready to show. One view shows them all.
/// </summary>
/// <param name="Title">What the form does.</param>
/// <param name="Url">The address of the form, which is also where it is sent.</param>
/// <param name="Submit">The text of the button that sends it, or an empty string if it can't be sent.</param>
/// <param name="CancelUrl">Where to go instead.</param>
/// <param name="Fields">The fields, in order.</param>
public sealed record FormModel(
	string Title,
	string Url,
	string Submit,
	string CancelUrl,
	ImmutableArray<FormField> Fields)
{
	/// <summary>
	/// Gets the ID that a field outside the form names it by, or <c>None</c> if every field is inside.
	/// </summary>
	public Maybe<string> Id { get; init; }

	/// <summary>
	/// Gets the name of what the form is about, for the title of its page, or <c>None</c> to use the form's title.
	/// </summary>
	public Maybe<string> Subject { get; init; }

	/// <summary>
	/// Gets what to know before sending the form. Each is shown apart from the others.
	/// </summary>
	public ImmutableArray<string> Warnings { get; init; } =
		[];

	/// <summary>
	/// Gets the problems that are not about one of the fields.
	/// </summary>
	public ImmutableArray<string> Problems { get; init; } =
		[];

	/// <summary>
	/// Gets the ID of the element that the form opens and closes in, without the rest of the page changing, or
	/// <c>None</c> if the form is a page of its own.
	/// </summary>
	public Maybe<string> Place { get; init; }

	/// <summary>
	/// Gets a link to show beside the buttons, if there is one.
	/// </summary>
	public Maybe<FormLink> More { get; init; }

	/// <summary>
	/// Return the form with the cursor in the first field that has a problem, or in the first of all if none has.
	/// </summary>
	/// <returns>The form.</returns>
	internal FormModel WithFocus()
	{
		var field = Fields.FirstOrNone(x => !x.Problems.IsEmpty)
			.OrElse(() => Fields.FirstOrNone(x => x.Kind != FieldKind.Hidden));
		return this with
		{
			Fields = [.. Fields.Select(x => x with { Focus = field.IsSomeAnd(f => ReferenceEquals(x, f)) })],
		};
	}

	/// <summary>
	/// Return the form with each problem beside the field it is about, or at the top if it has no such field.
	/// </summary>
	/// <param name="problems">The problems.</param>
	/// <returns>The form.</returns>
	internal FormModel With(IEnumerable<Problem> problems)
	{
		var messages = problems.Distinct().ToLookup(x => x.Field, x => x.Message);
		return this with
		{
			Fields = [.. Fields.Select(x => x with { Problems = [.. messages[x.Key]] })],
			Problems = [.. messages.Where(x => !Fields.Any(f => f.Key == x.Key)).SelectMany(x => x)],
		};
	}
}

/// <summary>
/// How a field is filled in.
/// </summary>
public enum FieldKind
{
	/// <summary>One line of text.</summary>
	Text,

	/// <summary>One line of text that can be long, so it is shown on as many lines as it needs.</summary>
	LongText,

	/// <summary>A whole number.</summary>
	Number,

	/// <summary>Several lines of text.</summary>
	Lines,

	/// <summary>One of <see cref="FormField.Choices"/>.</summary>
	Select,

	/// <summary>Any number of <see cref="FormField.Choices"/>.</summary>
	Ticks,

	/// <summary>It can't be seen or filled in, only sent.</summary>
	Hidden,
}

/// <summary>
/// One field of a form.
/// </summary>
/// <param name="Key">The name it is sent with.</param>
/// <param name="Label">What to call it.</param>
/// <param name="Kind">How it is filled in.</param>
/// <param name="Value">What it holds. Choices say for themselves whether they are selected.</param>
public sealed record FormField(string Key, string Label, FieldKind Kind, string Value)
{
	/// <summary>
	/// Gets what can be chosen.
	/// </summary>
	public ImmutableArray<Choice> Choices { get; init; } =
		[];

	/// <summary>
	/// Gets how to fill it in, or an empty string.
	/// </summary>
	public string Hint { get; init; } =
		string.Empty;

	/// <summary>
	/// Gets how many twelfths of a line it takes on a wide screen. On a narrow one, every field has a line of its own.
	/// </summary>
	public int Width { get; init; } =
		12;

	/// <summary>
	/// Gets where to load the form from again when the field changes, because the other fields depend on it.
	/// </summary>
	public Maybe<string> ReloadUrl { get; init; }

	/// <summary>
	/// Gets whether the cursor starts in it.
	/// </summary>
	public bool Focus { get; init; }

	/// <summary>
	/// Gets what is wrong with it.
	/// </summary>
	public ImmutableArray<string> Problems { get; init; } =
		[];
}

/// <summary>
/// Something to choose in a field.
/// </summary>
/// <param name="Value">The value sent if it is chosen.</param>
/// <param name="Label">What to call it.</param>
/// <param name="Selected">Whether it is chosen.</param>
public sealed record Choice(string Value, string Label, bool Selected);

/// <summary>
/// What happened to a form that was sent.
/// </summary>
/// <typeparam name="TPage">The view model of the page the form is on.</typeparam>
public closed record Submitted<TPage>;

/// <summary>
/// The change was saved.
/// </summary>
/// <typeparam name="TPage">The view model of the page the form is on.</typeparam>
/// <param name="Url">The page to go to.</param>
/// <param name="Message">What to say there has been done, in one word.</param>
public sealed record Done<TPage>(string Url, string Message = "Saved") : Submitted<TPage>;

/// <summary>
/// The change was refused.
/// </summary>
/// <typeparam name="TPage">The view model of the page the form is on.</typeparam>
/// <param name="Page">The page again, with what was typed and what is wrong with it.</param>
public sealed record Again<TPage>(TPage Page) : Submitted<TPage>;

/// <summary>
/// Nothing was wrong with what was sent, but it has to be confirmed before it is saved.
/// </summary>
/// <typeparam name="TPage">The view model of the page the form is on.</typeparam>
/// <param name="Page">The page again, with what would be saved.</param>
public sealed record Preview<TPage>(TPage Page) : Submitted<TPage>;

/// <summary>
/// What a form was sent with, as typed. The handlers parse it, not the host, because each problem is shown beside its
/// field with what was typed still there.
/// </summary>
/// <param name="Values">The text of each field. Several values in one field have commas between them.</param>
public sealed record FormValues(ImmutableDictionary<string, string> Values)
{
	/// <summary>
	/// No fields.
	/// </summary>
	public static readonly FormValues Empty =
		new(ImmutableDictionary<string, string>.Empty);

	/// <summary>
	/// Return the text of a field.
	/// </summary>
	/// <param name="key">The name of the field.</param>
	/// <returns>The text, or an empty string if the form has no such field.</returns>
	internal string this[string key] =>
		Values.GetValueOrDefault(key, string.Empty);

	/// <summary>
	/// Return these values, with others taking the place of any that have the same name.
	/// </summary>
	/// <param name="others">The others.</param>
	/// <returns>The values.</returns>
	internal FormValues With(FormValues others) =>
		new(Values.SetItems(others.Values));

	/// <summary>
	/// Return the text of a field, without the space around it.
	/// </summary>
	/// <param name="key">The name of the field.</param>
	/// <returns>The text, or a failure if there is none.</returns>
	internal Result<string> Required(string key) =>
		this[key].Trim() is { Length: > 0 } text
			? text
			: R.Fail("Fill this in").WithKind(FailureKind.Invalid);

	/// <summary>
	/// Return the number in a field. Browsers send numbers in the same form in every language.
	/// </summary>
	/// <typeparam name="T">The type of number.</typeparam>
	/// <param name="key">The name of the field.</param>
	/// <returns>The number, or a failure if it is not a whole number in the type's range.</returns>
	internal Result<T> Number<T>(string key)
		where T : struct, IBinaryInteger<T>, IMinMaxValue<T> =>
		M.Parse<T>(this[key].Trim(), CultureInfo.InvariantCulture).ToResult(() => R
			.Fail("Type a whole number from {Min} to {Max}", T.MinValue, T.MaxValue)
			.WithKind(FailureKind.Invalid));

	/// <summary>
	/// Return every item in a field, whether there is a comma, a space or a new line between them.
	/// </summary>
	/// <param name="key">The name of the field.</param>
	/// <returns>The items.</returns>
	internal string[] Items(string key) =>
		this[key].Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>
/// Building and reading forms.
/// </summary>
internal static class Form
{
	/// <summary>
	/// The value of a field with a single box, when it is ticked.
	/// </summary>
	internal const string Ticked =
		"yes";

	/// <summary>
	/// Return the problem with a field, if it has one.
	/// </summary>
	/// <typeparam name="T">The type of value.</typeparam>
	/// <param name="key">The name of the field.</param>
	/// <param name="result">What reading the field gave.</param>
	/// <returns>One problem, or none.</returns>
	internal static IEnumerable<Problem> Check<T>(string key, Result<T> result) =>
		result is Failure failure ? [new(M.None, key, failure.ToString())] : [];

	/// <summary>
	/// Return a value made from several fields, or every problem with them and not only the first.
	/// </summary>
	/// <typeparam name="T">The type of value.</typeparam>
	/// <param name="problems">The problems, from <see cref="Check"/>.</param>
	/// <param name="make">Makes the value. It is called only if there are no problems.</param>
	/// <returns>The value, or a failure that holds the problems.</returns>
	internal static Result<T> All<T>(IEnumerable<Problem> problems, Func<Result<T>> make)
	{
		var found = new Problems([.. problems]);
		return found.Items.IsEmpty ? make() : R.Fail("{Problems}", found).WithKind(FailureKind.Invalid);
	}

	/// <summary>
	/// Return a field to choose a TTL in.
	/// </summary>
	/// <param name="key">The name of the field.</param>
	/// <param name="label">What to call it.</param>
	/// <param name="value">The TTL that is selected, in seconds.</param>
	/// <returns>The field.</returns>
	internal static FormField Ttl(string key, string label, string value) =>
		Select(key, label, value, RecordTtl.Allowed.Select(x => (Text(x), Duration(x))));

	/// <summary>
	/// Return a field to choose one value in.
	/// </summary>
	/// <param name="key">The name of the field.</param>
	/// <param name="label">What to call it.</param>
	/// <param name="value">The value that is selected.</param>
	/// <param name="choices">What can be chosen.</param>
	/// <returns>The field.</returns>
	internal static FormField Select(
		string key,
		string label,
		string value,
		IEnumerable<(string Value, string Label)> choices) =>
		new(key, label, FieldKind.Select, value)
		{
			Choices = [.. choices.Select(x => new Choice(x.Value, x.Label, x.Value == value))],
		};

	/// <summary>
	/// Return a field with a single box to tick.
	/// </summary>
	/// <param name="key">The name of the field.</param>
	/// <param name="label">What ticking it means.</param>
	/// <param name="values">What the form holds.</param>
	/// <returns>The field.</returns>
	internal static FormField Tick(string key, string label, FormValues values) =>
		new(key, string.Empty, FieldKind.Ticks, string.Empty)
		{
			Choices = [new(Ticked, label, values[key] == Ticked)],
		};

	/// <summary>
	/// Return a provider's name for a list of them, which says whether it needs a key, because that is more to set up.
	/// </summary>
	/// <param name="provider">The provider.</param>
	/// <returns>The name, with <c>(TSIG)</c> after it if the provider supports that.</returns>
	internal static string Label(Provider provider) =>
		provider.SupportsTsig ? $"{provider.Name} (TSIG)" : provider.Name;

	/// <summary>
	/// Return a field to choose providers in.
	/// </summary>
	/// <param name="providers">Every provider.</param>
	/// <param name="values">What the form holds.</param>
	/// <returns>The field.</returns>
	internal static FormField Providers(ImmutableArray<Provider> providers, FormValues values)
	{
		var selected = values.Items(ProblemField.Providers);
		return new(ProblemField.Providers, "Providers", FieldKind.Ticks, string.Empty)
		{
			Choices =
			[
				.. providers.Select(x => new Choice(Text(x.Id), Label(x), selected.Contains(Text(x.Id)))),
			],
			Hint = "The first one's first nameserver is named in the SOA record. Those added later go last. Those " +
				"marked TSIG need a key as well, which the zone's settings show how to enter there.",
		};
	}

	/// <summary>
	/// Return the providers that were chosen: those the zone has already, in the same order and with their keys, then the
	/// new ones, whose keys are made when the zone is published.
	/// </summary>
	/// <param name="current">The zone's providers.</param>
	/// <param name="all">Every provider.</param>
	/// <param name="values">What the form holds.</param>
	/// <returns>The providers.</returns>
	internal static ImmutableArray<ZoneProvider> Chosen(
		ImmutableArray<ZoneProvider> current,
		ImmutableArray<Provider> all,
		FormValues values)
	{
		var selected = values.Items(ProblemField.Providers);
		return
		[
			.. current.Concat(all.Select(x => new ZoneProvider(x, TsigKey.NotMade)))
				.DistinctBy(x => x.Provider.Id)
				.Where(x => selected.Contains(Text(x.Provider.Id))),
		];
	}

	/// <summary>
	/// Return a number as forms hold it.
	/// </summary>
	/// <typeparam name="T">The type of number.</typeparam>
	/// <param name="number">The number.</param>
	/// <returns>Its digits.</returns>
	internal static string Text<T>(T number)
		where T : IBinaryInteger<T> =>
		number.ToString(null, CultureInfo.InvariantCulture);

	/// <summary>
	/// Return a TTL for people to read.
	/// </summary>
	/// <param name="seconds">The TTL, in seconds.</param>
	/// <returns>
	/// The time in its largest whole unit, then in seconds as zone files have it, such as <c>3 hours (10800)</c>. The
	/// seconds are left out if that is the unit.
	/// </returns>
	internal static string Duration(uint seconds) =>
		seconds switch
		{
			_ when seconds % 86400 == 0 => $"{Count(seconds / 86400, "day")} ({Text(seconds)})",
			_ when seconds % 3600 == 0 => $"{Count(seconds / 3600, "hour")} ({Text(seconds)})",
			_ when seconds % 60 == 0 => $"{Count(seconds / 60, "minute")} ({Text(seconds)})",
			_ => Count(seconds, "second"),
		};

	/// <summary>
	/// Return a number of something for people to read.
	/// </summary>
	/// <param name="number">The number.</param>
	/// <param name="unit">What there is, in the singular.</param>
	/// <returns>Such as <c>1 hour</c> or <c>3 hours</c>.</returns>
	internal static string Count(uint number, string unit) =>
		string.Create(F.DisplayCulture, $"{number} {unit}{(number == 1 ? "" : "s")}");
}
