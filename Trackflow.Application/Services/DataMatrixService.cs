using Microsoft.EntityFrameworkCore;
using Trackflow.Application.GS1;
using Trackflow.Infrastructure.Data;

namespace Trackflow.Application.Services;

/// <summary>
/// Produces the GS1 DataMatrix symbol that would be printed on a serialized unit
/// </summary>
public class DataMatrixService
{
    private readonly AppDbContext _context;
    private readonly GS1Service _gs1Service;
    private readonly GS1DataMatrixGenerator _generator;

    public DataMatrixService(AppDbContext context, GS1Service gs1Service, GS1DataMatrixGenerator generator)
    {
        _context = context;
        _gs1Service = gs1Service;
        _generator = generator;
    }

    /// <summary>
    /// Builds the GS1 DataMatrix SVG of a serial number from its product GTIN and work order expiry/lot.
    /// Returns null when the serial number does not exist.
    /// </summary>
    public async Task<string?> GetSvgAsync(Guid serialNumberId, int moduleSize = GS1DataMatrixGenerator.DefaultModuleSize)
    {
        var serial = await _context.SerialNumbers
            .Include(s => s.WorkOrder)
                .ThenInclude(w => w.Product)
            .FirstOrDefaultAsync(s => s.Id == serialNumberId);

        if (serial == null)
            return null;

        var data = _gs1Service.GenerateDataMatrixData(
            serial.WorkOrder.Product.GTIN,
            serial.Serial,
            serial.WorkOrder.ExpiryDate,
            serial.WorkOrder.LotNumber);

        return _generator.GenerateSvg(data, moduleSize);
    }
}
