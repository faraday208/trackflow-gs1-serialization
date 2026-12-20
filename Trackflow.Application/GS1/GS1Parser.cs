using System.Globalization;
using Trackflow.Shared.DTOs;

namespace Trackflow.Application.GS1;

/// <summary>
/// Parses GS1 element strings into Application Identifiers (AIs). Supports the AIs the simulation uses:
/// 00 SSCC, 01 GTIN, 10 batch/lot, 11 production date, 17 expiry date, 21 serial number.
/// Input is either the human-readable bracketed form, <c>(01)04006381333931(21)0000000001</c>, or raw scanner data
/// (optional symbology identifier ]d2 / ]C1 / ]Q3, variable-length elements terminated by GS or end of data).
/// </summary>
public class GS1Parser
{
    private const char GS = GS1Service.GroupSeparator;
    private const int MaxVariableLength = 20;

    private static readonly string[] SymbologyIdentifiers = ["]d2", "]C1", "]Q3"];

    private sealed record AiDefinition(string Ai, string Title, int FixedLength, bool IsDate = false)
    {
        public bool IsFixed => FixedLength > 0;
    }

    private static readonly Dictionary<string, AiDefinition> Definitions = new[]
    {
        new AiDefinition("00", "SSCC", 18),
        new AiDefinition("01", "GTIN", 14),
        new AiDefinition("10", "BATCH/LOT", 0),
        new AiDefinition("11", "PROD DATE", 6, IsDate: true),
        new AiDefinition("17", "USE BY OR EXPIRY", 6, IsDate: true),
        new AiDefinition("21", "SERIAL", 0)
    }.ToDictionary(d => d.Ai);

    private readonly TimeProvider _timeProvider;

    public GS1Parser() : this(TimeProvider.System)
    {
    }

