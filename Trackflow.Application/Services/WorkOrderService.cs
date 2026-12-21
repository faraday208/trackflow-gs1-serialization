using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

public class WorkOrderService
{
    private readonly AppDbContext _context;
    private readonly GS1Service _gs1Service;

    private const int MaxLotNumberLength = 20;
    private const int MaxQuantity = 10_000;

    private readonly WorkOrderLimits _limits;

    public WorkOrderService(AppDbContext context, GS1Service gs1Service, WorkOrderLimits? limits = null)
    {
        _context = context;
        _gs1Service = gs1Service;
        _limits = limits ?? WorkOrderLimits.None;
    }

    public async Task<List<WorkOrderDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.WorkOrders
            .Include(w => w.Product)
            .OrderByDescending(w => w.CreatedAt)
            .Select(w => new WorkOrderDto
            {
                Id = w.Id,
                ProductId = w.ProductId,
                ProductName = w.Product.Name,
                GTIN = w.Product.GTIN,
                Quantity = w.Quantity,
                LotNumber = w.LotNumber,
                ExpiryDate = WireTime.ToDate(w.ExpiryDate),
                Status = w.Status,
                BoxCapacity = w.BoxCapacity,
                PalletCapacity = w.PalletCapacity,
                CreatedAt = WireTime.ToUtc(w.CreatedAt)
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<WorkOrderDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.WorkOrders
            .Include(w => w.Product)
            .Where(w => w.Id == id)
            .Select(w => new WorkOrderDto
            {
                Id = w.Id,
                ProductId = w.ProductId,
                ProductName = w.Product.Name,
                GTIN = w.Product.GTIN,
                Quantity = w.Quantity,
                LotNumber = w.LotNumber,
                ExpiryDate = WireTime.ToDate(w.ExpiryDate),
                Status = w.Status,
                BoxCapacity = w.BoxCapacity,
                PalletCapacity = w.PalletCapacity,
                CreatedAt = WireTime.ToUtc(w.CreatedAt)
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<WorkOrderDetailDto?> GetDetailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var workOrder = await _context.WorkOrders
            .Include(w => w.Product)
                .ThenInclude(p => p.Customer)
            .Include(w => w.SerialNumbers)
            .Include(w => w.PackingUnits)
            .FirstOrDefaultAsync(w => w.Id == id, cancellationToken);

        if (workOrder == null)
            return null;

        var serialsPerUnit = workOrder.SerialNumbers
            .Where(s => s.PackingUnitId != null)
            .GroupBy(s => s.PackingUnitId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        var dto = new WorkOrderDetailDto
        {
            Id = workOrder.Id,
            Quantity = workOrder.Quantity,
            LotNumber = workOrder.LotNumber,
            ExpiryDate = WireTime.ToDate(workOrder.ExpiryDate),
            Status = workOrder.Status,
            BoxCapacity = workOrder.BoxCapacity,
            PalletCapacity = workOrder.PalletCapacity,
            CreatedAt = WireTime.ToUtc(workOrder.CreatedAt),
            Product = new ProductDto
            {
                Id = workOrder.Product.Id,
                CustomerId = workOrder.Product.CustomerId,
                CustomerName = workOrder.Product.Customer.CompanyName,
                GTIN = workOrder.Product.GTIN,
                Name = workOrder.Product.Name,
                CreatedAt = WireTime.ToUtc(workOrder.Product.CreatedAt)
            },
            Customer = new CustomerDto
            {
                Id = workOrder.Product.Customer.Id,
                CompanyName = workOrder.Product.Customer.CompanyName,
                GLN = workOrder.Product.Customer.GLN,
                Description = workOrder.Product.Customer.Description,
                CreatedAt = WireTime.ToUtc(workOrder.Product.Customer.CreatedAt)
            },
            SerialNumbers = workOrder.SerialNumbers
                .OrderBy(s => s.Serial)
                .Select(s => new SerialNumberDto
                {
                    Id = s.Id,
                    Serial = s.Serial,
                    Status = s.Status,
                    GS1Barcode = s.GS1Barcode,
                    PackingUnitId = s.PackingUnitId
                })
                .ToList(),
            PackingUnits = workOrder.PackingUnits
                .Where(p => p.ParentId == null)
                .Select(p => MapPackingUnit(p, workOrder.PackingUnits.ToList(), serialsPerUnit))
                .ToList(),
            TotalSerials = workOrder.SerialNumbers.Count,
            AggregatedSerials = workOrder.SerialNumbers.Count(s => s.PackingUnitId != null),
            TotalBoxes = workOrder.PackingUnits.Count(p => p.Type == PackingUnitType.Box),
            TotalPallets = workOrder.PackingUnits.Count(p => p.Type == PackingUnitType.Pallet)
        };

        return dto;
    }

    private PackingUnitDto MapPackingUnit(PackingUnit unit, List<PackingUnit> allUnits, Dictionary<Guid, int> serialsPerUnit)
    {
        var children = allUnits.Where(u => u.ParentId == unit.Id).ToList();

        return new PackingUnitDto
        {
            Id = unit.Id,
            Type = unit.Type,
            SSCC = unit.SSCC,
            ParentId = unit.ParentId,
            // Box: number of serials in it; pallet: number of child boxes
            ItemCount = unit.Type == PackingUnitType.Box
                ? serialsPerUnit.GetValueOrDefault(unit.Id)
                : children.Count,
            Children = children.Select(c => MapPackingUnit(c, allUnits, serialsPerUnit)).ToList()
        };
    }

    public async Task<WorkOrderDto> CreateAsync(CreateWorkOrderDto dto, CancellationToken cancellationToken = default)
    {
        if (dto.Quantity <= 0)
            throw new InvalidRequestException("Quantity must be greater than 0");
        var maxQuantity = Math.Min(MaxQuantity, _limits.MaxQuantity ?? MaxQuantity);
        if (dto.Quantity > maxQuantity)
            throw new InvalidRequestException($"Quantity must be at most {maxQuantity}");
        if (dto.BoxCapacity <= 0)
            throw new InvalidRequestException("Box capacity must be greater than 0");
        if (dto.PalletCapacity <= 0)
            throw new InvalidRequestException("Pallet capacity must be greater than 0");
        if (dto.SerialStart < 0)
            throw new InvalidRequestException("Serial start must not be negative");
        if ((long)dto.SerialStart + dto.Quantity - 1 > int.MaxValue)
            throw new InvalidRequestException("Serial start plus quantity exceeds the supported serial number range");
        if (string.IsNullOrWhiteSpace(dto.LotNumber))
            throw new InvalidRequestException("Lot number is required");
        if (dto.LotNumber.Length > MaxLotNumberLength)
            throw new InvalidRequestException($"Lot number must be at most {MaxLotNumberLength} characters (GS1 AI (10) limit)");

        // The product row stays locked until the work order is saved, so a concurrent product delete cannot slip in
        return await _context.WithParentLockAsync<Product, WorkOrderDto>(dto.ProductId, async () =>
        {
            var product = await _context.Products
                .Include(p => p.Customer)
                .FirstAsync(p => p.Id == dto.ProductId, cancellationToken);

            await EnforceCapacityAsync(dto.Quantity, cancellationToken);

            // A serial number is unique per GTIN, forever: it may already be printed on a physical item, so ranges of
            // deleted work orders (and of deleted product rows that carried the same GTIN) stay reserved. That is why this
            // one query ignores the soft-delete filters. Only one live product can hold a GTIN (unique filtered index) and
            // deleted rows cannot get new work orders, so the product row lock taken above serializes every writer of this GTIN.
            var rangeStart = dto.SerialStart.ToString().PadLeft(10, '0');
            var rangeEnd = ((long)dto.SerialStart + dto.Quantity - 1).ToString().PadLeft(10, '0');
            var taken = await _context.SerialNumbers
                .IgnoreQueryFilters()
                .Where(s => s.WorkOrder.Product.GTIN == product.GTIN
                            && s.Serial.CompareTo(rangeStart) >= 0
                            && s.Serial.CompareTo(rangeEnd) <= 0)
                .GroupBy(_ => 1)
                .Select(g => new { First = g.Min(s => s.Serial), Last = g.Max(s => s.Serial) })
                .FirstOrDefaultAsync(cancellationToken);
            if (taken != null)
            {
                throw new ConflictException(
                    $"Serial range {rangeStart}-{rangeEnd} overlaps serial numbers already used or reserved for this GTIN " +
                    $"(taken: {taken.First}-{taken.Last}). Serial numbers are never reissued, even after their work order was deleted. " +
                    "Choose a different serial start.");
            }

            // The expiry is a calendar date: stored as midnight of that date, never shifted by a time zone
            var expiry = WireTime.ToStored(dto.ExpiryDate);

            var workOrder = new WorkOrder
            {
                Id = Guid.NewGuid(),
                ProductId = dto.ProductId,
                Quantity = dto.Quantity,
                LotNumber = dto.LotNumber,
                ExpiryDate = expiry,
                SerialStart = dto.SerialStart,
                BoxCapacity = dto.BoxCapacity,
                PalletCapacity = dto.PalletCapacity,
                Status = WorkOrderStatus.Created
            };

            _context.WorkOrders.Add(workOrder);

            // Generate the serial numbers
            var serialNumbers = new List<SerialNumber>();
            for (int i = 0; i < dto.Quantity; i++)
            {
                var serialNumber = (dto.SerialStart + i).ToString().PadLeft(10, '0');
                var gs1Barcode = _gs1Service.GenerateGS1Barcode(
                    product.GTIN,
                    serialNumber,
                    expiry,
                    dto.LotNumber
                );

                serialNumbers.Add(new SerialNumber
                {
                    Id = Guid.NewGuid(),
                    WorkOrderId = workOrder.Id,
                    Serial = serialNumber,
                    GS1Barcode = gs1Barcode,
                    Status = SerialNumberStatus.Generated
                });
            }

            _context.SerialNumbers.AddRange(serialNumbers);
            await _context.SaveChangesAsync(cancellationToken);

            return new WorkOrderDto
            {
                Id = workOrder.Id,
                ProductId = workOrder.ProductId,
                ProductName = product.Name,
                GTIN = product.GTIN,
                Quantity = workOrder.Quantity,
                LotNumber = workOrder.LotNumber,
                ExpiryDate = WireTime.ToDate(workOrder.ExpiryDate),
                Status = workOrder.Status,
                BoxCapacity = workOrder.BoxCapacity,
                PalletCapacity = workOrder.PalletCapacity,
                CreatedAt = WireTime.ToUtc(workOrder.CreatedAt)
            };
        }, onParentMissing: () => throw new InvalidRequestException("Product not found"), cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The optional capacity limits of <see cref="WorkOrderLimits"/> (a public demo must not grow without bound).
    /// The counts run inside the product lock transaction. On SQLite that transaction holds the single write lock, so
    /// the check is exact; on SQL Server two work orders for different products can pass it at the same moment, so
    /// the limit may be exceeded by the number of simultaneous requests (it is a guard rail, not an invariant).
    /// </summary>
    private async Task EnforceCapacityAsync(int quantity, CancellationToken cancellationToken)
    {
        if (_limits.MaxLiveWorkOrders is { } maxLive && await _context.WorkOrders.CountAsync(cancellationToken) >= maxLive)
            throw new ConflictException(
                $"The limit of {maxLive} work orders is reached. Delete a work order before creating another.");

        // Soft-deleted serials still occupy storage (and stay reserved), so they are counted too
        if (_limits.MaxStoredSerialNumbers is { } maxStored
            && await _context.SerialNumbers.IgnoreQueryFilters().CountAsync(cancellationToken) + (long)quantity > maxStored)
            throw new ConflictException(
                $"The storage limit of {maxStored} serial numbers (deleted work orders included) would be exceeded. " +
                "Create a smaller work order; the demo data is reset daily.");
    }

    public async Task<bool> UpdateStatusAsync(Guid id, WorkOrderStatus status, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status))
            throw new InvalidRequestException($"Invalid work order status: {(int)status}");

        var workOrder = await _context.WorkOrders.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (workOrder == null)
            return false;

        workOrder.Status = status;
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Aggregation, box/pallet creation and reset lock the same work order row, so no packing unit can be added
        // after the children were loaded here and be left alive under the deleted work order
        return await _context.WithParentLockAsync<WorkOrder, bool>(id, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.SerialNumbers)
                .Include(w => w.PackingUnits)
                .FirstAsync(w => w.Id == id, cancellationToken);

            foreach (var serial in workOrder.SerialNumbers)
                serial.MarkDeleted();
            foreach (var unit in workOrder.PackingUnits)
                unit.MarkDeleted();
            workOrder.MarkDeleted();
            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }, onParentMissing: () => false, cancellationToken: cancellationToken);
    }

    public async Task<bool> ResetWorkOrderAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Same lock as aggregation and delete: the packing units of a work order change one operation at a time
        return await _context.WithParentLockAsync<WorkOrder, bool>(id, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.SerialNumbers)
                .Include(w => w.PackingUnits)
                .FirstAsync(w => w.Id == id, cancellationToken);

            // Set all serials back to Generated, remove their packing unit links and forget the print and inspection times
            foreach (var serial in workOrder.SerialNumbers)
                serial.ResetToGenerated();

            // Delete all packing units
            foreach (var unit in workOrder.PackingUnits)
                unit.MarkDeleted();

            // Set the work order status to Created
            workOrder.Status = WorkOrderStatus.Created;

            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }, onParentMissing: () => false, cancellationToken: cancellationToken);
    }
}
