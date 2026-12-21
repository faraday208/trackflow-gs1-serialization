using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;

namespace Trackflow.Application.Services;

public class CustomerService
{
    private const string DuplicateGlnMessage = "A customer with this GLN already exists";

    private readonly AppDbContext _context;
    private readonly GS1Service _gs1Service;

    public CustomerService(AppDbContext context, GS1Service gs1Service)
    {
        _context = context;
        _gs1Service = gs1Service;
    }

    public async Task<List<CustomerDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Customers
            .OrderBy(c => c.CompanyName)
            .Select(c => new CustomerDto
            {
                Id = c.Id,
                CompanyName = c.CompanyName,
                GLN = c.GLN,
                Description = c.Description,
                CreatedAt = WireTime.ToUtc(c.CreatedAt)
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<CustomerDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Customers
            .Where(c => c.Id == id)
            .Select(c => new CustomerDto
            {
                Id = c.Id,
                CompanyName = c.CompanyName,
                GLN = c.GLN,
                Description = c.Description,
                CreatedAt = WireTime.ToUtc(c.CreatedAt)
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<CustomerDto> CreateAsync(CreateCustomerDto dto, CancellationToken cancellationToken = default)
    {
        await ValidateGlnAsync(dto.GLN, excludeCustomerId: null, cancellationToken);

        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            CompanyName = dto.CompanyName,
            GLN = dto.GLN,
            Description = dto.Description
        };

        _context.Customers.Add(customer);
        await SaveAsync(cancellationToken);

        return new CustomerDto
        {
            Id = customer.Id,
            CompanyName = customer.CompanyName,
            GLN = customer.GLN,
            Description = customer.Description,
            CreatedAt = WireTime.ToUtc(customer.CreatedAt)
        };
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Product creation and moves lock the same customer row, so no product can appear between the check and the delete
        return await _context.WithParentLockAsync<Customer, bool>(id, async () =>
        {
            var customer = await _context.Customers.FirstAsync(e => e.Id == id, cancellationToken);

            if (await _context.Products.AnyAsync(p => p.CustomerId == id, cancellationToken))
                throw new ConflictException("Customer has products and cannot be deleted");

            customer.MarkDeleted();
            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }, onParentMissing: () => false, cancellationToken: cancellationToken);
    }

    public async Task<CustomerDto?> UpdateAsync(Guid id, UpdateCustomerDto dto, CancellationToken cancellationToken = default)
    {
        var customer = await _context.Customers.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (customer == null)
            return null;

        await ValidateGlnAsync(dto.GLN, excludeCustomerId: id, cancellationToken);

        customer.CompanyName = dto.CompanyName;
        customer.GLN = dto.GLN;
        customer.Description = dto.Description;

        await SaveAsync(cancellationToken);

        return new CustomerDto
        {
            Id = customer.Id,
            CompanyName = customer.CompanyName,
            GLN = customer.GLN,
            Description = customer.Description,
            CreatedAt = WireTime.ToUtc(customer.CreatedAt)
        };
    }

    private async Task ValidateGlnAsync(string gln, Guid? excludeCustomerId, CancellationToken cancellationToken)
    {
        if (!_gs1Service.ValidateGLN(gln))
            throw new InvalidRequestException("GLN is invalid: it must be 13 digits with a valid GS1 check digit");

        var exists = await _context.Customers.AnyAsync(c => c.GLN == gln && c.Id != excludeCustomerId, cancellationToken);
        if (exists)
            throw new ConflictException(DuplicateGlnMessage);
    }

    /// <summary>
    /// The GLN check above can be stale when two requests carry the same GLN; the unique index then rejects the
    /// later write, which is answered like the sequential duplicate (409) instead of failing with 500.
    /// </summary>
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (_context.IsUniqueViolation<Customer>(ex, nameof(Customer.GLN)))
        {
            throw new ConflictException(DuplicateGlnMessage, ex);
        }
    }
}
