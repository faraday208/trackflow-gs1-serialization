using Microsoft.AspNetCore.Mvc;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/trace")]
public class TraceController : ControllerBase
{
    private readonly TraceService _traceService;

    public TraceController(TraceService traceService)
    {
        _traceService = traceService;
    }

    /// <summary>
    /// Finds where a code is, across all work orders: an 18-digit SSCC (bare, <c>00</c> + SSCC or <c>(00)</c> + SSCC), a serial number
    /// as stored, or the GS1 element string of a unit (bracketed <c>(01)...(21)...</c>, or raw scanner data with FNC1/GS separators;
    /// (01) GTIN and (21) serial number identify the unit, other elements are ignored).
    /// Each match carries the chain from the top: work order, product, customer, pallet and box, and for a unit its serial
    /// number, status and element string. Serial numbers are unique per GTIN, not globally, so a serial number can match in
    /// several products; at most 20 matches are listed and <c>truncated</c> says when there were more.
    /// This is a search: a well-formed code that nothing carries answers 200 with an empty list. An empty, too long or malformed
    /// code answers 400. Deleted rows and rows of deleted work orders are never returned.
    /// </summary>
    /// <param name="code">The code to look for</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TraceResultDto>> Trace([FromQuery] string? code, CancellationToken cancellationToken)
    {
        var result = await _traceService.TraceAsync(code, cancellationToken);
        return Ok(result);
    }
}
