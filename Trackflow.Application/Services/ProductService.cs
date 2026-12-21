using Microsoft.EntityFrameworkCore;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;

namespace Trackflow.Application.Services;

public class ProductService
{
    private readonly AppDbContext _context;
    private readonly GS1Service _gs1Service;

    public ProductService(AppDbContext context, GS1Service gs1Service)
    {
        _context = context;
        _gs1Service = gs1Service;
    }

    public async Task<List<ProductDto>> GetAllAsync()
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
                CreatedAt = p.CreatedAt
            })
            .ToListAsync();
    }

    public async Task<ProductDto?> GetByIdAsync(Guid id)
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
                CreatedAt = p.CreatedAt
            })
            .FirstOrDefaultAsync();
    }

    public async Task<List<ProductDto>> GetByCustomerIdAsync(Guid customerId)
    {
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
                CreatedAt = p.CreatedAt
            })
            .ToListAsync();
    }

    public async Task<ProductDto> CreateAsync(CreateProductDto dto)
    {
        if (!_gs1Service.ValidateGTIN(dto.GTIN))
            throw new ArgumentException("GTIN is invalid: it must be 8 to 14 digits with a valid GS1 check digit");

        // The customer row stays locked until the product is saved, so a concurrent customer delete cannot slip in
        return await _context.WithParentLockAsync<Customer, ProductDto>(dto.CustomerId, async () =>
        {
            var customer = await _context.Customers.FirstAsync(e => e.Id == dto.CustomerId);

            // Store the 14-digit form so a GTIN-13 and its zero-padded GTIN-14 cannot both exist
            var gtin = dto.GTIN.PadLeft(14, '0');
            await EnsureGtinNotUsedAsync(gtin, excludeProductId: null);

            var product = new Product
            {
                Id = Guid.NewGuid(),
                CustomerId = dto.CustomerId,
                GTIN = gtin,
                Name = dto.Name
            };

            _context.Products.Add(product);
            await _context.SaveChangesAsync();

            return new ProductDto
            {
                Id = product.Id,
                CustomerId = product.CustomerId,
                CustomerName = customer.CompanyName,
                GTIN = product.GTIN,
                Name = product.Name,
                CreatedAt = product.CreatedAt
            };
        }, onParentMissing: () => throw new ArgumentException("Customer not found"));
    }

    public async Task<ProductDto?> UpdateAsync(Guid id, UpdateProductDto dto)
    {
        if (!_gs1Service.ValidateGTIN(dto.GTIN))
            throw new ArgumentException("GTIN is invalid: it must be 8 to 14 digits with a valid GS1 check digit");

        // Unknown product is answered first (404), before the target customer is looked at
        if (!await _context.Products.AnyAsync(e => e.Id == id))
            return null;

        // Moving a product under a customer counts as adding a child: lock the target customer
        return await _context.WithParentLockAsync<Customer, ProductDto?>(dto.CustomerId, async () =>
        {
            var product = await _context.Products.FirstOrDefaultAsync(e => e.Id == id);
            if (product == null)
                return null;

            var customer = await _context.Customers.FirstAsync(e => e.Id == dto.CustomerId);

            var gtin = dto.GTIN.PadLeft(14, '0');
            await EnsureGtinNotUsedAsync(gtin, excludeProductId: id);

            product.CustomerId = dto.CustomerId;
            product.GTIN = gtin;
            product.Name = dto.Name;

            await _context.SaveChangesAsync();

            return new ProductDto
            {
                Id = product.Id,
                CustomerId = product.CustomerId,
                CustomerName = customer.CompanyName,
                GTIN = product.GTIN,
                Name = product.Name,
                CreatedAt = product.CreatedAt
            };
        }, onParentMissing: () => throw new ArgumentException("Customer not found"));
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        // Work order creation locks the same product row, so none can appear between the check and the delete
        return await _context.WithParentLockAsync<Product, bool>(id, async () =>
        {
            var product = await _context.Products.FirstAsync(e => e.Id == id);

            if (await _context.WorkOrders.AnyAsync(w => w.ProductId == id))
                throw new ArgumentException("Product has work orders and cannot be deleted");

            product.MarkDeleted();
            await _context.SaveChangesAsync();
            return true;
        }, onParentMissing: () => false);
    }

    private async Task EnsureGtinNotUsedAsync(string gtin, Guid? excludeProductId)
    {
        var exists = await _context.Products.AnyAsync(p => p.GTIN == gtin && p.Id != excludeProductId);
        if (exists)
            throw new ArgumentException("A product with this GTIN already exists");
    }
}
