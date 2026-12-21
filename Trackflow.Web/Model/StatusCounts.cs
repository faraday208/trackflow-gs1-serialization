using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Web.Model;

/// <summary>How many serials of a work order are in each lifecycle status right now (generated, printed, verified, aggregated, rejected).</summary>
public sealed record StatusCounts(int Generated, int Printed, int Verified, int Aggregated, int Rejected)
{
    public int Total => Generated + Printed + Verified + Aggregated + Rejected;

    public static StatusCounts From(IEnumerable<SerialNumberDto> serials)
    {
        int generated = 0, printed = 0, verified = 0, aggregated = 0, rejected = 0;
        foreach (var serial in serials)
        {
            switch (serial.Status)
            {
                case SerialNumberStatus.Generated: generated++; break;
                case SerialNumberStatus.Printed: printed++; break;
                case SerialNumberStatus.Verified: verified++; break;
                case SerialNumberStatus.Aggregated: aggregated++; break;
                case SerialNumberStatus.Rejected: rejected++; break;
            }
        }
        return new StatusCounts(generated, printed, verified, aggregated, rejected);
    }

    public int For(SerialNumberStatus status) => status switch
    {
        SerialNumberStatus.Generated => Generated,
        SerialNumberStatus.Printed => Printed,
        SerialNumberStatus.Verified => Verified,
        SerialNumberStatus.Aggregated => Aggregated,
        SerialNumberStatus.Rejected => Rejected,
        _ => 0
    };
}
