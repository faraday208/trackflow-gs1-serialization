namespace Trackflow.API.Demo;

/// <summary>How far an order got on the line when the demo data was created.</summary>
internal enum DemoScenario
{
    /// <summary>Printed, verified (rejected units retried by hand), all aggregated into boxes and pallets.</summary>
    Completed,
    /// <summary>Like <see cref="Completed"/>, but some units stayed rejected and were left out of the boxes.</summary>
    CompletedWithRejects,
    /// <summary>Printed and verified, not packed yet; some units may be rejected and waiting.</summary>
    Verified,
    /// <summary>Verified; part of it is packed into boxes (some on pallets) and the rest is still loose.</summary>
    PartlyPacked,
    /// <summary>Printed (all or part of it), the camera has not checked anything yet.</summary>
    Printed,
    /// <summary>Serial numbers generated, nothing printed.</summary>
    Created,
    /// <summary>Cancelled before anything was printed.</summary>
    Cancelled
}

internal sealed record DemoMaker(string Name, string CompanyPrefix, string Description, long FirstSsccReference, DemoProduct[] Products);

/// <summary>A product of a manufacturer; the GTIN-14 is "0" + company prefix + item reference + check digit. Serial numbers are allocated upwards from <see cref="FirstSerial"/>.</summary>
internal sealed record DemoProduct(string Name, string ItemReference, int FirstSerial);

/// <summary>
/// One work order of the plan. <see cref="Hour"/> and <see cref="Minute"/> pin the time of day (otherwise a
/// shift time is drawn); <see cref="Fraction"/> is the share that is printed (Printed) or packed (PartlyPacked);
/// <see cref="Rejects"/> is the number of units that are rejected and stay so.
/// </summary>
internal sealed record DemoOrder(
    int Maker, int Product, int Quantity, int BoxCapacity, int PalletCapacity, DemoScenario Scenario, int DaysAgo,
    int Rejects = 0, double Fraction = 1, int Hour = -1, int Minute = 0)
{
    /// <summary>Set when the plan is built: the lot number, in the numbering scheme of the manufacturer.</summary>
    public string Lot { get; init; } = "";
}

/// <summary>
/// The fixed content of the demo data: three invented manufacturers, 14 products and the work orders of the last five weeks.
///
/// Company prefixes. The SSCC code derives its company prefix from the first 7 digits of the GLN, so all three are 7 digits.
/// They come from ranges that are not issued to ordinary companies, so none of these numbers can identify a real one:
/// 0614141 is the example prefix the GS1 General Specifications use in their own examples; 9501101 and 9521234 lie in the
/// 950 and 952 ranges, which GS1 reserves for GS1 Global Office rather than for member companies (9501101 also appears in
/// GS1 documentation examples). This was not checked against a GS1 registry (none is reachable from this project), so
/// the claim is "documented example or reserved range", not "verified unassigned". The company names are invented.
/// </summary>
internal static class DemoPlan
{
    public static readonly DemoMaker[] Makers =
    [
        new("Norlavia Pharma Ltd.", "0614141", "Sample data of the public demo. Not a real company. Oral solid dosage forms.", 100_200,
        [
            new("Paracetamol 500 mg, 20 tablets", "12345", 1),
            new("Ibuprofen 400 mg, 30 film-coated tablets", "12360", 1),
            new("Amoxicillin 500 mg, 16 capsules", "12375", 1001),
            new("Metformin hydrochloride 850 mg, 60 tablets", "12390", 5001),
            new("Omeprazole 20 mg, 28 gastro-resistant capsules", "12405", 20001)
        ]),
        new("Tervane Medical Devices Ltd.", "9501101", "Sample data of the public demo. Not a real company. Single-use medical devices.", 51_700,
        [
            new("Sterile gauze swabs 10 x 10 cm, 100 pieces", "20010", 1001),
            new("Single-use syringe 5 ml with needle, 100 pieces", "20020", 20001),
            new("Nitrile examination gloves, size M, 100 pieces", "20030", 10001),
            new("Adhesive wound dressing 6 x 10 cm, 50 pieces", "20040", 3001)
        ]),
        new("Calderwick Laboratories S.A.", "9521234", "Sample data of the public demo. Not a real company. Injectables, inhalers and topicals.", 270_400,
        [
            new("Sodium chloride 0.9% solution for injection, 10 ml, 10 ampoules", "30110", 7001),
            new("Salbutamol 100 micrograms per dose inhaler, 200 doses", "30120", 1001),
            new("Hydrocortisone 1% cream, 30 g tube", "30130", 5001),
            new("Lidocaine 2% solution for injection, 5 ml, 10 vials", "30140", 2001),
            new("Chloramphenicol 0.5% eye drops, 10 ml", "30150", 8001)
        ])
    ];

    private const int N = 0, T = 1, C = 2; // makers

