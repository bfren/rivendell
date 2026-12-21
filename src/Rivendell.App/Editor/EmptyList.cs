// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;

namespace Rivendell.App;

/// <summary>
/// What a page shows in place of a list that has nothing in it: what to do next.
/// </summary>
/// <param name="Title">What to do.</param>
/// <param name="Text">Why, in a sentence or two.</param>
/// <param name="Actions">The pages that do it.</param>
public sealed record EmptyList(string Title, string Text, ImmutableArray<PageLink> Actions);
