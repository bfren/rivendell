// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Data;

/// <summary>
/// Running SQL in a transaction, and converting values to and from what SQLite stores.
/// </summary>
internal static class Sql
{
	// SQLITE_CONSTRAINT_UNIQUE
	private const int UniqueConstraintFailed =
		2067;

	/// <summary>
	/// Run a function that returns a result, and turn anything it throws into a failure.
	/// </summary>
	/// <typeparam name="T">The value type.</typeparam>
	/// <param name="f">The function.</param>
	/// <returns>
	/// Its result, or a failure holding the exception: a <see cref="FailureKind.Conflict"/> for a value that must be
	/// unique and is already in use, such as a zone name.
	/// </returns>
	internal static Task<Result<T>> TryAsync<T>(Func<Task<Result<T>>> f) =>
		R.TryAsync(f, ToFailure).BindAsync(x => x);

	/// <summary>
	/// Run statements that return no rows.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="sql">The statements.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <param name="parameters">Their parameters.</param>
	/// <returns>The number of rows changed.</returns>
	internal static async Task<int> ExecuteAsync(
		this SqliteTransaction tx,
		string sql,
		CancellationToken ct,
		params (string Name, object? Value)[] parameters)
	{
		await using var command = Command(tx, sql, parameters);
		return await command.ExecuteNonQueryAsync(ct);
	}

	/// <summary>
	/// Run a statement that returns one whole number.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="sql">The statement.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <param name="parameters">Its parameters.</param>
	/// <returns>The number.</returns>
	internal static async Task<long> ScalarAsync(
		this SqliteTransaction tx,
		string sql,
		CancellationToken ct,
		params (string Name, object? Value)[] parameters)
	{
		await using var command = Command(tx, sql, parameters);
		return Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// Run a query and map each row.
	/// </summary>
	/// <typeparam name="T">The type of a mapped row.</typeparam>
	/// <param name="tx">The transaction.</param>
	/// <param name="sql">The query.</param>
	/// <param name="map">Maps the row the reader is on.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <param name="parameters">The query's parameters.</param>
	/// <returns>Every row, or the failure of the first row that could not be mapped.</returns>
	internal static async Task<Result<ImmutableArray<T>>> QueryAsync<T>(
		this SqliteTransaction tx,
		string sql,
		Func<SqliteDataReader, Result<T>> map,
		CancellationToken ct,
		params (string Name, object? Value)[] parameters)
	{
		await using var command = Command(tx, sql, parameters);
		await using var reader = await command.ExecuteReaderAsync(ct);

		var rows = ImmutableArray.CreateBuilder<T>();
		while (await reader.ReadAsync(ct))
		{
			switch (map(reader))
			{
				case Ok<T>(var row):
					rows.Add(row);
					break;
				case Failure failure:
					return failure;
			}
		}

		return rows.ToImmutable();
	}

	/// <summary>
	/// Read a column that holds an unsigned 32-bit number, such as a serial or a TTL.
	/// </summary>
	/// <param name="reader">The reader.</param>
	/// <param name="ordinal">The column.</param>
	/// <returns>The number.</returns>
	/// <exception cref="OverflowException">The number is out of range.</exception>
	internal static uint GetUInt32(this SqliteDataReader reader, int ordinal) =>
		checked((uint)reader.GetInt64(ordinal));

	/// <summary>
	/// Read a text column that may be null.
	/// </summary>
	/// <param name="reader">The reader.</param>
	/// <param name="ordinal">The column.</param>
	/// <returns>The text, or <see langword="null"/>.</returns>
	internal static string? GetText(this SqliteDataReader reader, int ordinal) =>
		reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

	/// <summary>
	/// Return text to store in a column or JSON property that may be null.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <returns>The text, or <see langword="null"/> for <c>None</c>.</returns>
	internal static string? OrNull(this Maybe<string> text) =>
		text is Some<string>(var x) ? x : null;

	/// <summary>
	/// Return text read from a column or JSON property that may be null.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <returns>The text, or <c>None</c> for <see langword="null"/>.</returns>
	internal static Maybe<string> ToMaybe(this string? text) =>
		text is null ? M.None : text;

	/// <summary>
	/// Return a time to store: UTC, in ISO 8601.
	/// </summary>
	/// <param name="time">The time, with any offset.</param>
	/// <returns>The text, which <see cref="ParseTime"/> reads back.</returns>
	internal static string FormatTime(DateTimeOffset time) =>
		time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

	/// <summary>
	/// Read a time written by <see cref="FormatTime"/>.
	/// </summary>
	/// <param name="text">The stored text.</param>
	/// <returns>The time, in UTC.</returns>
	/// <exception cref="FormatException">The text was not written by <see cref="FormatTime"/>.</exception>
	internal static DateTimeOffset ParseTime(string text) =>
		DateTimeOffset.ParseExact(text, "O", CultureInfo.InvariantCulture);

	private static Failure ToFailure(Exception e) =>
		e is SqliteException { SqliteExtendedErrorCode: UniqueConstraintFailed }
			? R.Fail(e).WithKind(FailureKind.Conflict)
			: R.Fail(e);

	private static SqliteCommand Command(SqliteTransaction tx, string sql, (string Name, object? Value)[] parameters)
	{
		var db = tx.Connection ?? throw new InvalidOperationException("The transaction has already finished.");
		var command = db.CreateCommand();
		command.CommandText = sql;

		foreach (var (name, value) in parameters)
		{
			command.Parameters.AddWithValue(name, value ?? DBNull.Value);
		}

		return command;
	}
}
