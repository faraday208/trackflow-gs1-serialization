using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Trackflow.API.Authentication;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SerializationController : ControllerBase
{
    private const string SerialNotFound = "Serial number not found";

    private readonly PrinterService _printerService;
    private readonly CameraService _cameraService;
    private readonly PLCService _plcService;
    private readonly DataMatrixService _dataMatrixService;

    public SerializationController(
        PrinterService printerService,
        CameraService cameraService,
        PLCService plcService,
        DataMatrixService dataMatrixService)
    {
        _printerService = printerService;
        _cameraService = cameraService;
        _plcService = plcService;
        _dataMatrixService = dataMatrixService;
    }

    /// <summary>
    /// Prints all generated serials of a work order
    /// </summary>
    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{workOrderId:guid}/print")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PrintBatchResult>> PrintAll(Guid workOrderId, CancellationToken cancellationToken)
    {
        var result = await _printerService.PrintBatchAsync(workOrderId, cancellationToken: cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Prints a given number of serials of a work order
    /// </summary>
    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{workOrderId:guid}/print/{count:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PrintBatchResult>> PrintCount(Guid workOrderId, int count, CancellationToken cancellationToken)
    {
        var result = await _printerService.PrintBatchAsync(workOrderId, count, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Verifies all printed serials of a work order
    /// </summary>
    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{workOrderId:guid}/verify")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<VerifyBatchResult>> VerifyAll(Guid workOrderId, CancellationToken cancellationToken)
    {
        var result = await _cameraService.VerifyBatchAsync(workOrderId, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Verifies a single serial number
    /// </summary>
    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{serialId:guid}/verify-single")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<VerifyResult>> VerifySingle(Guid serialId, CancellationToken cancellationToken)
    {
        var result = await _cameraService.VerifyAsync(serialId, cancellationToken: cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Re-verifies a rejected serial (manual check)
    /// </summary>
    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{serialId:guid}/retry-verify")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<VerifyResult>> RetryVerify(Guid serialId, CancellationToken cancellationToken)
    {
        var result = await _cameraService.RetryVerifyAsync(serialId, cancellationToken: cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Gets the production status statistics
    /// </summary>
    [HttpGet("{workOrderId:guid}/status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProductionStatus>> GetStatus(Guid workOrderId, CancellationToken cancellationToken)
    {
        var result = await _plcService.GetProductionStatusAsync(workOrderId, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Gets the GS1 DataMatrix symbol of a serial number as SVG (GTIN, serial, expiry date and lot)
    /// </summary>
    /// <param name="serialId">Serial number id</param>
    /// <param name="moduleSize">Size of one module in pixels (default 6, clamped to 1-20)</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpGet("{serialId:guid}/datamatrix")]
    [Produces("image/svg+xml")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "image/svg+xml")]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDataMatrix(
        Guid serialId, [FromQuery] int moduleSize = GS1DataMatrixGenerator.DefaultModuleSize,
        CancellationToken cancellationToken = default)
    {
        moduleSize = Math.Clamp(moduleSize, GS1DataMatrixGenerator.MinModuleSize, GS1DataMatrixGenerator.MaxModuleSize);
        var svg = await _dataMatrixService.GetSvgAsync(serialId, moduleSize, cancellationToken);
        if (svg == null)
            throw new NotFoundException(SerialNotFound);

        return Content(svg, "image/svg+xml");
    }

    /// <summary>
    /// Gets a ZPL II item label (203 dpi, about 50 x 30 mm) for a serial number: GS1 DataMatrix plus GTIN, serial, expiry, lot and product name.
    /// Rendered with Labelary during development; not printed on a physical Zebra printer.
    /// </summary>
    /// <param name="serialId">Serial number id</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpGet("{serialId:guid}/label.zpl")]
    [Produces("text/plain")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/plain")]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetLabelZpl(Guid serialId, CancellationToken cancellationToken)
    {
        var zpl = await _dataMatrixService.GetZplAsync(serialId, cancellationToken);
        if (zpl == null)
            throw new NotFoundException(SerialNotFound);

        return Content(zpl, "text/plain");
    }
}
