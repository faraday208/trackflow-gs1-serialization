namespace Trackflow.Shared.DTOs;

public class CustomerDto
{
    public Guid Id { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string GLN { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CreateCustomerDto
{
    public string CompanyName { get; set; } = string.Empty;
    public string GLN { get; set; } = string.Empty;
    public string? Description { get; set; }
}

public class UpdateCustomerDto
{
    public string CompanyName { get; set; } = string.Empty;
    public string GLN { get; set; } = string.Empty;
    public string? Description { get; set; }
}
