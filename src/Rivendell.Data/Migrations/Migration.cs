// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

/// <summary>
/// One numbered change to the database schema.
/// </summary>
/// <param name="Version">The number, starting from 1 with no gaps.</param>
/// <param name="Name">What it does, for error messages.</param>
/// <param name="Sql">The statements to run. They share one transaction.</param>
internal sealed record Migration(int Version, string Name, string Sql);
