using Microsoft.EntityFrameworkCore;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

public class AggregationService
{
    private readonly AppDbContext _context;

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
    public async Task<AggregationResultDto> AggregateWorkOrderAsync(Guid workOrderId)
    {
        // The work order row stays locked for the whole operation, so a concurrent delete cannot leave new packing units under it
        return await _context.WithParentLockAsync<WorkOrder, AggregationResultDto>(workOrderId, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.Product)
                    .ThenInclude(p => p.Customer)
                .Include(w => w.SerialNumbers)
                .Include(w => w.PackingUnits)
                .FirstAsync(w => w.Id == workOrderId);

            // Validate everything before touching existing data, so a rejected call destroys nothing
            var companyPrefix = GetCompanyPrefix(workOrder.Product.Customer.GLN);

            // Take only serials in "Verified" status (workflow: Generated -> Printed -> Verified -> Aggregated)
            var availableSerials = workOrder.SerialNumbers
                .Where(s => s.Status == SerialNumberStatus.Verified)
                .OrderBy(s => s.Serial)
                .ToList();

            if (availableSerials.Count == 0)
                throw new ArgumentException("No verified serial numbers found for aggregation. Print and verify the serials first.");

            // Clear the existing aggregation (reset aggregated serials)
            foreach (var serial in workOrder.SerialNumbers.Where(s => s.Status == SerialNumberStatus.Aggregated))
            {
                serial.PackingUnitId = null;
                serial.Status = SerialNumberStatus.Generated; // Revert from Aggregated to Generated (the workflow starts over)
            }
            foreach (var unit in workOrder.PackingUnits)
                unit.MarkDeleted();
            await _context.SaveChangesAsync();

            var ssccGenerator = new SSCCGenerator(companyPrefix, await NextSerialReferenceAsync(companyPrefix));

            var boxes = new List<PackingUnit>();
            var pallets = new List<PackingUnit>();

            // Create the boxes
            var boxCount = (int)Math.Ceiling((double)availableSerials.Count / workOrder.BoxCapacity);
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
            var palletCount = (int)Math.Ceiling((double)boxes.Count / workOrder.PalletCapacity);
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

            await _context.SaveChangesAsync();

            return new AggregationResultDto
            {
                WorkOrderId = workOrderId,
                TotalSerials = availableSerials.Count,
                TotalBoxes = boxes.Count,
                TotalPallets = pallets.Count,
                BoxCapacity = workOrder.BoxCapacity,
                PalletCapacity = workOrder.PalletCapacity
            };
        }, onParentMissing: () => throw new ArgumentException("Work order not found"));
    }

    /// <summary>
    /// Adds the given serial numbers to a box (only those in Verified status)
    /// </summary>
    public async Task<PackingUnitDto> CreateBoxAsync(Guid workOrderId, List<Guid> serialNumberIds)
    {
        // The work order row stays locked for the whole operation, so a concurrent delete cannot leave new packing units under it
        return await _context.WithParentLockAsync<WorkOrder, PackingUnitDto>(workOrderId, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.Product)
                    .ThenInclude(p => p.Customer)
                .FirstAsync(w => w.Id == workOrderId);

            // Take only serials that are Verified and not yet aggregated
            var serials = await _context.SerialNumbers
                .Where(s => serialNumberIds.Contains(s.Id) &&
                           s.WorkOrderId == workOrderId &&
                           s.PackingUnitId == null &&
                           s.Status == SerialNumberStatus.Verified)
                .ToListAsync();

            if (serials.Count != serialNumberIds.Count)
                throw new ArgumentException("Some serial numbers are not eligible. Only verified (Verified) and not yet aggregated serials can be selected.");

            var companyPrefix = GetCompanyPrefix(workOrder.Product.Customer.GLN);
            var ssccGenerator = new SSCCGenerator(companyPrefix, await NextSerialReferenceAsync(companyPrefix));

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
            await _context.SaveChangesAsync();

            return new PackingUnitDto
            {
                Id = box.Id,
                Type = box.Type,
                SSCC = box.SSCC,
                ItemCount = serials.Count
            };
        }, onParentMissing: () => throw new ArgumentException("Work order not found"));
    }

    /// <summary>
    /// Adds the given boxes to a pallet
    /// </summary>
    public async Task<PackingUnitDto> CreatePalletAsync(Guid workOrderId, List<Guid> boxIds)
    {
        // The work order row stays locked for the whole operation, so a concurrent delete cannot leave new packing units under it
        return await _context.WithParentLockAsync<WorkOrder, PackingUnitDto>(workOrderId, async () =>
        {
            var workOrder = await _context.WorkOrders
                .Include(w => w.Product)
                    .ThenInclude(p => p.Customer)
                .FirstAsync(w => w.Id == workOrderId);

            var boxes = await _context.PackingUnits
                .Where(p => boxIds.Contains(p.Id) && p.WorkOrderId == workOrderId && p.Type == PackingUnitType.Box && p.ParentId == null)
                .ToListAsync();

            if (boxes.Count != boxIds.Count)
                throw new ArgumentException("Some boxes are not available");

            var companyPrefix = GetCompanyPrefix(workOrder.Product.Customer.GLN);
            var ssccGenerator = new SSCCGenerator(companyPrefix, await NextSerialReferenceAsync(companyPrefix));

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
            await _context.SaveChangesAsync();

            return new PackingUnitDto
            {
                Id = pallet.Id,
                Type = pallet.Type,
                SSCC = pallet.SSCC,
                ItemCount = boxes.Count
            };
        }, onParentMissing: () => throw new ArgumentException("Work order not found"));
    }

    /// <summary>
    /// Builds the ZPL II logistic label (GS1-128 barcode of the SSCC plus company, product, contents, lot and expiry)
    /// of a box or pallet. Returns null when the packing unit does not exist.
    /// </summary>
    public async Task<string?> GetLabelZplAsync(Guid packingUnitId)
    {
        var unit = await _context.PackingUnits
            .Include(p => p.WorkOrder)
                .ThenInclude(w => w.Product)
                    .ThenInclude(pr => pr.Customer)
            .FirstOrDefaultAsync(p => p.Id == packingUnitId);

        if (unit == null)
            return null;

        var contentCount = unit.Type == PackingUnitType.Pallet
            ? await _context.PackingUnits.CountAsync(p => p.ParentId == unit.Id)
            : await _context.SerialNumbers.CountAsync(s => s.PackingUnitId == unit.Id);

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
            throw new ArgumentException("Customer GLN must start with at least 7 digits to derive an SSCC company prefix");

        return gln[..7];
    }

    /// <summary>
    /// Next free SSCC serial reference for the company prefix, taken from the highest SSCC
    /// already stored (across all work orders) so generated SSCCs never collide with existing ones.
    /// SSCC layout: extension digit (1) + company prefix (7) + serial reference (9) + check digit (1).
    /// </summary>
    private async Task<int> NextSerialReferenceAsync(string companyPrefix)
    {
        var ssccStart = "0" + companyPrefix; // extension digit "0" is what SSCCGenerator uses
        // Soft-deleted packing units still count: an SSCC that was issued is never reissued
        var highest = await _context.PackingUnits
            .IgnoreQueryFilters()
            .Where(p => p.SSCC.StartsWith(ssccStart))
            .MaxAsync(p => p.SSCC);

        return highest == null ? 1 : int.Parse(highest.Substring(ssccStart.Length, 9)) + 1;
    }
}
