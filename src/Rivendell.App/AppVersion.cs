// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Reflection;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// The version of this copy of Rivendell.
/// </summary>
public static class AppVersion
{
	/// <summary>
	/// The version in the <c>Version</c> file, such as <c>0.5.0</c>.
	/// </summary>
	// by way of the build, which adds the commit after a +. Native AOT keeps this attribute
	public static readonly string Current =
		M.Wrap(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>())
			.Map(x => x.InformationalVersion.Split('+')[0])
			.UnwrapOr("");
}
