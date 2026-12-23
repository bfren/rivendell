// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap;

namespace Rivendell.App;

/// <summary>
/// Effects the zone, record and provider pages need.
/// </summary>
/// <param name="Zones">Loads every zone.</param>
/// <param name="Zone">Loads one zone.</param>
/// <param name="History">Lists a zone's snapshots, newest first.</param>
/// <param name="Snapshot">Loads what one holds, given the zone's ID and its own.</param>
/// <param name="Providers">Loads every provider.</param>
/// <param name="Pending">Lists the zones BIND has not been told about.</param>
/// <param name="Check">Runs <c>named-checkzone</c> on the text of a zone file.</param>
/// <param name="Compile">Runs <c>named-compilezone</c> on the text of a zone file from another server.</param>
/// <param name="Publish">Makes a change, as <see cref="Publisher.PublishAsync"/> does.</param>
/// <param name="Seen">Returns what the last status check found about a zone, given its ID.</param>
/// <param name="Transfers">Reads what BIND's log says about the providers, oldest first.</param>
/// <param name="HomeAddress">Returns the last home address that was seen, if there is one.</param>
/// <param name="MakeSecret">Makes the secret of a new key.</param>
/// <param name="PrimaryAddress">The remote's public IPv4 address, if it has been set.</param>
public sealed record EditorDeps(
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<long, CancellationToken, Task<Result<Zone>>> Zone,
	Func<long, CancellationToken, Task<Result<ImmutableArray<Snapshot>>>> History,
	Func<long, long, CancellationToken, Task<Result<SnapshotContent>>> Snapshot,
	Func<CancellationToken, Task<Result<ImmutableArray<Provider>>>> Providers,
	Func<CancellationToken, Task<Result<ImmutableArray<DomainName>>>> Pending,
	Func<DomainName, string, CancellationToken, Task<Result<ZoneCheck>>> Check,
	Func<DomainName, string, CancellationToken, Task<Result<CompiledZone>>> Compile,
	Func<PublishRequest, Task<Result<Published>>> Publish,
	Func<long, Maybe<Observation>> Seen,
	Func<CancellationToken, Task<Result<ImmutableArray<TransferEntry>>>> Transfers,
	Func<CancellationToken, Task<Result<Maybe<IPAddress>>>> HomeAddress,
	Func<string> MakeSecret,
	Maybe<IPAddress> PrimaryAddress);
