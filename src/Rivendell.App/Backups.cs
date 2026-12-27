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
/// <param name="Rows">Home's backups, newest first.</param>
public sealed record BackupsPage(ImmutableArray<BackupRow> Rows);

/// <summary>
/// One backup.
/// </summary>
/// <param name="Time">When it was made, in the server's time zone.</param>
/// <param name="Command">The command that restores it.</param>
public sealed record BackupRow(string Time, string Command);

/// <summary>
/// Effects that <see cref="GetBackups"/> needs.
/// </summary>
/// <param name="Names">Lists the names of the folders that backups are in.</param>
public sealed record BackupsDeps(Func<Result<ImmutableArray<string>>> Names);

/// <summary>
/// The backups page: home's backups, with the commands that make and restore them. The app never runs those, and can't
/// open a backup, because each has every key in it (#236).
/// </summary>
public static class GetBackups
{
	/// <summary>
	/// The command that makes a backup.
	/// </summary>
	public const string BackupCommand =
		"./rv backup";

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
		[
			.. names
				.FilterMap(name => Parse(name).Map(x => (Name: name, x.Time, x.Number)))
				.OrderByDescending(x => x.Time)
				.ThenByDescending(x => x.Number)
				.Select(x => new BackupRow(
					x.Time.ToString("yyyy-MM-dd HH:mm", F.DisplayCulture),
					$"./rv restore {x.Name}")),
		]));

	/// <summary>
	/// Return whether a folder is a finished backup.
	/// </summary>
	/// <param name="name">The folder's name.</param>
	/// <returns>True if it has the name of one.</returns>
	internal static bool IsBackup(string name) =>
		Parse(name) is Some<(DateTime, int)>;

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
