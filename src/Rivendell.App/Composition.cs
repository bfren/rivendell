// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.App;

/// <summary>
/// Builds everything the host needs, once. Lives here, not in the web project, so a Merlin host can reuse it unchanged.
/// </summary>
public sealed class Composition
{
	/// <summary>
	/// Build everything.
	/// </summary>
	/// <param name="settings">App settings.</param>
	public Composition(Settings settings)
	{
		StatusDeps = Deps.ForStatus(settings);
		Checker = new(Deps.ForCheck(settings));
		Publisher = new(Deps.ForPublish(settings, Checker));
		DdnsDeps = Deps.ForDdns(settings, Publisher);
		EditorDeps = Deps.ForEditor(settings, Publisher, Checker);
	}

	/// <summary>
	/// Gets the dependencies of the status page.
	/// </summary>
	public StatusDeps StatusDeps { get; }

	/// <summary>
	/// Gets the one checker, which holds what it last found about each zone.
	/// </summary>
	public Checker Checker { get; }

	/// <summary>
	/// Gets the one publisher. Every change has to go through the same one, because it makes them in turn.
	/// </summary>
	public Publisher Publisher { get; }

	/// <summary>
	/// Gets the dependencies of <see cref="Ddns"/>.
	/// </summary>
	public DdnsDeps DdnsDeps { get; }

	/// <summary>
	/// Gets the dependencies of the zone, record and provider pages.
	/// </summary>
	public EditorDeps EditorDeps { get; }
}
