// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Wrap;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for the list of zones.
/// </summary>
/// <param name="Zones">The zones, in order of name.</param>
/// <param name="Removed">The names of zones that have been removed, but that BIND still has.</param>
public sealed record ZoneListModel(ImmutableArray<ZoneListRow> Zones, ImmutableArray<string> Removed);

/// <summary>
/// One zone in the list.
/// </summary>
/// <param name="Name">The name, without its trailing dot.</param>
/// <param name="Url">The zone's page.</param>
/// <param name="Serial">The serial.</param>
/// <param name="Status">What the last status check found about home, each provider and the registrar.</param>
/// <param name="Pending">Whether BIND has yet to be told about a change.</param>
public sealed record ZoneListRow(
	string Name,
	string Url,
	string Serial,
	ImmutableArray<StatusPill> Status,
	bool Pending);

/// <summary>
/// The list of zones.
/// </summary>
public static class ZoneList
{
	/// <summary>
	/// Return the list.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if the database can't be read.</returns>
	public static Task<Result<ZoneListModel>> ViewAsync(EditorDeps deps, CancellationToken ct) =>
		from zones in deps.Zones(ct)
		from pending in deps.Pending(ct)
		select new ZoneListModel(
			[
				.. zones.Select(x => new ZoneListRow(
					ZonePages.Display(x.Name),
					Links.Zone(x.Id),
					Form.Text(x.Serial),
					StatusView.Pills(x, deps.Seen(x.Id)),
					pending.Contains(x.Name))),
			],
			[.. pending.Except(zones.Select(x => x.Name)).Select(ZonePages.Display)]);
}
