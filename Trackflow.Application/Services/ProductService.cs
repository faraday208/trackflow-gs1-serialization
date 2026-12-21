using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;

namespace Trackflow.Application.Services;

public class ProductService
{
    private const string DuplicateGtinMessage = "A product with this GTIN already exists";

    private readonly AppDbContext _context;
    private readonly GS1Service _gs1Service;

    public ProductService(AppDbContext context, GS1Service gs1Service)
    {
        _context = context;
        _gs1Service = gs1Service;
    }

    public async Task<List<ProductDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Products
            .Include(p => p.Customer)
            .OrderBy(p => p.Name)
            .Select(p => new ProductDto
            {
                Id = p.Id,
                CustomerId = p.CustomerId,
                CustomerName = p.Customer.CompanyName,
                GTIN = p.GTIN,
                Name = p.Name,
                CreatedAt = WireTime.ToUtc(p.CreatedAt)
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<ProductDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Products
            .Include(p => p.Customer)
            .Where(p => p.Id == id)
            .Select(p => new ProductDto
            {
                Id = p.Id,
                CustomerId = p.CustomerId,
                CustomerName = p.Customer.CompanyName,
                GTIN = p.GTIN,
                Name = p.Name,
                CreatedAt = WireTime.ToUtc(p.CreatedAt)
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<List<ProductDto>> GetByCustomerIdAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        // The customer is addressed by the route: an unknown (or soft-deleted) one is a 404, not an empty list
        if (!await _context.Customers.AnyAsync(c => c.Id == customerId, cancellationToken))
            throw new NotFoundException("Customer not found");

        return await _context.Products
            .Include(p => p.Customer)
            .Where(p => p.CustomerId == customerId)
            .OrderBy(p => p.Name)
            .Select(p => new ProductDto
            {
                Id = p.Id,
                CustomerId = p.CustomerId,
                CustomerName = p.Customer.CompanyName,
                GTIN = p.GTIN,
                Name = p.Name,
                CreatedAt = WireTime.ToUtc(p.CreatedAt)
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<ProductDto> CreateAsync(CreateProductDto dto, CancellationToken cancellationToken = default)
    {
        if (!_gs1Service.ValidateGTIN(dto.GTIN))
            throw new InvalidRequestException("GTIN is invalid: it must be 8 to 14 digits with a valid GS1 check digit");

        // The customer row stays locked until the product is saved, so a concurrent customer delete cannot slip in
        return await _context.WithParentLockAsync<Customer, ProductDto>(dto.CustomerId, async () =>
        {
            var customer = await _context.Customers.FirstAsync(e => e.Id == dto.CustomerId, cancellationToken);

            // Store the 14-digit form so a GTIN-13 and its zero-padded GTIN-14 cannot both exist
            var gtin = dto.GTIN.PadLeft(14, '0');
            await EnsureGtinNotUsedAsync(gtin, excludeProductId: null, cancellationToken);

            var product = new Product
            {
                Id = Guid.NewGuid(),
                CustomerId = dto.CustomerId,
                GTIN = gtin,
                Name = dto.Name
            };

            _context.Products.Add(product);
            await SaveAsync(cancellationToken);

            return new ProductDto
            {
                Id = product.Id,
                CustomerId = product.CustomerId,
                CustomerName = customer.CompanyName,
                GTIN = product.GTIN,
                Name = product.Name,
                CreatedAt = WireTime.ToUtc(product.CreatedAt)
            };
        }, onParentMissing: () => throw new InvalidRequestException("Customer not found"), cancellationToken: cancellationToken);
    }

    public async Task<ProductDto?> UpdateAsync(Guid id, UpdateProductDto dto, CancellationToken cancellationToken = default)
    {
        if (!_gs1Service.ValidateGTIN(dto.GTIN))
            throw new InvalidRequestException("GTIN is invalid: it must be 8 to 14 digits with a valid GS1 check digit");

        // Unknown product is answered first (404), before the target customer is looked at
        if (!await _context.Products.AnyAsync(e => e.Id == id, cancellationToken))
            return null;

        // Moving a product under a customer counts as adding a child: lock the target customer.
        // Lock order: customer first, then product. No other operation holds two parent locks, so the locks themselves
        // cannot form a cycle. Work order creation reads the customer row while holding the product lock, so under
        // locking read committed the two can still deadlock; the bounded retry of WithParentLockAsync covers that.
        return await _context.WithParentLockAsync<Customer, ProductDto?>(dto.CustomerId, () =>
            // Work order creation locks the same product row, so none can appear between the GTIN check and the write
            _context.WithParentLockAsync<Product, ProductDto?>(id, async () =>
            {
                var product = await _context.Products.FirstAsync(e => e.Id == id, cancellationToken);
                var customer = await _context.Customers.FirstAsync(e => e.Id == dto.CustomerId, cancellationToken);

                var gtin = dto.GTIN.PadLeft(14, '0');
                if (gtin != product.GTIN)
                {
                    await EnsureGtinNotUsedAsync(gtin, excludeProductId: id, cancellationToken);

                    // Serials (and their stored barcodes) were issued under the old GTIN and stay reserved for it,
                    // also those of deleted work orders, so the GTIN is fixed once any work order has existed
                    if (await _context.WorkOrders.IgnoreQueryFilters().AnyAsync(w => w.ProductId == id, cancellationToken))
                        throw new ConflictException("The GTIN of a product that has had work orders cannot be changed");
                }

                product.CustomerId = dto.CustomerId;
                product.GTIN = gtin;
                product.Name = dto.Name;

                await SaveAsync(cancellationToken);

                return new ProductDto
                {
                    Id = product.Id,
                    CustomerId = product.CustomerId,
                    CustomerName = customer.CompanyName,
                    GTIN = product.GTIN,
                    Name = product.Name,
                    CreatedAt = WireTime.ToUtc(product.CreatedAt)
                };
            }, onParentMissing: () => null, cancellationToken: cancellationToken),
            onParentMissing: () => throw new InvalidRequestException("Customer not found"), cancellationToken: cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Work order creation locks the same product row, so none can appear between the check and the delete
        return await _context.WithParentLockAsync<Product, bool>(id, async () =>
        {
            var product = await _context.Products.FirstAsync(e => e.Id == id, cancellationToken);

            if (await _context.WorkOrders.AnyAsync(w => w.ProductId == id, cancellationToken))
                throw new ConflictException("Product has work orders and cannot be deleted");

            product.MarkDeleted();
            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }, onParentMissing: () => false, cancellationToken: cancellationToken);
    }

    private async Task EnsureGtinNotUsedAsync(string gtin, Guid? excludeProductId, CancellationToken cancellationToken)
    {
        var exists = await _context.Products.AnyAsync(p => p.GTIN == gtin && p.Id != excludeProductId, cancellationToken);
        if (exists)
            throw new ConflictException(DuplicateGtinMessage);
    }

    /// <summary>
    /// The GTIN check above can be stale when two requests carry the same GTIN (under different customers they hold
    /// different customer locks); the unique index then rejects the later write, which is answered like the sequential
    /// duplicate (409) instead of failing with 500. The exception leaves the parent-lock transaction, which rolls back.
    /// </summary>
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (_context.IsUniqueViolation<Product>(ex, nameof(Product.GTIN)))
        {
            throw new ConflictException(DuplicateGtinMessage, ex);
        }
    }
}
