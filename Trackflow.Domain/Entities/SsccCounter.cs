namespace Trackflow.Domain.Entities;

/// <summary>
/// SSCC allocation state of one GS1 company prefix: the next serial reference that has not been issued yet.
/// References are reserved in blocks by a single atomic UPDATE (see AggregationService), so the counter only ever
/// moves forward and a reference is never issued twice, also after packing units were soft deleted.
/// Deliberately not a <see cref="BaseEntity"/>: it is bookkeeping, not business data, and must never be soft deleted
/// (a hidden or resettable counter would reissue SSCCs).
/// </summary>
public class SsccCounter
{
    /// <summary>First 7 digits of the customer's GLN.</summary>
    public string CompanyPrefix { get; set; } = string.Empty;

    /// <summary>Next unissued serial reference (1-based, at most one past the highest issuable reference).</summary>
    public long NextReference { get; set; }
}
