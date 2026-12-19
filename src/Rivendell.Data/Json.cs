// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Wrap;

namespace Rivendell.Data;

/// <summary>
/// The JSON kept in database columns.
/// </summary>
[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	RespectNullableAnnotations = true,
	RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(RecordRow[]))]
internal sealed partial class Json : JsonSerializerContext
{
	/// <summary>
	/// Read a JSON array.
	/// </summary>
	/// <typeparam name="T">The type of an item.</typeparam>
	/// <param name="json">The JSON.</param>
	/// <param name="type">The array type, from <see cref="Default"/>.</param>
	/// <returns>The array, or a failure if the JSON is not valid.</returns>
	internal static Result<T[]> Parse<T>(string json, JsonTypeInfo<T[]> type) =>
		R.Try(() => JsonSerializer.Deserialize(json, type) ?? throw new JsonException("Expected an array, not null."));
}
