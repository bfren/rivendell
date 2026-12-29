// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Replies;
using Merlin.Routes;
using Rivendell.App;

namespace Rivendell.Web;

/// <summary>
/// The route table. An ID that isn't a whole number matches no route, so it is a 404.
/// </summary>
internal static class Routes
{
	public static void Map(Router router) =>
		router
			.Map(Links.Zones)
				.Get<EditorDeps>(EditorPages.Zones)
			.Map(Links.NewZone)
				.Get<EditorDeps>(EditorPages.NewZone)
				.Post<EditorDeps>(EditorPages.AddZone)
			.Map(Links.ImportZone)
				.Get<EditorDeps>(EditorPages.ImportZone)
				.Post<EditorDeps>(EditorPages.SendImport)
			.Map("/zones/{zone:long}")
				.Get<EditorDeps>(EditorPages.Zone)
			.Map("/zones/{zone:long}/file")
				.Get<EditorDeps>(EditorPages.ZoneFile)
			.Map("/zones/{zone:long}/check")
				.Get<EditorDeps>(EditorPages.CheckZone)
			.Map("/zones/{zone:long}/history")
				.Get<EditorDeps>(EditorPages.History)
			.Map("/zones/{zone:long}/history/{snapshot:long}")
				.Get<EditorDeps>(EditorPages.Snapshot)
			.Map("/zones/{zone:long}/history/{snapshot:long}/run")
				.Get<EditorDeps>(EditorPages.Run)
			.Map("/zones/{zone:long}/history/{snapshot:long}/restore")
				.Get<EditorDeps>(EditorPages.Restoration)
				.Post<EditorDeps>(EditorPages.RestoreSnapshot)
			.Map("/zones/{zone:long}/history/{snapshot:long}/changes/{from:long}")
				.Get<EditorDeps>(EditorPages.Changes)
			.Map("/zones/{zone:long}/settings")
				.Get<EditorDeps>(EditorPages.Settings)
				.Post<EditorDeps>(EditorPages.SaveSettings)
			.Map("/zones/{zone:long}/providers/{provider:long}/key")
				.Get<EditorDeps>(EditorPages.ZoneKey)
				.Post<EditorDeps>(EditorPages.SaveZoneKey)
			.Map("/zones/{zone:long}/remove")
				.Get<EditorDeps>(EditorPages.Removal)
				.Post<EditorDeps>(EditorPages.RemoveZone)
			.Map("/zones/{zone:long}/records/new")
				.Get<EditorDeps>(EditorPages.NewRecord)
				.Post<EditorDeps>(EditorPages.AddRecord)
			.Map("/zones/{zone:long}/records/{record:long}")
				.Get<EditorDeps>(EditorPages.EditRecord)
				.Post<EditorDeps>(EditorPages.SaveRecord)
			.Map("/zones/{zone:long}/records/{record:long}/delete")
				.Post<EditorDeps>(EditorPages.DeleteRecord)
			.Map(Links.Providers)
				.Get<EditorDeps>(EditorPages.Providers)
			.Map(Links.NewProvider)
				.Get(EditorPages.NewProvider)
				.Post<EditorDeps>(EditorPages.AddProvider)
			.Map("/providers/{provider:long}")
				.Get<EditorDeps>(EditorPages.EditProvider)
				.Post<EditorDeps>(EditorPages.SaveProvider)
			.Map("/providers/{provider:long}/delete")
				.Get<EditorDeps>(EditorPages.ProviderDeletion)
				.Post<EditorDeps>(EditorPages.DeleteProvider)
			.Map(Links.Activity)
				.Get<StatusDeps>(Pages.Activity)
			.Map(Links.Status)
				.Get<StatusDeps>(Pages.Status)
			.Map(Links.TestHome)
				.Post<StatusDeps>(Pages.TestHome)
			.Map(Links.TestRemote)
				.Post<StatusDeps>(Pages.TestRemote)
			.Map(Links.Backups)
				.Get<BackupsDeps>(Pages.Backups)
			.Map(Guard.HealthPath)
				.Get(_ => Reply.Text("ok"));
}
