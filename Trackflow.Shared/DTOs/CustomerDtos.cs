namespace Trackflow.Shared.DTOs;

public sealed record CustomerDto
{
    public Guid Id { get; init; }
    public string CompanyName { get; init; } = string.Empty;
    public string GLN { get; init; } = string.Empty;
    public string? Description { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record CreateCustomerDto
{
    public string CompanyName { get; init; } = string.Empty;
    public string GLN { get; init; } = string.Empty;
    public string? Description { get; init; }
}

public sealed record UpdateCustomerDto
{
    public string CompanyName { get; init; } = string.Empty;
    public string GLN { get; init; } = string.Empty;
    public string? Description { get; init; }
}
