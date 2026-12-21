using System.Text;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.GS1;

/// <summary>
/// Builds a ZPL II logistic label (203 dpi, 4 x 6 inch, 812 x 1218 dots) for a box or pallet: a simplified GS1 logistic
/// label with company, product, contents, lot and expiry, the SSCC in clear text and a GS1-128 barcode of AI (00) + SSCC.
/// Generation is a pure function of its arguments. The output has been rendered with Labelary only;
/// it has not been printed on a physical Zebra printer.
/// </summary>
public static class ZplSsccLabelGenerator
{
    public const int LabelWidthDots = 812;
    public const int LabelHeightDots = 1218;

    private const char FieldHexIndicator = '\\';

    /// <summary>
    /// Builds the label of one packing unit.
    /// </summary>
    /// <param name="sscc">18-digit SSCC with a valid check digit</param>
    /// <param name="type">Box or pallet</param>
    /// <param name="contentCount">Items in a box, or boxes on a pallet</param>
    /// <param name="lotNumber">Lot of the work order; the line is omitted when empty</param>
    /// <param name="expiryDate">Expiry of the work order, printed as yyyy-MM-dd</param>
    /// <exception cref="ArgumentException">The SSCC is not 18 digits with a valid check digit</exception>
    public static string Generate(
        string sscc, PackingUnitType type, int contentCount,
        string companyName, string productName, string lotNumber, DateTime expiryDate)
    {
        // The SSCC goes into the barcode data unescaped (it contains ">" invocation codes around it), so only digits may pass
        if (sscc is null || sscc.Length != 18 || !sscc.All(char.IsAsciiDigit) || !SSCCGenerator.ValidateSSCC(sscc))
            throw new ArgumentException("SSCC must be 18 digits with a valid check digit", nameof(sscc));

        var zpl = new StringBuilder();
        zpl.Append("^XA\n");
        zpl.Append("^CI28\n");
        zpl.Append($"^PW{LabelWidthDots}\n");
        zpl.Append($"^LL{LabelHeightDots}\n");

        var y = 40;
        var company = ZplLabelGenerator.CleanProductName(companyName);
        if (company.Length > 0)
        {
            AppendLine(zpl, 40, y, 52, company);
            y += 80;
        }

        var product = ZplLabelGenerator.CleanProductName(productName);
        if (product.Length > 0)
        {
            AppendLine(zpl, 40, y, 44, product);
            y += 70;
        }

        var contents = type == PackingUnitType.Pallet
            ? $"Pallet - {contentCount} {(contentCount == 1 ? "box" : "boxes")}"
            : $"Box - {contentCount} {(contentCount == 1 ? "item" : "items")}";
        AppendLine(zpl, 40, y, 44, contents);
        y += 70;

        var lot = ZplLabelGenerator.CleanProductName(lotNumber);
        if (lot.Length > 0)
        {
            AppendLine(zpl, 40, y, 40, $"Lot: {lot}");
            y += 60;
        }

        AppendLine(zpl, 40, y, 40, $"Expiry: {expiryDate:yyyy-MM-dd}");

        // Separator, then SSCC title and digits
        zpl.Append("^FO40,520^GB732,4,4^FS\n");
        AppendLine(zpl, 40, 560, 44, "SSCC");
        AppendLine(zpl, 40, 630, 76, sscc);

        // GS1-128: ^BC with mode N, start code C (">;"), FNC1 (">8"), then AI 00 and the 18 digits = 10 digit pairs.
        // Interpretation line off (f=N): the label prints its own "(00) ..." line so the parentheses of the AI show.
        // ^BY4 gives 156 modules x 4 dots = 624 dots, centered in 812.
        zpl.Append("^BY4,3,300\n");
        zpl.Append($"^FO94,820^BCN,300,N,N,N,N^FD>;>800{sscc}^FS\n");
        AppendLine(zpl, 40, 1150, 52, $"(00) {sscc}");

        zpl.Append("^XZ\n");
        return zpl.ToString();
    }

    private static void AppendLine(StringBuilder zpl, int x, int y, int height, string text)
    {
        // ^FH with an explicit indicator, same as the item label: \XX hex escapes keep ^ and ~ from starting a command
        zpl.Append($"^FO{x},{y}^A0N,{height},{height - 4}^FH{FieldHexIndicator}^FD{ZplLabelGenerator.EscapeField(text)}^FS\n");
    }
}
