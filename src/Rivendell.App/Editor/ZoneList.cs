// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for the list of zones.
/// </summary>
/// <param name="Title">Which zones they are.</param>
/// <param name="Filtered">Whether they are only the zones that use one provider.</param>
/// <param name="Zones">One page of the zones, in order of name.</param>
/// <param name="Pager">The pages before and after this one.</param>
/// <param name="Removed">The names of zones that have been removed, but that BIND still has.</param>
/// <param name="Empty">What to show in place of the list, if it has no zones.</param>
public sealed record ZoneListModel(
	string Title,
	bool Filtered,
	ImmutableArray<ZoneListRow> Zones,
	Pager Pager,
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
	/// Return one page of the list.
	/// </summary>
	/// <param name="page">Which page, from 1. Anything less is the first.</param>
	/// <param name="providerId">The ID of the provider whose zones to list, or <c>None</c> for all zones.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if there is no such provider or the database can't be read.</returns>
	public static Task<Result<ZoneListModel>> ViewAsync(
		int page,
		Maybe<long> providerId,
		EditorDeps deps,
		CancellationToken ct) =>
		from zones in deps.Zones(ct)
		from pending in deps.Pending(ct)
		from providers in deps.Providers(ct)
		from provider in providerId.Map(id => ProviderPages.Find(providers, id)).Transpose().AsTask()
		let shown = provider.Match(
			fNone: () => zones,
			fSome: x => [.. zones.Where(zone => zone.Providers.Any(p => p.Provider.Id == x.Id))])
		let skip = (int)Math.Min(Pager.Skip(page), shown.Length)
		select new ZoneListModel(
			provider.Match(fNone: () => "Zones", fSome: x => $"Zones at {x.Name}"),
			provider is Some<Provider>,
			[
				.. shown.Skip(skip).Take(Pager.Size).Select(x => new ZoneListRow(
					ZonePages.Display(x.Name),
					Links.Zone(x.Id),
					Form.Text(x.Serial),
					StatusView.Pills(x, deps.Seen(x.Id)),
					pending.Contains(x.Name))),
			],
			Pager.For(
				providerId.Match(fNone: () => Links.Zones, fSome: Links.ZonesAt),
				page,
				shown.Length - skip > Pager.Size),
			[.. pending.Except(zones.Select(x => x.Name)).Select(ZonePages.Display)],
			Empty(zones, shown, providers));

	// every zone needs a provider, so there is nothing to do with zones until there is one
	private static Maybe<EmptyList> Empty(
		ImmutableArray<Zone> zones,
		ImmutableArray<Zone> shown,
		ImmutableArray<Provider> providers) =>
		(zones, providers) switch
		{
			({ IsEmpty: false }, _) => shown.IsEmpty
				? new EmptyList("No zones", "No zone uses this provider.", [new("Show all", Links.Zones)])
				: M.None,
			(_, { IsEmpty: true }) => ProviderPages.NoProviders,
			_ => new EmptyList(
				"Add your first zone",
				"Import a zone that another server has now, with its records, or add a new one and fill it in here.",
				[new("Import a zone", Links.ImportZone), new("Add a zone", Links.NewZone)]),
		};
}
