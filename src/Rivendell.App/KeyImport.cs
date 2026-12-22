// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Rivendell.Bind;
using Rivendell.Data;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// Brings in the secrets of keys that were made before Rivendell made them itself, so that a provider that uses one
/// already needs no change (#69).
/// </summary>
public static class KeyImport
{
	/// <summary>
	/// Add the secret in each key file to the zones that use the key and have none. Call at start-up, once the
	/// database is up to date and before anything is published.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="log">Called for each file that can't be read. The secrets in the others are added all the same.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// How many secrets were added, or a failure if the folder can't be read or the database can't be changed. After a
	/// failure, nothing was added.
	/// </returns>
	public static Task<Result<int>> RunAsync(Settings settings, Action<Failure> log, CancellationToken ct) =>
		from keys in KeyFiles.ReadAsync(settings.KeysDirectory, log, ct)
		from added in Db.WriteAsync(settings.ConnectionString, tx => AddAsync(tx, keys, ct), ct)
		select added;

	private static Task<Result<int>> AddAsync(
		SqliteTransaction tx,
		ImmutableArray<(string Name, string Secret)> keys,
		CancellationToken ct) =>
		keys.Select(x => ZoneStore.AddSecretAsync(tx, x.Name, x.Secret, ct)).CollectAsync().MapAsync(x => x.Sum());
}
