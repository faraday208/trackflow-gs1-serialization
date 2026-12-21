using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Web.Model;

/// <summary>A code the visitor can try on the trace screen, with what kind of code it is.</summary>
public sealed record TraceExample(string Kind, string Code);

public static class TraceExamples
{
    /// <summary>One serial number, one box SSCC and one pallet SSCC of a work order: real codes, taken from its detail.</summary>
    public static IReadOnlyList<TraceExample> From(WorkOrderDetailDto detail)
    {
        var examples = new List<TraceExample>();
        var pallet = detail.PackingUnits.FirstOrDefault(u => u.Type == PackingUnitType.Pallet);
        var box = pallet?.Children.FirstOrDefault(c => c.Type == PackingUnitType.Box)
            ?? detail.PackingUnits.FirstOrDefault(u => u.Type == PackingUnitType.Box);
        var serial = (box is null ? null : detail.SerialNumbers.FirstOrDefault(s => s.PackingUnitId == box.Id))
            ?? detail.SerialNumbers.FirstOrDefault();

        if (serial is not null)
            examples.Add(new TraceExample("Serial number", serial.Serial));
        if (box is not null)
            examples.Add(new TraceExample("Box SSCC", box.SSCC));
        if (pallet is not null)
            examples.Add(new TraceExample("Pallet SSCC", pallet.SSCC));
        return examples;
    }
}
