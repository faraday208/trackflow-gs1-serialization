using Microsoft.AspNetCore.Mvc;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/packing-units")]
public class PackingUnitsController : ControllerBase
{
    private const string PackingUnitNotFound = "Packing unit not found";

    private readonly AggregationService _aggregationService;

    public PackingUnitsController(AggregationService aggregationService)
    {
        _aggregationService = aggregationService;
    }

    /// <summary>
    /// Gets one box or pallet: SSCC, place in the hierarchy and contents (a pallet lists its boxes, a box its serial numbers).
    /// 404 when the packing unit does not exist, is deleted or belongs to a deleted work order.
    /// </summary>
    /// <param name="id">Packing unit id (box or pallet, see /api/workorders/{id}/detail)</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PackingUnitDetailDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var unit = await _aggregationService.GetPackingUnitAsync(id, cancellationToken)
            ?? throw new NotFoundException(PackingUnitNotFound);

        return Ok(unit);
    }

    /// <summary>
    /// Gets the GS1-128 barcode (Code 128 with FNC1, element string AI (00) + SSCC) of a box or pallet as SVG.
    /// Bars only: the digits are not part of the image.
    /// </summary>
    /// <param name="id">Packing unit id (box or pallet, see /api/workorders/{id}/detail)</param>
    /// <param name="moduleWidth">Width of one module in pixels (default 2, clamped to 1-10)</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpGet("{id:guid}/barcode.svg")]
    [Produces("image/svg+xml")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "image/svg+xml")]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBarcodeSvg(
        Guid id, [FromQuery] int moduleWidth = GS1128BarcodeGenerator.DefaultModuleWidth,
        CancellationToken cancellationToken = default)
    {
        moduleWidth = Math.Clamp(moduleWidth, GS1128BarcodeGenerator.MinModuleWidth, GS1128BarcodeGenerator.MaxModuleWidth);
        var svg = await _aggregationService.GetBarcodeSvgAsync(id, moduleWidth, cancellationToken)
            ?? throw new NotFoundException(PackingUnitNotFound);

        return Content(svg, "image/svg+xml");
    }

    /// <summary>
    /// Gets a ZPL II logistic label (203 dpi, 4 x 6 inch) for a box or pallet: GS1-128 barcode of AI (00) + SSCC,
    /// SSCC in clear text, company, product, contents, lot and expiry.
    /// Rendered with Labelary during development; not printed on a physical Zebra printer.
    /// </summary>
    /// <param name="id">Packing unit id (box or pallet, see /api/workorders/{id}/detail)</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpGet("{id:guid}/label.zpl")]
    [Produces("text/plain")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/plain")]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetLabelZpl(Guid id, CancellationToken cancellationToken)
    {
        var zpl = await _aggregationService.GetLabelZplAsync(id, cancellationToken);
        if (zpl == null)
            throw new NotFoundException(PackingUnitNotFound);

        return Content(zpl, "text/plain");
    }
}
