// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// View model for the backups page.
/// </summary>
/// <param name="KeepFor">How long backups are kept, such as <c>28 days</c>.</param>
/// <param name="Rows">Home's backups, newest first.</param>
public sealed record BackupsPage(string KeepFor, ImmutableArray<BackupRow> Rows);

/// <summary>
/// One backup.
/// </summary>
/// <param name="Time">When it was made, in the server's time zone.</param>
/// <param name="Reason">Why it was made, or empty if nothing says.</param>
/// <param name="Meaning">What the reason means, or <c>None</c> if it isn't a known one.</param>
/// <param name="Restore">The command that restores it.</param>
/// <param name="Delete">The command that deletes it.</param>
public sealed record BackupRow(string Time, string Reason, Maybe<string> Meaning, string Restore, string Delete);

/// <summary>
/// Effects and settings that <see cref="GetBackups"/> needs.
/// </summary>
/// <param name="Names">Lists the names of the folders that backups are in.</param>
/// <param name="Reason">
/// Returns why the backup with a name was made, or <c>None</c> if nothing says, as for those from before
/// reasons were kept.
/// </param>
/// <param name="KeepFor">How long backups are kept.</param>
public sealed record BackupsDeps(
	Func<Result<ImmutableArray<string>>> Names,
	Func<string, Maybe<string>> Reason,
	TimeSpan KeepFor);

/// <summary>
/// The backups page: home's backups, with the commands that make, restore and delete them. The app never runs those,
/// and can't open a backup, because each has every key in it (#236).
/// </summary>
public static class GetBackups
{
	/// <summary>
	/// The command that makes a backup.
	/// </summary>
	public const string BackupCommand =
		"./rv backup";

	/// <summary>
	/// How long backups are kept if no setting says so, which is what setup.nu does.
	/// </summary>
	public static readonly TimeSpan DefaultKeepFor =
		TimeSpan.FromDays(28);

	// as setup.nu names them
	private const string NameFormat =
		"yyyy-MM-dd-HHmm";

	/// <summary>
	/// Return the list of backups.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <returns>The view model, or a failure if the folder can't be read.</returns>
	public static Result<BackupsPage> Handle(BackupsDeps deps) =>
		deps.Names().Map(names => new BackupsPage(
			Time(deps.KeepFor),
			[
				.. names
					.FilterMap(name => Parse(name).Map(x => (Name: name, x.Time, x.Number)))
					.OrderByDescending(x => x.Time)
					.ThenByDescending(x => x.Number)
					.Select(x => Row(x.Name, x.Time, deps.Reason(x.Name))),
			]));

	/// <summary>
	/// Return whether a folder is a finished backup.
	/// </summary>
	/// <param name="name">The folder's name.</param>
	/// <returns>True if it has the name of one.</returns>
	internal static bool IsBackup(string name) =>
		Parse(name) is Some<(DateTime, int)>;

	private static BackupRow Row(string name, DateTime time, Maybe<string> reason) =>
		new(
			time.ToString("yyyy-MM-dd HH:mm", F.DisplayCulture),
			reason.UnwrapOr(""),
			reason.Bind(Meaning),
			$"./rv restore {name}",
			$"./rv delete {name}");

	// as setup.nu writes them
	private static Maybe<string> Meaning(string reason) =>
		reason switch
		{
			"schedule" => "Rivendell made this at its daily time.",
			"upgrade" => "./rv upgrade made this before it changed anything.",
			"manual" => "Someone ran ./rv backup.",
			"restore" => "./rv restore made this of what was there, before it put an earlier backup back.",
			_ => M.None,
		};

	// in the largest unit that is exact, so that a day and a half isn't shown as 1 day
	private static string Time(TimeSpan time) =>
		time switch
		{
			_ when time.Ticks % TimeSpan.TicksPerDay == 0 => Form.Count((uint)time.TotalDays, "day"),
			_ when time.Ticks % TimeSpan.TicksPerHour == 0 => Form.Count((uint)time.TotalHours, "hour"),
			_ => Form.Count((uint)time.TotalMinutes, "minute"),
		};

	// the whole name, because it becomes part of a command that someone runs. One that isn't finished starts with a dot.
	// A second backup in the same minute ends with -2
	private static Maybe<(DateTime Time, int Number)> Parse(string name)
	{
		var date = name[..Math.Min(name.Length, NameFormat.Length)];
		var rest = name[date.Length..];
		if (!DateTime.TryParseExact(date, NameFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
		{
			return M.None;
		}

		return rest.Length == 0
			? (time, 1)
			: rest[0] == '-' && int.TryParse(rest[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
				? (time, number)
				: M.None;
	}
}
