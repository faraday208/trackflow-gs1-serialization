using System.Globalization;
using System.Text;
using ZXing;
using ZXing.Common;
using ZXing.Datamatrix;
using ZXing.Datamatrix.Encoder;

namespace Trackflow.Application.GS1;

/// <summary>
/// Creates GS1 DataMatrix symbols (ECC 200, square, FNC1 in first position) and renders them as SVG.
/// </summary>
public class GS1DataMatrixGenerator
{
    public const int MinModuleSize = 1;
    public const int MaxModuleSize = 20;
    public const int DefaultModuleSize = 6;

    /// <summary>Quiet zone around the symbol, in modules</summary>
    public const int QuietZoneModules = 2;

    /// <summary>
    /// Encodes the data (see <see cref="GS1Service.GenerateDataMatrixData"/>) into a DataMatrix module matrix without margin.
    /// GS1Format makes the encoder emit the leading FNC1 and turn every GS (ASCII 29) into an FNC1 codeword.
    /// This only works with CompactEncoding enabled; the default encoder path ignores GS1Format
    /// (verified against ZXing.Net 0.16.11).
    /// </summary>
    public BitMatrix CreateMatrix(string data)
    {
        var writer = new BarcodeWriterGeneric
        {
            Format = BarcodeFormat.DATA_MATRIX,
            Options = new DatamatrixEncodingOptions
            {
                GS1Format = true,
                CompactEncoding = true,
                SymbolShape = SymbolShapeHint.FORCE_SQUARE,
                Margin = 0
            }
        };
        return writer.Encode(data);
    }

    /// <summary>
    /// Renders a module matrix as a self-contained SVG: white background, one path subpath per dark module,
    /// crisp edges and a quiet zone of <see cref="QuietZoneModules"/> modules.
    /// </summary>
    public string RenderSvg(BitMatrix matrix, int moduleSize = DefaultModuleSize)
    {
        moduleSize = Math.Clamp(moduleSize, MinModuleSize, MaxModuleSize);
        var inv = CultureInfo.InvariantCulture;
        var size = (matrix.Width + 2 * QuietZoneModules) * moduleSize;

        var path = new StringBuilder();
        for (var y = 0; y < matrix.Height; y++)
        {
            for (var x = 0; x < matrix.Width; x++)
            {
                if (!matrix[x, y]) continue;
                path.Append(inv, $"M{(x + QuietZoneModules) * moduleSize} {(y + QuietZoneModules) * moduleSize}h{moduleSize}v{moduleSize}h-{moduleSize}z");
            }
        }

        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 {size} {size}\" shape-rendering=\"crispEdges\">" +
               $"<rect width=\"{size}\" height=\"{size}\" fill=\"#fff\"/>" +
               $"<path fill=\"#000\" d=\"{path}\"/>" +
               "</svg>";
    }

    /// <summary>Encodes the data and renders it as SVG in one step</summary>
    public string GenerateSvg(string data, int moduleSize = DefaultModuleSize) => RenderSvg(CreateMatrix(data), moduleSize);
}
