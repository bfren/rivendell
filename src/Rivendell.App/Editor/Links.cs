// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using Rivendell.Domain;
using Wrap;

namespace Rivendell.App;

/// <summary>
/// The address of each page. View models hold these, so that views only print them.
/// </summary>
public static class Links
{
	/// <summary>The list of zones.</summary>
	public const string Zones =
		"/";

	/// <summary>The form that adds a zone.</summary>
	public const string NewZone =
		"/zones/new";

	/// <summary>The form that adds a zone from another server's zone file.</summary>
	public const string ImportZone =
		"/zones/import";

	/// <summary>The list of providers.</summary>
	public const string Providers =
		"/providers";

	/// <summary>The form that adds a provider.</summary>
	public const string NewProvider =
		"/providers/new";

	/// <summary>What happened across all zones.</summary>
	public const string Activity =
		"/activity";

	/// <summary>The status page.</summary>
	public const string Status =
		"/status";

	/// <summary>The list of backups.</summary>
	public const string Backups =
		"/backups";

	/// <summary>Sends a test alert from home.</summary>
	public const string TestHome =
		"/status/test-home";

	/// <summary>Asks the remote to send a test alert.</summary>
	public const string TestRemote =
		"/status/test-remote";

	/// <summary>
	/// Return the address of the list of zones that use a provider.
	/// </summary>
	/// <param name="providerId">The provider's ID.</param>
	/// <returns>The address.</returns>
	public static string ZonesAt(long providerId) =>
		string.Create(CultureInfo.InvariantCulture, $"{Zones}?provider={providerId}");

	/// <summary>
	/// Return the address of a zone's page, or of one below it.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="page">What to add, such as <c>/history</c>.</param>
	/// <returns>The address.</returns>
	public static string Zone(long zoneId, string page = "") =>
		string.Create(CultureInfo.InvariantCulture, $"/zones/{zoneId}{page}");

	/// <summary>
	/// Return the address of a zone's settings, which also say how to set it up at each provider.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <returns>The address.</returns>
	public static string Settings(long zoneId) =>
		Zone(zoneId, "/settings");

	/// <summary>
	/// Return the address of the steps for one provider in a zone's settings.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="setupId">The ID of the steps on that page.</param>
	/// <returns>The address.</returns>
	public static string Setup(long zoneId, string setupId) =>
		$"{Settings(zoneId)}#{setupId}";

	/// <summary>
	/// Return the address of the form that changes the name of a zone's key at a provider.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="providerId">The provider's ID.</param>
	/// <returns>The address.</returns>
	public static string ZoneKey(long zoneId, long providerId) =>
		Zone(zoneId, string.Create(CultureInfo.InvariantCulture, $"/providers/{providerId}/key"));

	/// <summary>
	/// Return the address of a record's form.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="recordId">The record's ID, or <see cref="RecordForm.NewId"/> for the form that adds one.</param>
	/// <returns>The address.</returns>
	public static string Record(long zoneId, long recordId) =>
		recordId == RecordForm.NewId
			? Zone(zoneId, "/records/new")
			: Zone(zoneId, string.Create(CultureInfo.InvariantCulture, $"/records/{recordId}"));

	/// <summary>
	/// Return the address of an earlier version of a zone, or of a page below it.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="snapshotId">The snapshot's ID.</param>
	/// <param name="page">What to add, such as <c>/restore</c>.</param>
	/// <returns>The address.</returns>
	public static string Snapshot(long zoneId, long snapshotId, string page = "") =>
		Zone(zoneId, string.Create(CultureInfo.InvariantCulture, $"/history/{snapshotId}{page}"));

	/// <summary>
	/// Return the address of the list of each version in a run of edits.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="snapshotId">The ID of any snapshot in the run.</param>
	/// <returns>The address.</returns>
	public static string Run(long zoneId, long snapshotId) =>
		Snapshot(zoneId, snapshotId, "/run");

	/// <summary>
	/// Return the address of what differs between two snapshots of a zone.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="fromId">The ID of the snapshot to start from.</param>
	/// <param name="toId">The ID of the snapshot to compare with it.</param>
	/// <returns>The address.</returns>
	public static string Changes(long zoneId, long fromId, long toId) =>
		Snapshot(zoneId, toId, string.Create(CultureInfo.InvariantCulture, $"/changes/{fromId}"));

	/// <summary>
	/// Return the address of a provider's form.
	/// </summary>
	/// <param name="provider">The provider.</param>
	/// <returns>The address.</returns>
	public static string Provider(Provider provider) =>
		string.Create(CultureInfo.InvariantCulture, $"/providers/{provider.Id}");

	/// <summary>
	/// Return the address of the form that deletes a provider.
	/// </summary>
	/// <param name="provider">The provider.</param>
	/// <returns>The address.</returns>
	public static string ProviderDeletion(Provider provider) =>
		Provider(provider) + "/delete";
}

/// <summary>
/// The pages before and after one page of a list. Every list that has pages uses this, so they all have the same size.
/// </summary>
/// <param name="Page">Which page this is, from 1.</param>
/// <param name="PreviousUrl">The page before it, or <c>None</c> if it is the first.</param>
/// <param name="NextUrl">The page after it, or <c>None</c> if it is the last.</param>
public sealed record Pager(int Page, Maybe<string> PreviousUrl, Maybe<string> NextUrl)
{
	/// <summary>
	/// How many rows a page has at most.
	/// </summary>
	public const int Size =
		50;

	/// <summary>
	/// Gets a value indicating whether there is another page to go to.
	/// </summary>
	public bool Show =>
		PreviousUrl is Some<string> || NextUrl is Some<string>;

	/// <summary>
	/// Return how many rows come before a page.
	/// </summary>
	/// <param name="page">Which page, from 1. Anything less is the first.</param>
	/// <returns>The number of rows.</returns>
	internal static long Skip(int page) =>
		(Math.Max(page, 1) - 1L) * Size;

	/// <summary>
	/// Return the pages before and after one.
	/// </summary>
	/// <param name="url">The address of the first page, which can have a query.</param>
	/// <param name="page">Which page, from 1. Anything less is the first.</param>
	/// <param name="more">Whether there are rows after it.</param>
	/// <returns>The view model.</returns>
	internal static Pager For(string url, int page, bool more)
	{
		var number = Math.Max(page, 1);
		return new(number, number > 1 ? Url(number - 1) : M.None, more ? Url(number + 1) : M.None);

		string Url(int to) =>
			to == 1 ? url : string.Create(CultureInfo.InvariantCulture, $"{url}{(url.Contains('?') ? '&' : '?')}page={to}");
	}
}