    /// <summary>
    /// The orders in no particular order; <see cref="Orders"/> sorts them by age and numbers the lots. Two of them are the
    /// featured pair the panel opens with: a small completed order (N, product 0, yesterday morning) and a fresh one.
    /// </summary>
    private static readonly DemoOrder[] Raw =
    [
        // Finished, oldest first
        new(N, 1, 240, 24, 5, DemoScenario.Completed, 34),
        new(C, 0, 150, 10, 5, DemoScenario.Completed, 33),
        new(T, 2, 600, 20, 10, DemoScenario.Completed, 32),
        new(N, 3, 180, 12, 5, DemoScenario.Completed, 31),
        new(T, 0, 200, 20, 5, DemoScenario.Completed, 29),
        new(N, 2, 96, 16, 3, DemoScenario.Completed, 28),
        new(C, 1, 72, 12, 3, DemoScenario.Completed, 27),
        new(N, 4, 120, 12, 5, DemoScenario.CompletedWithRejects, 27, Rejects: 2),
        new(T, 1, 250, 25, 5, DemoScenario.Completed, 26),
        new(C, 3, 60, 10, 3, DemoScenario.Completed, 25),
        new(N, 1, 300, 30, 5, DemoScenario.Completed, 24),
        new(T, 3, 150, 15, 5, DemoScenario.Completed, 23),
        new(N, 3, 240, 24, 5, DemoScenario.Completed, 21),
        new(C, 0, 120, 10, 6, DemoScenario.Completed, 20),
        new(T, 2, 300, 20, 5, DemoScenario.Completed, 19),
        new(C, 2, 80, 20, 4, DemoScenario.Completed, 18),
        new(N, 2, 160, 16, 5, DemoScenario.Completed, 17),
        new(T, 0, 100, 20, 5, DemoScenario.CompletedWithRejects, 16, Rejects: 1),
        new(N, 4, 180, 12, 5, DemoScenario.Completed, 14),
        new(T, 1, 150, 25, 3, DemoScenario.Completed, 13),
        new(N, 1, 240, 24, 5, DemoScenario.Completed, 11),
        new(C, 4, 100, 10, 5, DemoScenario.Completed, 10),
        new(T, 3, 225, 15, 5, DemoScenario.Completed, 9),
        new(N, 3, 120, 24, 5, DemoScenario.Completed, 8),
        new(C, 0, 180, 10, 9, DemoScenario.CompletedWithRejects, 7, Rejects: 3),
        new(T, 2, 200, 20, 5, DemoScenario.Completed, 6),
        new(N, 2, 64, 16, 2, DemoScenario.Completed, 5),
        new(T, 0, 300, 20, 5, DemoScenario.Completed, 4),
        new(N, 1, 120, 24, 5, DemoScenario.Completed, 3),

        // On the line now
        new(T, 1, 200, 25, 4, DemoScenario.Verified, 2, Rejects: 2),
        new(N, 4, 144, 12, 4, DemoScenario.PartlyPacked, 2, Fraction: 0.6),
        new(C, 3, 100, 10, 5, DemoScenario.Printed, 2, Fraction: 0.65),
        new(T, 2, 400, 20, 5, DemoScenario.PartlyPacked, 1, Fraction: 0.7, Hour: 13),
        new(N, 3, 96, 24, 4, DemoScenario.Verified, 1, Hour: 14),
        new(C, 0, 100, 10, 5, DemoScenario.Printed, 1, Hour: 15),

        // Not started
        new(N, 1, 120, 24, 5, DemoScenario.Created, 1, Hour: 16, Minute: 20),
        new(C, 4, 60, 10, 3, DemoScenario.Created, 1, Hour: 16, Minute: 45),
        new(T, 3, 150, 15, 5, DemoScenario.Created, 1, Hour: 17, Minute: 10),

        // Cancelled before printing
        new(C, 3, 40, 10, 4, DemoScenario.Cancelled, 14),

        // The featured pair: small, tidy, stable. Serial numbers 1-25 and 101-120 of the first product.
        new(N, 0, FeaturedQuantity, 10, 2, DemoScenario.Completed, 1, Hour: 9, Minute: 40),
        new(N, 0, FreshQuantity, 5, 2, DemoScenario.Created, 1, Hour: 9, Minute: 55)
    ];

    public const int FeaturedQuantity = 25;
    public const int FreshQuantity = 20;

    /// <summary>Serial start of the fresh order of the featured product (the featured one starts at the product's first serial, 1).</summary>
    public const int FreshSerialStart = 101;

    /// <summary>The orders from the oldest to the newest, with their lot numbers.</summary>
    public static IReadOnlyList<DemoOrder> Orders { get; } = Number(Raw);

    public static DemoOrder Featured { get; } = Orders.Single(o => o.Maker == N && o.Product == 0 && o.Scenario == DemoScenario.Completed);
    public static DemoOrder Fresh { get; } = Orders.Single(o => o.Maker == N && o.Product == 0 && o.Scenario == DemoScenario.Created);

    // One scheme per manufacturer, all inside the GS1 AI (10) character set and 20 characters; the number rises with time
    private static IReadOnlyList<DemoOrder> Number(DemoOrder[] orders)
    {
        var sorted = orders
            .Select((order, index) => (order, index))
            .OrderByDescending(x => x.order.DaysAgo)
            .ThenBy(x => x.order.Hour < 0 ? 0 : x.order.Hour)
            .ThenBy(x => x.order.Minute)
            .ThenBy(x => x.index)
            .Select(x => x.order)
            .ToList();

        var sequence = new int[Makers.Length];
        for (var i = 0; i < sorted.Count; i++)
        {
            var order = sorted[i];
            var n = sequence[order.Maker]++;
            var lot = order.Maker switch
            {
                N => $"NP{40_100 + n * 3 + n % 2}",                    // NP40100, NP40104, NP40106 ...
                T => $"TV{1_180 + n * 3 + n % 2}-0{1 + n % 3}",          // TV1180-01, TV1184-02 ...
                _ => $"CL{410 + n * 4 + n % 3}{(char)('A' + n % 2)}"     // CL410A, CL415B ...
            };
            sorted[i] = order with { Lot = lot };
        }
        return sorted;
    }
}
