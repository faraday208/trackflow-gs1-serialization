namespace Trackflow.API.Demo;

internal static class DemoText
{
    /// <summary>Shown at the top of the Swagger UI in demo mode. It never contains the key itself.</summary>
    public const string SwaggerDescription =
        "**Public demo of a GS1 serialization and aggregation simulation.** Printer, camera and PLC are simulated; " +
        "this is not a certified or production GS1 system. " +
        "The data is shared by all visitors and is **reset every day** (UTC), so do not enter anything you want to keep. " +
        "Requests are rate limited per client address.\n\n" +
        "Reading (GET) needs no key. To create, change or delete data click **Authorize** and enter the demo API key, " +
        "which is published in the README of the project repository on purpose. " +
        "Sample data is already loaded: three invented manufacturers with their products and about 40 work orders from the " +
        "last weeks (finished, on the line, not started). Open a finished one and try its DataMatrix, ZPL labels and " +
        "`GET /api/workorders/{id}/epcis`, or run a fresh work order yourself.";
}
