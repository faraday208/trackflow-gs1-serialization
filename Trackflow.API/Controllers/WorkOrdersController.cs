using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Trackflow.API.Authentication;
using Trackflow.Application.Exceptions;
using Trackflow.Application.Services;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class WorkOrdersController : ControllerBase
{
    private const string WorkOrderNotFound = "Work order not found";

    private readonly WorkOrderService _workOrderService;
    private readonly AggregationService _aggregationService;
    private readonly EpcisExportService _epcisExportService;

    public WorkOrdersController(WorkOrderService workOrderService, AggregationService aggregationService, EpcisExportService epcisExportService)
    {
        _workOrderService = workOrderService;
        _aggregationService = aggregationService;
        _epcisExportService = epcisExportService;
    }

    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<WorkOrderDto>>> GetAll(CancellationToken cancellationToken)
    {
        var workOrders = await _workOrderService.GetAllAsync(cancellationToken);
        return Ok(workOrders);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WorkOrderDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var workOrder = await _workOrderService.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException(WorkOrderNotFound);

        return Ok(workOrder);
    }

    [HttpGet("{id:guid}/detail")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WorkOrderDetailDto>> GetDetail(Guid id, CancellationToken cancellationToken)
    {
        var detail = await _workOrderService.GetDetailAsync(id, cancellationToken)
            ?? throw new NotFoundException(WorkOrderNotFound);

        return Ok(detail);
    }

    /// <summary>
    /// EPCIS 2.0 export (JSON-LD) of the work order: commissioning, inspection and packing events derived from the
    /// recorded state at request time (there is no event store). 404 when the work order does not exist or is deleted.
    /// </summary>
    [HttpGet("{id:guid}/epcis")]
    [Produces(EpcisJson.MediaType)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEpcis(Guid id, CancellationToken cancellationToken)
    {
        var document = await _epcisExportService.GetDocumentAsync(id, cancellationToken)
            ?? throw new NotFoundException(WorkOrderNotFound);

        // Serialized here so the property names and media type do not depend on the MVC formatter configuration
        return Content(JsonSerializer.Serialize(document, EpcisJson.Options), EpcisJson.MediaType);
    }

    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProblemResponse(StatusCodes.Status400BadRequest)]
    [ProblemResponse(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<WorkOrderDto>> Create(CreateWorkOrderDto dto, CancellationToken cancellationToken)
    {
        var workOrder = await _workOrderService.CreateAsync(dto, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = workOrder.Id }, workOrder);
    }

    [HttpPut("{id:guid}/status")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProblemResponse(StatusCodes.Status400BadRequest)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] WorkOrderStatus status, CancellationToken cancellationToken)
    {
        if (!await _workOrderService.UpdateStatusAsync(id, status, cancellationToken))
            throw new NotFoundException(WorkOrderNotFound);

        return NoContent();
    }

    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{id:guid}/aggregate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    [ProblemResponse(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AggregationResultDto>> Aggregate(Guid id, CancellationToken cancellationToken)
    {
        var result = await _aggregationService.AggregateWorkOrderAsync(id, cancellationToken);
        return Ok(result);
    }

    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{id:guid}/boxes")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProblemResponse(StatusCodes.Status400BadRequest)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    [ProblemResponse(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PackingUnitDto>> CreateBox(Guid id, [FromBody] List<Guid> serialNumberIds, CancellationToken cancellationToken)
    {
        var box = await _aggregationService.CreateBoxAsync(id, serialNumberIds, cancellationToken);
        return CreatedAtAction(nameof(PackingUnitsController.GetById), "PackingUnits", new { id = box.Id }, box);
    }

    [Authorize(Policy = OperatorDefaults.Policy)]
    [HttpPost("{id:guid}/pallets")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProblemResponse(StatusCodes.Status400BadRequest)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    [ProblemResponse(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PackingUnitDto>> CreatePallet(Guid id, [FromBody] List<Guid> boxIds, CancellationToken cancellationToken)
    {
        var pallet = await _aggregationService.CreatePalletAsync(id, boxIds, cancellationToken);
        return CreatedAtAction(nameof(PackingUnitsController.GetById), "PackingUnits", new { id = pallet.Id }, pallet);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (!await _workOrderService.DeleteAsync(id, cancellationToken))
            throw new NotFoundException(WorkOrderNotFound);

        return NoContent();
    }

    [HttpPost("{id:guid}/reset")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reset(Guid id, CancellationToken cancellationToken)
    {
        if (!await _workOrderService.ResetWorkOrderAsync(id, cancellationToken))
            throw new NotFoundException(WorkOrderNotFound);

        return NoContent();
    }
}
