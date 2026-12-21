using System.Text;

namespace Trackflow.Application.GS1;

/// <summary>
/// Builds a ZPL II item label (203 dpi, about 50 x 30 mm, 400 x 240 dots) with a GS1 DataMatrix and human-readable lines.
/// Generation is a pure function of its arguments. The output has been rendered with Labelary only;
/// it has not been printed on a physical Zebra printer.
/// </summary>
public class ZplLabelGenerator
{
    public const int LabelWidthDots = 400;
    public const int LabelHeightDots = 240;

    /// <summary>
    /// Escape sequence control character passed to ^BX (parameter g). GS1 element data never contains it:
    /// '#' is not in the GS1 character set, so no literal escape character needs to be encoded in the barcode data.
    /// It is set explicitly because the default differs between printer firmware versions.
    /// </summary>
    public const char BarcodeEscape = '#';

    /// <summary>Longest product name printed; the rest is cut so the line stays inside the label</summary>
    public const int MaxProductNameLength = 30;

    private const char FieldHexIndicator = '\\';

    private readonly GS1Service _gs1Service;

    public ZplLabelGenerator(GS1Service gs1Service)
    {
        _gs1Service = gs1Service;
    }

    /// <summary>
    /// Builds the label for one serialized unit. The DataMatrix carries the same data as the SVG symbol:
    /// leading FNC1, (01) GTIN, (21) serial, FNC1 separator, (17) expiry, (10) lot.
    /// </summary>
    /// <exception cref="ArgumentException">GTIN, serial or lot cannot be encoded (see <see cref="GS1Service.GenerateDataMatrixData"/>)</exception>
    public string Generate(string gtin, string serialNumber, DateTime expiryDate, string lotNumber, string productName)
    {
        var data = _gs1Service.GenerateDataMatrixData(gtin, serialNumber, expiryDate, lotNumber);

        // FNC1 is "<escape>1" inside ^FD: once at the start (GS1 symbol) and in place of every GS separator
        var fnc1 = $"{BarcodeEscape}1";
        var barcodeData = fnc1 + data.Replace(GS1Service.GroupSeparator.ToString(), fnc1);

        var zpl = new StringBuilder();
        zpl.Append("^XA\n");
        zpl.Append("^CI28\n");
        zpl.Append($"^PW{LabelWidthDots}\n");
        zpl.Append($"^LL{LabelHeightDots}\n");
        // ^BX o=N (normal), h=5 dots per module, s=200 (ECC 200), c/r/f default, g=escape char, a=1 (square)
        zpl.Append($"^FO16,16^BXN,5,200,,,,{BarcodeEscape},1^FD{barcodeData}^FS\n");

        AppendLine(zpl, 190, 20, 22, $"(01) {gtin.PadLeft(14, '0')}");
        AppendLine(zpl, 190, 60, 22, $"(21) {serialNumber}");
        AppendLine(zpl, 190, 100, 22, $"(17) {expiryDate:yyMMdd}");
        AppendLine(zpl, 190, 140, 22, $"(10) {lotNumber}");

        var name = CleanProductName(productName);
        if (name.Length > 0)
            AppendLine(zpl, 16, 190, 26, name);

        zpl.Append("^XZ\n");
        return zpl.ToString();
    }

    private static void AppendLine(StringBuilder zpl, int x, int y, int height, string text)
    {
        // ^FH with an explicit indicator: bytes written as \XX are decoded by the printer, so ^ and ~ cannot start a command
        zpl.Append($"^FO{x},{y}^A0N,{height},{height - 4}^FH{FieldHexIndicator}^FD{EscapeField(text)}^FS\n");
    }

    internal static string CleanProductName(string? productName)
    {
        if (string.IsNullOrWhiteSpace(productName))
            return string.Empty;

        var cleaned = new string(productName.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return cleaned.Length > MaxProductNameLength ? cleaned[..MaxProductNameLength].TrimEnd() : cleaned;
    }

    /// <summary>
    /// Makes text safe for a ^FH field: control characters become spaces, and the characters that carry meaning
    /// in ZPL (^ command prefix, ~ command prefix, the ^FH indicator itself) are written as \XX hex escapes.
    /// </summary>
    public static string EscapeField(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsControl(c))
                sb.Append(' ');
            else if (c is '^' or '~' or FieldHexIndicator)
                sb.Append(FieldHexIndicator).Append(((int)c).ToString("X2"));
            else
                sb.Append(c);
        }

        return sb.ToString();
    }
}
