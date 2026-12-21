using System.Text;

namespace Trackflow.Application.GS1;

/// <summary>
/// Builds canonical GS1 Digital Link URIs (https://id.gs1.org/...) for the identifiers EPCIS events carry:
/// serialised item (AI 01 + 21), logistic unit (AI 00) and location (AI 414). Used instead of urn:epc:id: URNs because
/// those need the GS1 company prefix length, which this system does not know.
/// </summary>
public static class GS1DigitalLink
{
    private const string Prefix = "https://id.gs1.org";

    /// <summary>Serialised trade item: /01/{gtin14}/21/{serial}. A shorter GTIN is zero-padded to 14 digits.</summary>
    public static string Sgtin(string gtin, string serial) =>
        $"{Prefix}/01/{gtin.PadLeft(14, '0')}/21/{EncodeValue(serial)}";

    /// <summary>Logistic unit: /00/{sscc}.</summary>
    public static string Sscc(string sscc) => $"{Prefix}/00/{sscc}";

    /// <summary>Physical location identified by a GLN without extension: /414/{gln}.</summary>
    public static string Sgln(string gln) => $"{Prefix}/414/{gln}";

    /// <summary>
    /// Percent-encodes an element string value for a URI path segment. Only the RFC 3986 unreserved characters
    /// (letters, digits, '-', '.', '_', '~') stay literal, which covers the characters the Digital Link standard says
    /// must be encoded ('#', '/', '%', '&amp;', '+', ',', '!', '(', ')', '*', ''', ':', ';', '&lt;', '=', '&gt;', '?', '"')
    /// for the 82-character GS1 set.
    /// </summary>
    public static string EncodeValue(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~'))
                sb.Append(c);
            else
                sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }
}
