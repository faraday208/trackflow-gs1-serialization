namespace Trackflow.Application.GS1;

public class SSCCGenerator
{
    /// <summary>Highest serial reference that fits the 9 digits an SSCC has after a 7-digit company prefix.</summary>
    public const int MaxSerialReference = 999_999_999;

    private readonly string _companyPrefix;
    private int _serialCounter;
    private readonly object _lock = new();

    /// <summary>
    /// SSCC Generator
    /// </summary>
    /// <param name="companyPrefix">Company prefix (7-10 digits)</param>
    /// <param name="startingSerial">Starting serial reference</param>
    public SSCCGenerator(string companyPrefix, int startingSerial = 1)
    {
        _companyPrefix = companyPrefix.PadLeft(7, '0');
        _serialCounter = startingSerial;
    }

    /// <summary>
    /// Generates a new SSCC
    /// Format: Extension Digit (1) + Company Prefix (7-10) + Serial Reference + Check Digit
    /// Total: 18 digits
    /// </summary>
    public string GenerateSSCC()
    {
        lock (_lock)
        {
            // Extension digit (0-9)
            var extensionDigit = "0";

            // Company prefix (7 digits)
            var prefix = _companyPrefix;

            // Serial reference - fills the remaining digits (9 digits)
            var serial = _serialCounter.ToString().PadLeft(9, '0');

            // SSCC without check digit (17 digits)
            var ssccWithoutCheck = $"{extensionDigit}{prefix}{serial}";

            // Calculate the check digit
            var checkDigit = CalculateCheckDigit(ssccWithoutCheck);

            _serialCounter++;

            return $"{ssccWithoutCheck}{checkDigit}";
        }
    }

    /// <summary>
    /// Generates an SSCC for the given serial reference
    /// </summary>
    public string GenerateSSCC(int serialNumber)
    {
        var extensionDigit = "0";
        var prefix = _companyPrefix;
        var serial = serialNumber.ToString().PadLeft(9, '0');
        var ssccWithoutCheck = $"{extensionDigit}{prefix}{serial}";
        var checkDigit = CalculateCheckDigit(ssccWithoutCheck);

        return $"{ssccWithoutCheck}{checkDigit}";
    }

    private static int CalculateCheckDigit(string number) => GS1CheckDigit.Calculate(number);

    /// <summary>
    /// Checks whether an SSCC is valid
    /// </summary>
    public static bool ValidateSSCC(string sscc)
    {
        if (string.IsNullOrWhiteSpace(sscc) || sscc.Length != 18)
            return false;

        return GS1CheckDigit.IsValid(sscc);
    }
}