    public GS1Parser(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Parses a GS1 element string. Positions in error messages are 0-based indexes into <paramref name="data"/>.
    /// Content problems of a single element (check digit, impossible date, characters outside the GS1 character set)
    /// are reported on that element; structural problems throw.
    /// </summary>
    /// <exception cref="ArgumentException">Data is empty, an AI is unknown, or the element structure is broken
    /// (truncated or non-numeric fixed-length field, variable field over 20 characters, duplicate AI)</exception>
    public GS1ParseResult Parse(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
            throw new ArgumentException("Data must not be empty.");

        var pos = 0;
        foreach (var symbology in SymbologyIdentifiers)
        {
            if (data.StartsWith(symbology, StringComparison.Ordinal))
            {
                pos = symbology.Length;
                break;
            }
        }

        if (pos == 0 && data[0] == ']')
            throw new ArgumentException("Unsupported symbology identifier at position 0 (supported: ]d2, ]C1, ]Q3).");

        while (pos < data.Length && data[pos] == GS)
            pos++;

        var elements = pos < data.Length && data[pos] == '('
            ? ParseBracketed(data, pos)
            : ParseRaw(data, pos);

        if (elements.Count == 0)
            throw new ArgumentException("Data contains no elements.");

        return new GS1ParseResult { Valid = elements.All(e => e.Valid), Elements = elements };
    }

    private List<GS1ElementDto> ParseBracketed(string data, int pos)
    {
        var elements = new List<GS1ElementDto>();
        var seen = new HashSet<string>();

        while (pos < data.Length)
        {
            if (data[pos] != '(')
                throw new ArgumentException($"Expected '(' at position {pos}.");

            var close = data.IndexOf(')', pos);
            if (close < 0)
                throw new ArgumentException($"Missing ')' for the AI starting at position {pos}.");

            var ai = data.Substring(pos + 1, close - pos - 1);
            var definition = Lookup(ai, pos);

            var valueStart = close + 1;
            var valueEnd = data.IndexOf('(', valueStart);
            if (valueEnd < 0)
                valueEnd = data.Length;

            var value = data[valueStart..valueEnd];
            elements.Add(BuildElement(definition, value, valueStart, seen));
            pos = valueEnd;
        }

        return elements;
    }

    private List<GS1ElementDto> ParseRaw(string data, int pos)
    {
        var elements = new List<GS1ElementDto>();
        var seen = new HashSet<string>();

        while (pos < data.Length)
        {
            // A GS after a fixed-length element (or doubled) carries no information
            if (data[pos] == GS)
            {
                pos++;
                continue;
            }

            if (pos + 2 > data.Length || !char.IsAsciiDigit(data[pos]) || !char.IsAsciiDigit(data[pos + 1]))
                throw new ArgumentException($"Expected a 2-digit AI at position {pos}.");

            var definition = Lookup(data.Substring(pos, 2), pos);
            var valueStart = pos + 2;

            if (definition.IsFixed)
            {
                var available = data.Length - valueStart;
                if (available < definition.FixedLength)
                    throw new ArgumentException(
                        $"AI {definition.Ai} needs {definition.FixedLength} digits at position {valueStart} but only {available} remain (truncated data).");

                elements.Add(BuildElement(definition, data.Substring(valueStart, definition.FixedLength), valueStart, seen));
                pos = valueStart + definition.FixedLength;
            }
            else
            {
                var end = data.IndexOf(GS, valueStart);
                if (end < 0)
                    end = data.Length;

                if (end - valueStart > MaxVariableLength)
                    throw new ArgumentException(
                        $"AI {definition.Ai} at position {pos} exceeds {MaxVariableLength} characters; a GS separator is probably missing.");

                elements.Add(BuildElement(definition, data[valueStart..end], valueStart, seen));
                pos = end;
            }
        }

        return elements;
    }

    private static AiDefinition Lookup(string ai, int position)
    {
        if (ai.Length != 2 || !ai.All(char.IsAsciiDigit))
            throw new ArgumentException($"Invalid AI '{ai}' at position {position}: an AI is 2 digits.");

        return Definitions.TryGetValue(ai, out var definition)
            ? definition
            : throw new ArgumentException($"Unknown or unsupported AI '{ai}' at position {position} (supported: {string.Join(", ", Definitions.Keys)}).");
    }

    private GS1ElementDto BuildElement(AiDefinition definition, string value, int valuePosition, HashSet<string> seen)
    {
        if (!seen.Add(definition.Ai))
            throw new ArgumentException($"AI {definition.Ai} appears more than once (duplicate value at position {valuePosition}).");

        if (definition.IsFixed)
        {
            if (value.Length != definition.FixedLength)
                throw new ArgumentException($"AI {definition.Ai} must be {definition.FixedLength} digits at position {valuePosition}, got {value.Length}.");
            if (!value.All(char.IsAsciiDigit))
                throw new ArgumentException($"AI {definition.Ai} must contain digits only (position {valuePosition}).");
        }
        else
        {
            if (value.Length == 0)
                throw new ArgumentException($"AI {definition.Ai} has an empty value at position {valuePosition}.");
            if (value.Length > MaxVariableLength)
                throw new ArgumentException($"AI {definition.Ai} at position {valuePosition} exceeds {MaxVariableLength} characters.");
        }

        var element = new GS1ElementDto { Ai = definition.Ai, Title = definition.Title, Value = value, Valid = true };

        if (definition.Ai is "00" or "01")
        {
            if (!GS1CheckDigit.IsValid(value))
                Fail(element, $"Check digit mismatch: expected {GS1CheckDigit.Calculate(value[..^1])}");
        }
        else if (definition.IsDate)
        {
            var date = ParseDate(value);
            if (date == null)
                Fail(element, "Invalid date (expected a real calendar date in YYMMDD form)");
            else
                element.Date = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        else if (!value.All(IsCharacterSet82))
        {
            Fail(element, "Value contains characters outside the GS1 character set");
        }

        return element;
    }

    private static void Fail(GS1ElementDto element, string error)
    {
        element.Valid = false;
        element.Error = error;
    }

    private static bool IsCharacterSet82(char c) => GS1Service.IsCharacterSet82(c);

    /// <summary>
    /// YYMMDD to a date. DD = 00 means the last day of the month. The century follows the GS1 sliding window:
    /// YY more than 50 years ahead of the current year belongs to the previous century, more than 50 years behind to the next.
    /// </summary>
    private DateOnly? ParseDate(string yymmdd)
    {
        var yy = int.Parse(yymmdd.AsSpan(0, 2), CultureInfo.InvariantCulture);
        var month = int.Parse(yymmdd.AsSpan(2, 2), CultureInfo.InvariantCulture);
        var day = int.Parse(yymmdd.AsSpan(4, 2), CultureInfo.InvariantCulture);

        var currentYear = _timeProvider.GetUtcNow().Year;
        var century = currentYear / 100 * 100;
        var difference = yy - currentYear % 100;
        if (difference >= 51)
            century -= 100;
        else if (difference <= -50)
            century += 100;

        var year = century + yy;
        if (month is < 1 or > 12)
            return null;

        var daysInMonth = DateTime.DaysInMonth(year, month);
        if (day == 0)
            day = daysInMonth;
        if (day > daysInMonth)
            return null;

        return new DateOnly(year, month, day);
    }
}
