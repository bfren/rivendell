// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Data;

/// <summary>
/// Loading and saving providers.
/// </summary>
public static class ProviderStore
{
	private const string Columns =
		"p.id, p.kind, p.name, p.ns_names, p.ns_addresses, p.transfer_ips, p.notify_ips, p.supports_tsig";

	/// <summary>
	/// Load every provider, in order of name.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The providers, or a failure if any of them can't be read.</returns>
	public static Task<Result<ImmutableArray<Provider>>> AllAsync(SqliteTransaction tx, CancellationToken ct) =>
		Sql.TryAsync(() => tx.QueryAsync($"SELECT {Columns} FROM provider p ORDER BY p.name", Map, ct));

	/// <summary>
	/// Load one provider.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="id">The provider's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The provider, or a failure if there is no provider with that ID or it can't be read.</returns>
	public static Task<Result<Provider>> LoadAsync(SqliteTransaction tx, long id, CancellationToken ct) =>
		Sql.TryAsync(() => tx
			.QueryAsync($"SELECT {Columns} FROM provider p WHERE p.id = $id", Map, ct, ("$id", id))
			.BindAsync(found => found.SingleOrNone().ToResult(() => NotFound(id))));

	/// <summary>
	/// Add a provider, or change one.
	/// </summary>
	/// <remarks>
	/// This changes only the database. To change a provider that zones use, publish the change, so that their files
	/// change with it.
	/// </remarks>
	/// <param name="tx">The transaction.</param>
	/// <param name="provider">The provider. With an ID of 0 or less, it is added.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The provider with its database ID, or a failure if its name is in use or there is no provider with its ID.
	/// </returns>
	public static Task<Result<Provider>> SaveAsync(SqliteTransaction tx, Provider provider, CancellationToken ct) =>
		Sql.TryAsync(async () =>
		{
			(string, object?)[] values =
			[
				("$id", provider.Id),
				("$kind", ToText(provider.Kind)),
				("$name", provider.Name),
				("$ns_names", ToJson(provider.NsNames)),
				("$ns_addresses", ToJson(provider.NsAddresses)),
				("$transfer_ips", ToJson(provider.TransferIps)),
				("$notify_ips", ToJson(provider.NotifyIps)),
				("$supports_tsig", provider.SupportsTsig ? 1 : 0),
			];

			if (provider.Id <= 0)
			{
				var id = await tx.ScalarAsync(
					"""
					INSERT INTO provider (kind, name, ns_names, ns_addresses, transfer_ips, notify_ips, supports_tsig)
					VALUES ($kind, $name, $ns_names, $ns_addresses, $transfer_ips, $notify_ips, $supports_tsig)
					RETURNING id
					""",
					ct,
					values);
				return R.Wrap(provider with { Id = id });
			}

			var changed = await tx.ExecuteAsync(
				"""
				UPDATE provider
				SET kind = $kind, name = $name, ns_names = $ns_names, ns_addresses = $ns_addresses,
				    transfer_ips = $transfer_ips, notify_ips = $notify_ips, supports_tsig = $supports_tsig
				WHERE id = $id
				""",
				ct,
				values);
			return changed == 1 ? provider : NotFound(provider.Id);
		});

	/// <summary>
	/// Delete a provider that no zone uses.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="id">The provider's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if a zone uses the provider or there is no provider with that ID.</returns>
	public static Task<Result<bool>> DeleteAsync(SqliteTransaction tx, long id, CancellationToken ct) =>
		Sql.TryAsync(async () =>
			await tx.ExecuteAsync("DELETE FROM provider WHERE id = $id", ct, ("$id", id)) == 1
				? R.True
				: NotFound(id));

	/// <summary>
	/// Load the providers of one zone with its keys, in the zone's own order.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The providers, or a failure if any of them can't be read.</returns>
	internal static Task<Result<ImmutableArray<ZoneProvider>>> ForZoneAsync(
		SqliteTransaction tx,
		long zoneId,
		CancellationToken ct) =>
		Sql.TryAsync(() => tx.QueryAsync(
			$"""
			SELECT {Columns}, zp.tsig_key, zp.tsig_secret, zp.omitted_ns
			FROM provider p
			JOIN zone_provider zp ON zp.provider_id = p.id
			WHERE zp.zone_id = $zone_id
			ORDER BY zp.position
			""",
			row =>
				from provider in Map(row)
				from omitted in FromJson(row.GetString(10), DomainName.Parse)
				select new ZoneProvider(provider, new(row.GetString(8), M.Wrap(row.GetText(9)))) { Omitted = omitted },
			ct,
			("$zone_id", zoneId)));

	private static Result<Provider> Map(SqliteDataReader row) =>
		from kind in ParseKind(row.GetString(1))
		from nsNames in FromJson(row.GetString(3), DomainName.Parse)
		from nsAddresses in FromJson(row.GetString(4), Address)
		from transferIps in FromJson(row.GetString(5), Address)
		from notifyIps in FromJson(row.GetString(6), Address)
		select new Provider(
			row.GetInt64(0),
			kind,
			row.GetString(2),
			nsNames,
			nsAddresses,
			transferIps,
			notifyIps,
			row.GetInt64(7) != 0);

	// written out, not ToString(), so renaming a kind in code can't change what the database holds
	private static string ToText(ProviderKind kind) =>
		kind switch
		{
			ProviderKind.Other => "other",
			ProviderKind.Hetzner => "hetzner",
			ProviderKind.HurricaneElectric => "hurricane",
			ProviderKind.NineteenEightyFour => "1984",
			ProviderKind.Afraid => "afraid",
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of provider."),
		};

	private static Result<ProviderKind> ParseKind(string text) =>
		text switch
		{
			"other" => ProviderKind.Other,
			"hetzner" => ProviderKind.Hetzner,
			"hurricane" => ProviderKind.HurricaneElectric,
			"1984" => ProviderKind.NineteenEightyFour,
			"afraid" => ProviderKind.Afraid,
			_ => R.Fail("'{Kind}' is not a kind of provider", text),
		};

	private static Result<IPAddress> Address(string text) =>
		R.Parse<IPAddress>(text, CultureInfo.InvariantCulture);

	/// <summary>
	/// Return a list as its column holds it.
	/// </summary>
	/// <typeparam name="T">The type of an item.</typeparam>
	/// <param name="items">The items.</param>
	/// <returns>A JSON array of the text of each.</returns>
	internal static string ToJson<T>(ImmutableArray<T> items)
		where T : class =>
		JsonSerializer.Serialize([.. items.Select(x => $"{x}")], Json.Default.StringArray);

	private static Result<ImmutableArray<T>> FromJson<T>(string json, Func<string, Result<T>> parse) =>
		Json.Parse(json, Json.Default.StringArray)
			.Bind(items => items.Select(parse).Collect())
			.Map(items => items.ToImmutableArray());

	private static Failure NotFound(long id) =>
		R.Fail("There is no provider with ID {Id}", id).WithKind(FailureKind.NotFound);
}
