using System.Text.RegularExpressions;

namespace Trackflow.Web.Model;

/// <summary>One application identifier of a GS1 element string, with its meaning and a readable form of the value.</summary>
public sealed record ApplicationIdentifier(string Ai, string Meaning, string Value, string? Note = null);

/// <summary>Reads the human-readable element string the API returns, e.g. <c>(01)00614141123452(21)1(17)281231(10)LOT</c>.</summary>
public static partial class Gs1ElementString
{
    [GeneratedRegex(@"\((\d{2,4})\)")]
    private static partial Regex AiPattern();

    public static IReadOnlyList<ApplicationIdentifier> Parse(string elementString)
    {
        var result = new List<ApplicationIdentifier>();
        var matches = AiPattern().Matches(elementString);
        for (var i = 0; i < matches.Count; i++)
        {
            var start = matches[i].Index + matches[i].Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : elementString.Length;
            var ai = matches[i].Groups[1].Value;
            var value = elementString[start..end];
            result.Add(new ApplicationIdentifier(ai, Meaning(ai), value, ai == "17" ? ExpiryNote(value) : null));
        }
        return result;
    }

    private static string Meaning(string ai) => ai switch
    {
        "00" => "SSCC",
        "01" => "GTIN",
        "10" => "Batch / lot",
        "17" => "Expiry date (YYMMDD)",
        "21" => "Serial number",
        _ => "Application identifier"
    };

    /// <summary>YYMMDD as a calendar date; GS1 reads day 00 as the last day of the month.</summary>
    private static string? ExpiryNote(string value)
    {
        if (value.Length != 6 || !value.All(char.IsAsciiDigit))
            return null;
        var year = 2000 + int.Parse(value[..2]);
        var month = int.Parse(value[2..4]);
        var day = int.Parse(value[4..6]);
        if (month is < 1 or > 12)
            return null;
        if (day == 0)
            day = DateTime.DaysInMonth(year, month);
        return day <= DateTime.DaysInMonth(year, month) ? $"{year:D4}-{month:D2}-{day:D2}" : null;
    }
}
