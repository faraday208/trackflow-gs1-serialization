using Microsoft.AspNetCore.Mvc;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/stats")]
public class StatsController : ControllerBase
{
    private readonly StatsService _statsService;

    public StatsController(StatsService statsService)
    {
        _statsService = statsService;
    }

    /// <summary>
    /// Totals for an overview: work orders by status, serial numbers (how many are in a box, how many are rejected and
    /// still waiting), boxes and pallets. Counts everything that is not deleted. Open to everyone (it is a GET).
    /// </summary>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<StatsDto>> Get(CancellationToken cancellationToken)
    {
        return Ok(await _statsService.GetAsync(cancellationToken));
    }
}
