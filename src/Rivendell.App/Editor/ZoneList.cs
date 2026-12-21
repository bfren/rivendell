// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for the list of zones.
/// </summary>
/// <param name="Zones">The zones, in order of name.</param>
/// <param name="Removed">The names of zones that have been removed, but that BIND still has.</param>
/// <param name="Empty">What to show in place of the list, if there are no zones.</param>
public sealed record ZoneListModel(
	ImmutableArray<ZoneListRow> Zones,
	ImmutableArray<string> Removed,
	Maybe<EmptyList> Empty);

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
		from providers in deps.Providers(ct)
		select new ZoneListModel(
			[
				.. zones.Select(x => new ZoneListRow(
					ZonePages.Display(x.Name),
					Links.Zone(x.Id),
					Form.Text(x.Serial),
					StatusView.Pills(x, deps.Seen(x.Id)),
					pending.Contains(x.Name))),
			],
			[.. pending.Except(zones.Select(x => x.Name)).Select(ZonePages.Display)],
			Empty(zones, providers));

	// every zone needs a provider, so there is nothing to do with zones until there is one
	private static Maybe<EmptyList> Empty(ImmutableArray<Zone> zones, ImmutableArray<Provider> providers) =>
		(zones, providers) switch
		{
			({ IsEmpty: false }, _) => M.None,
			(_, { IsEmpty: true }) => ProviderPages.NoProviders,
			_ => new EmptyList(
				"Add your first zone",
				"Import a zone that another server has now, with its records, or add a new one and fill it in here.",
				[new("Import a zone", Links.ImportZone), new("Add a zone", Links.NewZone)]),
		};
}
