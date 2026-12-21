namespace Trackflow.Shared.DTOs;

public sealed record ProductDto
{
    public Guid Id { get; init; }
    public Guid CustomerId { get; init; }
    public string CustomerName { get; init; } = string.Empty;
    public string GTIN { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record CreateProductDto
{
    public required Guid CustomerId { get; init; }
    public required string GTIN { get; init; }
    public required string Name { get; init; }
}

public sealed record UpdateProductDto
{
    public required Guid CustomerId { get; init; }
    public required string GTIN { get; init; }
    public required string Name { get; init; }
}
