using Microsoft.EntityFrameworkCore;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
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
    private readonly ZplLabelGenerator _zplGenerator;

    public DataMatrixService(AppDbContext context, GS1Service gs1Service, GS1DataMatrixGenerator generator)
    {
        _context = context;
        _gs1Service = gs1Service;
        _generator = generator;
        _zplGenerator = new ZplLabelGenerator(gs1Service);
    }

    /// <summary>
    /// Builds the GS1 DataMatrix SVG of a serial number from its product GTIN and work order expiry/lot.
    /// Returns null when the serial number does not exist.
    /// </summary>
    public async Task<string?> GetSvgAsync(Guid serialNumberId, int moduleSize = GS1DataMatrixGenerator.DefaultModuleSize, CancellationToken cancellationToken = default)
    {
        var serial = await LoadSerialAsync(serialNumberId, cancellationToken);

        if (serial == null)
            return null;

        var data = _gs1Service.GenerateDataMatrixData(
            serial.WorkOrder.Product.GTIN,
            serial.Serial,
            serial.WorkOrder.ExpiryDate,
            serial.WorkOrder.LotNumber);

        return _generator.GenerateSvg(data, moduleSize);
    }

    /// <summary>
    /// Builds the ZPL II item label (GS1 DataMatrix plus human-readable lines) of a serial number.
    /// Returns null when the serial number does not exist.
    /// </summary>
    public async Task<string?> GetZplAsync(Guid serialNumberId, CancellationToken cancellationToken = default)
    {
        var serial = await LoadSerialAsync(serialNumberId, cancellationToken);

        if (serial == null)
            return null;

        return _zplGenerator.Generate(
            serial.WorkOrder.Product.GTIN,
            serial.Serial,
            serial.WorkOrder.ExpiryDate,
            serial.WorkOrder.LotNumber,
            serial.WorkOrder.Product.Name);
    }

    private Task<SerialNumber?> LoadSerialAsync(Guid serialNumberId, CancellationToken cancellationToken)
    {
        return _context.SerialNumbers
            .Include(s => s.WorkOrder)
                .ThenInclude(w => w.Product)
            .FirstOrDefaultAsync(s => s.Id == serialNumberId, cancellationToken);
    }
}
