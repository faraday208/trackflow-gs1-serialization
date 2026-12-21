using Microsoft.AspNetCore.Mvc;
using Trackflow.Application.Exceptions;
using Trackflow.Application.Services;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/packing-units")]
public class PackingUnitsController : ControllerBase
{
    private readonly AggregationService _aggregationService;

    public PackingUnitsController(AggregationService aggregationService)
    {
        _aggregationService = aggregationService;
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
            throw new NotFoundException("Packing unit not found");

        return Content(zpl, "text/plain");
    }
}
