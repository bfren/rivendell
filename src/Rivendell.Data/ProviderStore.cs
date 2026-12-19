// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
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
		"p.id, p.name, p.ns_names, p.ns_addresses, p.transfer_ips, p.notify_ips, p.tsig_key";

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
			.BindAsync(found => found is [var provider] ? R.Wrap(provider) : NotFound(id)));

	/// <summary>
	/// Add a provider, or change one.
	/// </summary>
	/// <remarks>
	/// This changes only the database. To change a provider that zones use, publish the change, so that their files
	/// change with it (design §4.5).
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
				("$name", provider.Name),
				("$ns_names", ToJson(provider.NsNames)),
				("$ns_addresses", ToJson(provider.NsAddresses)),
				("$transfer_ips", ToJson(provider.TransferIps)),
				("$notify_ips", ToJson(provider.NotifyIps)),
				("$tsig_key", provider.TsigKey.OrNull()),
			];

			if (provider.Id <= 0)
			{
				var id = await tx.ScalarAsync(
					"""
					INSERT INTO provider (name, ns_names, ns_addresses, transfer_ips, notify_ips, tsig_key)
					VALUES ($name, $ns_names, $ns_addresses, $transfer_ips, $notify_ips, $tsig_key)
					RETURNING id
					""",
					ct,
					values);
				return R.Wrap(provider with { Id = id });
			}

			var changed = await tx.ExecuteAsync(
				"""
				UPDATE provider
				SET name = $name, ns_names = $ns_names, ns_addresses = $ns_addresses, transfer_ips = $transfer_ips,
				    notify_ips = $notify_ips, tsig_key = $tsig_key
				WHERE id = $id
				""",
				ct,
				values);
			return changed == 1 ? provider : NotFound(provider.Id);
		});

	/// <summary>
	/// Load the providers of one zone, in the zone's own order.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The providers, or a failure if any of them can't be read.</returns>
	internal static Task<Result<ImmutableArray<Provider>>> ForZoneAsync(
		SqliteTransaction tx,
		long zoneId,
		CancellationToken ct) =>
		Sql.TryAsync(() => tx.QueryAsync(
			$"""
			SELECT {Columns}
			FROM provider p
			JOIN zone_provider zp ON zp.provider_id = p.id
			WHERE zp.zone_id = $zone_id
			ORDER BY zp.position
			""",
			Map,
			ct,
			("$zone_id", zoneId)));

	private static Result<Provider> Map(SqliteDataReader row) =>
		from nsNames in FromJson(row.GetString(2), DomainName.Parse)
		from nsAddresses in FromJson(row.GetString(3), Address)
		from transferIps in FromJson(row.GetString(4), Address)
		from notifyIps in FromJson(row.GetString(5), Address)
		select new Provider(
			row.GetInt64(0),
			row.GetString(1),
			nsNames,
			nsAddresses,
			transferIps,
			notifyIps,
			row.GetText(6).ToMaybe());

	private static Result<IPAddress> Address(string text) =>
		R.Try(() => IPAddress.Parse(text));

	private static string ToJson<T>(ImmutableArray<T> items)
		where T : class =>
		JsonSerializer.Serialize([.. items.Select(x => $"{x}")], Json.Default.StringArray);

	private static Result<ImmutableArray<T>> FromJson<T>(string json, Func<string, Result<T>> parse) =>
		Json.Parse(json, Json.Default.StringArray)
			.Bind(items => items.Select(parse).Collect())
			.Map(items => items.ToImmutableArray());

	private static Failure NotFound(long id) =>
		R.Fail("There is no provider with ID {Id}", id).WithKind(FailureKind.NotFound);
}
