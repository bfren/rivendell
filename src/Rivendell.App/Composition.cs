// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Pure.DI;
using static Pure.DI.Lifetime;

namespace Rivendell.App;

/// <summary>
/// Compile-time composition root (Pure.DI). Lives here, not in the web project, so a Merlin host
/// can reuse it unchanged.
/// </summary>
public partial class Composition
{
	[System.Diagnostics.Conditional("DI")]
	private static void Setup() =>
		DI.Setup(nameof(Composition))
			.Arg<Settings>("settings")
			.Bind<StatusDeps>().As(Singleton).To((Settings settings) => Deps.ForStatus(settings))
			.Root<StatusDeps>("StatusDeps")
			.Bind<PublishDeps>().As(Singleton).To((Settings settings) => Deps.ForPublish(settings))
			.Bind<Publisher>().As(Singleton).To<Publisher>()
			.Root<Publisher>("Publisher")
			.Bind<EditorDeps>().As(Singleton)
				.To((Settings settings, Publisher publisher) => Deps.ForEditor(settings, publisher))
			.Root<EditorDeps>("EditorDeps");
}
