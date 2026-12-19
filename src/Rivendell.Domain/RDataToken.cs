using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// One field of a record's data in presentation format (RFC 1035 §5.1).
/// </summary>
/// <param name="Octets">The value with quotes and escapes removed, one character per octet.</param>
/// <param name="IsPlain">Whether the field had no quotes or escapes.</param>
internal sealed record RDataToken(string Octets, bool IsPlain)
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Split a record's data into fields. It must be on one line, so text can never add a record to a zone file.
    /// </summary>
    /// <param name="text">The data in presentation format.</param>
    /// <returns>The fields, or a failure for a control character, comment, bracket, open quote or bad escape.</returns>
    internal static Result<ImmutableArray<RDataToken>> Split(string text)
    {
        var octets = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));
        var tokens = ImmutableArray.CreateBuilder<RDataToken>();
        var i = 0;

        while (true)
        {
            while (i < octets.Length && octets[i] is ' ' or '\t')
            {
                i++;
            }

            if (i == octets.Length)
            {
                return tokens.ToImmutable();
            }

            var value = new StringBuilder();
            var isPlain = true;
            var inQuotes = false;

            while (i < octets.Length && (inQuotes || octets[i] is not (' ' or '\t')))
            {
                var c = octets[i++];
                switch (c)
                {
                    case '"':
                        inQuotes = !inQuotes;
                        isPlain = false;
                        break;

                    case ';' or '(' or ')' when !inQuotes:
                        return Invalid("'{Character}' must be inside quotes", c);

                    case (< ' ' or '\x7f') and not '\t':
                        return Invalid("Control characters and line breaks are not allowed");

                    case '\\':
                        isPlain = false;
                        if (Unescape(octets.AsSpan(i)) is not (var octet, var length and > 0))
                        {
                            return Invalid("'\\' must be followed by a character, or by three digits up to 255");
                        }

                        value.Append(octet);
                        i += length;
                        break;

                    default:
                        value.Append(c);
                        break;
                }
            }

            if (inQuotes)
            {
                return Invalid("A quote is not closed");
            }

            tokens.Add(new(value.ToString(), isPlain));
        }
    }

    /// <summary>
    /// Read octets as UTF-8 text.
    /// </summary>
    /// <param name="octets">One character per octet.</param>
    /// <returns>The text, or a failure if the octets are not UTF-8, as they could not be written back unchanged.</returns>
    internal static Result<string> ToText(string octets)
    {
        try
        {
            return StrictUtf8.GetString(Encoding.Latin1.GetBytes(octets));
        }
        catch (DecoderFallbackException)
        {
            return Invalid("The text is not valid UTF-8");
        }
    }

    /// <summary>
    /// Quote octets, escaping quotes, backslashes and everything outside printable ASCII.
    /// </summary>
    /// <param name="octets">The octets.</param>
    /// <returns>A quoted string.</returns>
    internal static string Quote(ReadOnlySpan<byte> octets)
    {
        var quoted = new StringBuilder("\"");
        foreach (var octet in octets)
        {
            _ = octet switch
            {
                (byte)'"' or (byte)'\\' => quoted.Append('\\').Append((char)octet),
                >= 0x20 and <= 0x7e => quoted.Append((char)octet),
                _ => quoted.Append('\\').Append(octet.ToString("D3", CultureInfo.InvariantCulture)),
            };
        }

        return quoted.Append('"').ToString();
    }

    // the octet after a backslash and how many characters it took, or a length of 0 if it isn't a valid escape
    private static (char Octet, int Length) Unescape(ReadOnlySpan<char> rest) =>
        rest switch
        {
            [>= '0' and <= '9', >= '0' and <= '9', >= '0' and <= '9', ..]
                when byte.TryParse(rest[..3], NumberStyles.None, CultureInfo.InvariantCulture, out var octet) =>
                ((char)octet, 3),
            [(>= ' ' and < '0') or (> '9' and not '\x7f'), ..] => (rest[0], 1),
            _ => default,
        };

    private static Failure Invalid(string message, params object?[] args) =>
        R.Fail(message, args).WithKind(FailureKind.Invalid);
}
