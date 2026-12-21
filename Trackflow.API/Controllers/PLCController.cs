using Microsoft.AspNetCore.Mvc;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PLCController : ControllerBase
{
    private readonly PLCService _plcService;

    public PLCController(PLCService plcService)
    {
        _plcService = plcService;
    }

    /// <summary>
    /// Starts the production line
    /// </summary>
    [HttpPost("{workOrderId:guid}/start")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    [ProblemResponse(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PLCStatus>> Start(Guid workOrderId, CancellationToken cancellationToken)
    {
        var result = await _plcService.StartProductionAsync(workOrderId, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Stops the production line
    /// </summary>
    [HttpPost("{workOrderId:guid}/stop")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PLCStatus>> Stop(Guid workOrderId, CancellationToken cancellationToken)
    {
        var result = await _plcService.StopProductionAsync(workOrderId, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Gets the PLC status
    /// </summary>
    [HttpGet("{workOrderId:guid}/status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PLCStatus>> GetStatus(Guid workOrderId, CancellationToken cancellationToken)
    {
        var result = await _plcService.GetStatusAsync(workOrderId, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Sends the pallet complete signal
    /// </summary>
    [HttpPost("pallet/{palletId:guid}/complete")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<bool>> PalletComplete(Guid palletId, CancellationToken cancellationToken)
    {
        var result = await _plcService.PalletCompleteSignalAsync(palletId, cancellationToken);
        return Ok(result);
    }
}
