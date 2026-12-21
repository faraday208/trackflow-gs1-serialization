using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

public class AggregationService
{
    private readonly AppDbContext _context;
    private readonly GS1128BarcodeGenerator _barcodeGenerator = new();

    public AggregationService(AppDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Performs automatic aggregation for a work order
    /// - Only serial numbers in "Verified" status are included
    /// - First splits the serial numbers into boxes
    /// - Then splits the boxes into pallets
    /// </summary>
    public async Task<AggregationResultDto> AggregateWorkOrderAsync(Guid workOrderId, CancellationToken cancellationToken = default)
    {
        // The work order row stays locked for the whole operation, so a concurrent delete cannot leave new packing units under it
        return await _context.WithParentLockAsync<WorkOrder, AggregationResultDto>(workOrderId, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.Product)
                    .ThenInclude(p => p.Customer)
                .Include(w => w.SerialNumbers)
                .Include(w => w.PackingUnits)
                .FirstAsync(w => w.Id == workOrderId, cancellationToken);

            // Validate everything before touching existing data, so a rejected call destroys nothing
            var companyPrefix = GetCompanyPrefix(workOrder.Product.Customer.GLN);

            // Take only serials in "Verified" status (workflow: Generated -> Printed -> Verified -> Aggregated)
            var availableSerials = workOrder.SerialNumbers
                .Where(s => s.Status == SerialNumberStatus.Verified)
                .OrderBy(s => s.Serial)
                .ToList();

            if (availableSerials.Count == 0)
                throw new ConflictException("No verified serial numbers found for aggregation. Print and verify the serials first.");

            // Clear the existing aggregation (reset aggregated serials)
            foreach (var serial in workOrder.SerialNumbers.Where(s => s.Status == SerialNumberStatus.Aggregated))
                serial.ResetToGenerated(); // Revert from Aggregated to Generated (the workflow starts over)
            foreach (var unit in workOrder.PackingUnits)
                unit.MarkDeleted();
            await _context.SaveChangesAsync(cancellationToken);

            var boxCount = (int)Math.Ceiling((double)availableSerials.Count / workOrder.BoxCapacity);
            var palletCount = (int)Math.Ceiling((double)boxCount / workOrder.PalletCapacity);

            // One block for the whole run: every box and pallet of this call gets a reference from it
            var ssccGenerator = new SSCCGenerator(companyPrefix, await ReserveSerialReferencesAsync(companyPrefix, boxCount + palletCount, cancellationToken));

            var boxes = new List<PackingUnit>();
            var pallets = new List<PackingUnit>();

            // Create the boxes
            for (int i = 0; i < boxCount; i++)
            {
                var box = new PackingUnit
                {
                    Id = Guid.NewGuid(),
                    WorkOrderId = workOrderId,
                    Type = PackingUnitType.Box,
                    SSCC = ssccGenerator.GenerateSSCC()
                };
                boxes.Add(box);

                // Assign the serial numbers belonging to this box
                var serialsForBox = availableSerials
                    .Skip(i * workOrder.BoxCapacity)
                    .Take(workOrder.BoxCapacity)
                    .ToList();

                foreach (var serial in serialsForBox)
                {
                    serial.PackingUnitId = box.Id;
                    serial.Status = SerialNumberStatus.Aggregated;
                }
            }

            // Create the pallets
            for (int i = 0; i < palletCount; i++)
            {
                var pallet = new PackingUnit
                {
                    Id = Guid.NewGuid(),
                    WorkOrderId = workOrderId,
                    Type = PackingUnitType.Pallet,
                    SSCC = ssccGenerator.GenerateSSCC()
                };
                pallets.Add(pallet);

                // Assign the boxes belonging to this pallet
                var boxesForPallet = boxes
                    .Skip(i * workOrder.PalletCapacity)
                    .Take(workOrder.PalletCapacity)
                    .ToList();

                foreach (var box in boxesForPallet)
                {
                    box.ParentId = pallet.Id;
                }
            }

            _context.PackingUnits.AddRange(pallets);
            _context.PackingUnits.AddRange(boxes);

            // Update the work order status
            workOrder.Status = WorkOrderStatus.Completed;

            await _context.SaveChangesAsync(cancellationToken);

            return new AggregationResultDto
            {
                WorkOrderId = workOrderId,
                TotalSerials = availableSerials.Count,
                TotalBoxes = boxes.Count,
                TotalPallets = pallets.Count,
                BoxCapacity = workOrder.BoxCapacity,
                PalletCapacity = workOrder.PalletCapacity
            };
        }, onParentMissing: () => throw new NotFoundException("Work order not found"), cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Adds the given serial numbers to a box (only those in Verified status)
    /// </summary>
    public async Task<PackingUnitDto> CreateBoxAsync(Guid workOrderId, List<Guid> serialNumberIds, CancellationToken cancellationToken = default)
    {
        if (serialNumberIds == null || serialNumberIds.Count == 0)
            throw new InvalidRequestException("A box needs at least one serial number");
        if (serialNumberIds.Distinct().Count() != serialNumberIds.Count)
            throw new InvalidRequestException("A serial number can be listed only once");

        // The work order row stays locked for the whole operation, so a concurrent delete cannot leave new packing units under it
        return await _context.WithParentLockAsync<WorkOrder, PackingUnitDto>(workOrderId, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.Product)
                    .ThenInclude(p => p.Customer)
                .FirstAsync(w => w.Id == workOrderId, cancellationToken);

            // Take only serials that are Verified and not yet aggregated
            var serials = await _context.SerialNumbers
                .Where(s => serialNumberIds.Contains(s.Id) &&
                           s.WorkOrderId == workOrderId &&
                           s.PackingUnitId == null &&
                           s.Status == SerialNumberStatus.Verified)
                .ToListAsync(cancellationToken);

            if (serials.Count != serialNumberIds.Count)
            {
                // An id that is no serial of this work order is a bad reference (400); a serial that exists but is not
                // Verified or already sits in a box conflicts with its current state (409)
                var existing = await _context.SerialNumbers.CountAsync(s => serialNumberIds.Contains(s.Id) && s.WorkOrderId == workOrderId, cancellationToken);
                if (existing != serialNumberIds.Count)
                    throw new InvalidRequestException("Some serial numbers do not exist in this work order");

                throw new ConflictException("Some serial numbers are not eligible. Only verified (Verified) and not yet aggregated serials can be selected.");
            }

            var companyPrefix = GetCompanyPrefix(workOrder.Product.Customer.GLN);
            var ssccGenerator = new SSCCGenerator(companyPrefix, await ReserveSerialReferencesAsync(companyPrefix, 1, cancellationToken));

            var box = new PackingUnit
            {
                Id = Guid.NewGuid(),
                WorkOrderId = workOrderId,
                Type = PackingUnitType.Box,
                SSCC = ssccGenerator.GenerateSSCC()
            };

            foreach (var serial in serials)
            {
                serial.PackingUnitId = box.Id;
                serial.Status = SerialNumberStatus.Aggregated;
            }

            _context.PackingUnits.Add(box);
            await _context.SaveChangesAsync(cancellationToken);

            return new PackingUnitDto
            {
                Id = box.Id,
                Type = box.Type,
                SSCC = box.SSCC,
                ItemCount = serials.Count
            };
        }, onParentMissing: () => throw new NotFoundException("Work order not found"), cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Adds the given boxes to a pallet
    /// </summary>
    public async Task<PackingUnitDto> CreatePalletAsync(Guid workOrderId, List<Guid> boxIds, CancellationToken cancellationToken = default)
    {
        if (boxIds == null || boxIds.Count == 0)
            throw new InvalidRequestException("A pallet needs at least one box");
        if (boxIds.Distinct().Count() != boxIds.Count)
            throw new InvalidRequestException("A box can be listed only once");

        // The work order row stays locked for the whole operation, so a concurrent delete cannot leave new packing units under it
        return await _context.WithParentLockAsync<WorkOrder, PackingUnitDto>(workOrderId, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.Product)
                    .ThenInclude(p => p.Customer)
                .FirstAsync(w => w.Id == workOrderId, cancellationToken);

            var boxes = await _context.PackingUnits
                .Where(p => boxIds.Contains(p.Id) && p.WorkOrderId == workOrderId && p.Type == PackingUnitType.Box && p.ParentId == null)
                .ToListAsync(cancellationToken);

            if (boxes.Count != boxIds.Count)
            {
                // An id that is no box of this work order is a bad reference (400); a box that already sits on a pallet
                // conflicts with its current state (409)
                var existing = await _context.PackingUnits.CountAsync(p => boxIds.Contains(p.Id) && p.WorkOrderId == workOrderId && p.Type == PackingUnitType.Box, cancellationToken);
                if (existing != boxIds.Count)
                    throw new InvalidRequestException("Some boxes do not exist in this work order");

                throw new ConflictException("Some boxes are not available");
            }

            var companyPrefix = GetCompanyPrefix(workOrder.Product.Customer.GLN);
            var ssccGenerator = new SSCCGenerator(companyPrefix, await ReserveSerialReferencesAsync(companyPrefix, 1, cancellationToken));

            var pallet = new PackingUnit
            {
                Id = Guid.NewGuid(),
                WorkOrderId = workOrderId,
                Type = PackingUnitType.Pallet,
                SSCC = ssccGenerator.GenerateSSCC()
            };

            foreach (var box in boxes)
            {
                box.ParentId = pallet.Id;
            }

            _context.PackingUnits.Add(pallet);
            await _context.SaveChangesAsync(cancellationToken);

            return new PackingUnitDto
            {
                Id = pallet.Id,
                Type = pallet.Type,
                SSCC = pallet.SSCC,
                ItemCount = boxes.Count
            };
        }, onParentMissing: () => throw new NotFoundException("Work order not found"), cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Loads one box or pallet with its children (pallet) or serial numbers (box).
    /// Returns null when the packing unit does not exist, is deleted or belongs to a deleted work order.
    /// </summary>
    public async Task<PackingUnitDetailDto?> GetPackingUnitAsync(Guid packingUnitId, CancellationToken cancellationToken = default)
    {
        var unit = await _context.PackingUnits
            .Include(p => p.WorkOrder)
            .FirstOrDefaultAsync(p => p.Id == packingUnitId, cancellationToken);

        if (unit == null)
            return null;

        var children = new List<PackingUnitDto>();
        var serials = new List<SerialNumberDto>();
        if (unit.Type == PackingUnitType.Pallet)
        {
            var boxes = await _context.PackingUnits
                .Where(p => p.ParentId == unit.Id)
                .OrderBy(p => p.SSCC)
                .ToListAsync(cancellationToken);
            var boxIds = boxes.Select(b => b.Id).ToList();
            var serialsPerBox = await _context.SerialNumbers
                .Where(s => s.PackingUnitId != null && boxIds.Contains(s.PackingUnitId.Value))
                .GroupBy(s => s.PackingUnitId!.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

            children = boxes.Select(b => new PackingUnitDto
            {
                Id = b.Id,
                Type = b.Type,
                SSCC = b.SSCC,
                ParentId = b.ParentId,
                ItemCount = serialsPerBox.GetValueOrDefault(b.Id)
            }).ToList();
        }
        else
        {
            serials = await _context.SerialNumbers
                .Where(s => s.PackingUnitId == unit.Id)
                .OrderBy(s => s.Serial)
                .Select(s => new SerialNumberDto
                {
                    Id = s.Id,
                    Serial = s.Serial,
                    Status = s.Status,
                    GS1Barcode = s.GS1Barcode,
                    PackingUnitId = s.PackingUnitId
                })
                .ToListAsync(cancellationToken);
        }

        return new PackingUnitDetailDto
        {
            Id = unit.Id,
            Type = unit.Type,
            SSCC = unit.SSCC,
            ParentId = unit.ParentId,
            WorkOrderId = unit.WorkOrderId,
            ItemCount = unit.Type == PackingUnitType.Pallet ? children.Count : serials.Count,
            Children = children,
            SerialNumbers = serials
        };
    }

    /// <summary>
    /// Builds the GS1-128 barcode (AI (00) + SSCC, no human-readable text) of a box or pallet as SVG.
    /// Returns null when the packing unit does not exist, is deleted or belongs to a deleted work order.
    /// </summary>
    public async Task<string?> GetBarcodeSvgAsync(Guid packingUnitId, int moduleWidth = GS1128BarcodeGenerator.DefaultModuleWidth, CancellationToken cancellationToken = default)
    {
        var unit = await _context.PackingUnits
            .Include(p => p.WorkOrder)
            .FirstOrDefaultAsync(p => p.Id == packingUnitId, cancellationToken);

        return unit == null ? null : _barcodeGenerator.GenerateSsccSvg(unit.SSCC, moduleWidth);
    }

    /// <summary>
    /// Builds the ZPL II logistic label (GS1-128 barcode of the SSCC plus company, product, contents, lot and expiry)
    /// of a box or pallet. Returns null when the packing unit does not exist.
    /// </summary>
    public async Task<string?> GetLabelZplAsync(Guid packingUnitId, CancellationToken cancellationToken = default)
    {
        var unit = await _context.PackingUnits
            .Include(p => p.WorkOrder)
                .ThenInclude(w => w.Product)
                    .ThenInclude(pr => pr.Customer)
            .FirstOrDefaultAsync(p => p.Id == packingUnitId, cancellationToken);

        if (unit == null)
            return null;

        var contentCount = unit.Type == PackingUnitType.Pallet
            ? await _context.PackingUnits.CountAsync(p => p.ParentId == unit.Id, cancellationToken)
            : await _context.SerialNumbers.CountAsync(s => s.PackingUnitId == unit.Id, cancellationToken);

        return ZplSsccLabelGenerator.Generate(
            unit.SSCC,
            unit.Type,
            contentCount,
            unit.WorkOrder.Product.Customer.CompanyName,
            unit.WorkOrder.Product.Name,
            unit.WorkOrder.LotNumber,
            unit.WorkOrder.ExpiryDate);
    }

    /// <summary>
    /// Company prefix used in SSCCs: the first 7 digits of the customer's GLN
    /// </summary>
    private static string GetCompanyPrefix(string gln)
    {
        if (string.IsNullOrEmpty(gln) || gln.Length < 7 || !gln[..7].All(char.IsAsciiDigit))
            throw new ConflictException("Customer GLN must start with at least 7 digits to derive an SSCC company prefix");

        return gln[..7];
    }

    /// <summary>
    /// Reserves <paramref name="count"/> consecutive SSCC serial references for the company prefix and returns the first.
    /// SSCC layout: extension digit (1) + company prefix (7) + serial reference (9) + check digit (1).
    /// <para>
    /// The reference counter of the prefix (<see cref="SsccCounter"/>) is advanced by one atomic UPDATE. The UPDATE takes
    /// an exclusive row lock that the database holds until the caller's transaction ends, so concurrent requests for the
    /// same prefix (also for different work orders, which the work order lock does not serialize) queue up behind it and
    /// each gets its own block. A reserved block is never handed out again; references of a request that is rolled back
    /// are given back with it, and gaps are harmless. Soft-deleted packing units keep their references.
    /// </para>
    /// Must run inside the caller's transaction (all callers hold the work order lock, which provides one).
    /// </summary>
    /// <exception cref="ConflictException">The serial reference space of the prefix cannot hold <paramref name="count"/> more references.</exception>
    private async Task<int> ReserveSerialReferencesAsync(string companyPrefix, int count, CancellationToken cancellationToken)
    {
        if (_context.Database.CurrentTransaction == null)
            throw new InvalidOperationException("SSCC references must be reserved inside the transaction that stores them");

        const long firstBeyondCapacity = SSCCGenerator.MaxSerialReference + 1L;
        while (true)
        {
            // The capacity check is part of the UPDATE, so no block can ever run past the last reference
            var reserved = await _context.SsccCounters
                .Where(c => c.CompanyPrefix == companyPrefix && c.NextReference + count <= firstBeyondCapacity)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.NextReference, c => c.NextReference + count), cancellationToken);

            if (reserved == 1)
            {
                // Our UPDATE holds the row lock, so nobody can move the counter between it and this read
                var next = await _context.SsccCounters
                    .Where(c => c.CompanyPrefix == companyPrefix)
                    .Select(c => c.NextReference)
                    .SingleAsync(cancellationToken);
                return (int)(next - count);
            }

            var current = await _context.SsccCounters
                .Where(c => c.CompanyPrefix == companyPrefix)
                .Select(c => (long?)c.NextReference)
                .SingleOrDefaultAsync(cancellationToken);

            if (current == null)
            {
                await CreateCounterAsync(companyPrefix, cancellationToken);
                continue;
            }

            if (current.Value + count > firstBeyondCapacity)
                throw new ConflictException(
                    $"The SSCC serial references of company prefix {companyPrefix} are exhausted: " +
                    $"{count} needed, {firstBeyondCapacity - current.Value} left");
            // else: another request advanced the counter between our UPDATE and the read; try the UPDATE again
        }
    }

    /// <summary>
    /// First use of a prefix: starts its counter just above the highest SSCC already stored (soft-deleted ones included,
    /// an issued SSCC is never reissued). The migration seeds the counters of existing databases the same way; this
    /// covers prefixes that have never been used. If a concurrent request creates the row first, the primary key
    /// rejects this insert and the caller simply reserves from that row.
    /// </summary>
    private async Task CreateCounterAsync(string companyPrefix, CancellationToken cancellationToken)
    {
        var ssccStart = "0" + companyPrefix; // extension digit "0" is what SSCCGenerator uses
        var highest = await _context.PackingUnits
            .IgnoreQueryFilters()
            .Where(p => p.SSCC.StartsWith(ssccStart))
            .MaxAsync(p => p.SSCC, cancellationToken);
        var first = highest == null ? 1L : long.Parse(highest.Substring(ssccStart.Length, 9)) + 1;

        try
        {
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO SsccCounters (CompanyPrefix, NextReference) VALUES ({companyPrefix}, {first})", cancellationToken);
        }
        catch (Exception ex) when (_context.IsUniqueViolation<SsccCounter>(ex, nameof(SsccCounter.CompanyPrefix)))
        {
            // Lost to a concurrent creator of the same row; its value is the one that counts
        }
    }
}
