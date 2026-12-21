using System.Globalization;
using System.Text;
using ZXing;
using ZXing.Common;
using ZXing.OneD;

namespace Trackflow.Application.GS1;

/// <summary>
/// Creates GS1-128 barcodes (Code 128 with FNC1 in first position) and renders them as SVG.
/// </summary>
public class GS1128BarcodeGenerator
{
    public const int MinModuleWidth = 1;
    public const int MaxModuleWidth = 10;
    public const int DefaultModuleWidth = 2;

    /// <summary>Bar height in modules; about 15% of the symbol length, readable at label size</summary>
    public const int BarHeightModules = 40;

    /// <summary>Quiet zone left and right of the symbol, in modules (GS1 General Specifications: at least 10)</summary>
    public const int QuietZoneModules = 10;

    /// <summary>
    /// Encodes the element string of AI (00) + SSCC (<c>00</c> followed by 18 digits) into a module row without margin.
    /// GS1Format makes the writer emit FNC1 right after the start character (verified against ZXing.Net 0.16.11 by a decode test).
    /// </summary>
    public BitMatrix CreateSsccMatrix(string sscc)
    {
        if (sscc is null || sscc.Length != 18 || !sscc.All(char.IsAsciiDigit) || !SSCCGenerator.ValidateSSCC(sscc))
            throw new ArgumentException("SSCC must be 18 digits with a valid check digit", nameof(sscc));

        var writer = new BarcodeWriterGeneric
        {
            Format = BarcodeFormat.CODE_128,
            Options = new Code128EncodingOptions { GS1Format = true, Margin = 0, PureBarcode = true }
        };
        return writer.Encode("00" + sscc);
    }

    /// <summary>
    /// Renders a one-row module matrix as a self-contained SVG: viewBox in modules scaled by <paramref name="moduleWidth"/>,
    /// black bars (one rect per run of dark modules) on white, a quiet zone of <see cref="QuietZoneModules"/> modules and no text.
    /// </summary>
    public string RenderSvg(BitMatrix matrix, int moduleWidth = DefaultModuleWidth)
    {
        moduleWidth = Math.Clamp(moduleWidth, MinModuleWidth, MaxModuleWidth);
        var inv = CultureInfo.InvariantCulture;
        var modules = matrix.Width + 2 * QuietZoneModules;
        var width = modules * moduleWidth;
        var height = BarHeightModules * moduleWidth;

        var path = new StringBuilder();
        var x = 0;
        while (x < matrix.Width)
        {
            if (!matrix[x, 0])
            {
                x++;
                continue;
            }

            var start = x;
            while (x < matrix.Width && matrix[x, 0]) x++;
            path.Append(inv, $"M{(start + QuietZoneModules) * moduleWidth} 0h{(x - start) * moduleWidth}v{height}h-{(x - start) * moduleWidth}z");
        }

        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\" shape-rendering=\"crispEdges\">" +
               $"<rect width=\"{width}\" height=\"{height}\" fill=\"#fff\"/>" +
               $"<path fill=\"#000\" d=\"{path}\"/>" +
               "</svg>";
    }

    /// <summary>Encodes the SSCC and renders it as SVG in one step</summary>
    public string GenerateSsccSvg(string sscc, int moduleWidth = DefaultModuleWidth) => RenderSvg(CreateSsccMatrix(sscc), moduleWidth);
}
