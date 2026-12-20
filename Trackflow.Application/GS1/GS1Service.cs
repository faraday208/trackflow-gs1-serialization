namespace Trackflow.Application.GS1;

public class GS1Service
{
    /// <summary>
    /// Builds a human-readable GS1 element string with Application Identifiers (AIs).
    /// Format: (01){GTIN}(21){Serial}(17){ExpiryDate YYMMDD}(10){Lot}
    /// This is the textual representation only; no physical GS1-128 barcode is rendered.
    /// </summary>
    public string GenerateGS1Barcode(string gtin, string serialNumber, DateTime expiryDate, string lotNumber)
    {
        var gtinPadded = PadGtin(gtin);

        // Serial Number (21) - variable length
        var serial = serialNumber;

        var expiry = FormatExpiry(expiryDate);

        // Lot Number (10) - variable length
        var lot = lotNumber;

        return $"(01){gtinPadded}(21){serial}(17){expiry}(10){lot}";
    }

    /// <summary>
    /// Builds the data to be encoded in a GS1 DataMatrix: element strings without parentheses,
    /// in the same order as <see cref="GenerateGS1Barcode"/> ((01) (21) (17) (10)).
    /// The variable-length serial (21) is followed by a GS separator (ASCII 29) because another element follows;
    /// (01) and (17) are fixed length and (10) is last, so no separator is added after them.
    /// The leading FNC1 that marks the symbol as GS1 is not part of this string; the symbol encoder adds it.
    /// </summary>
    /// <exception cref="ArgumentException">GTIN is not 1-14 digits, or serial/lot is not 1-20 characters of the GS1 character set</exception>
    public string GenerateDataMatrixData(string gtin, string serialNumber, DateTime expiryDate, string lotNumber)
    {
        if (string.IsNullOrEmpty(gtin) || gtin.Length > 14 || !gtin.All(char.IsAsciiDigit))
            throw new ArgumentException("GTIN must be 1-14 digits.", nameof(gtin));
        ValidateAiValue(serialNumber, nameof(serialNumber));
        ValidateAiValue(lotNumber, nameof(lotNumber));

        return $"01{PadGtin(gtin)}21{serialNumber}{GroupSeparator}17{FormatExpiry(expiryDate)}10{lotNumber}";
    }

    /// <summary>GS1 group separator (ASCII 29) that terminates a variable-length element string when another follows.</summary>
    public const char GroupSeparator = '\u001D';

    // GS1 General Specifications, character set 82 (printable ASCII subset, no space)
    private const string Cset82 =
        "!\"%&'()*+,-./0123456789:;<=>?ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz";

    internal static bool IsCharacterSet82(char c) => Cset82.Contains(c);

    private static void ValidateAiValue(string? value, string paramName)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 20 || !value.All(c => Cset82.Contains(c)))
            throw new ArgumentException("Value must be 1-20 characters of the GS1 character set.", paramName);
    }

    // GTIN (01) - 14 digits
    private static string PadGtin(string gtin) => gtin.PadLeft(14, '0');

    // Expiry Date (17) - YYMMDD format
    private static string FormatExpiry(DateTime expiryDate) => expiryDate.ToString("yyMMdd");

    /// <summary>
    /// Calculates the GTIN check digit (GS1 mod-10 algorithm)
    /// </summary>
    public int CalculateGTINCheckDigit(string gtinWithoutCheckDigit)
    {
        return GS1CheckDigit.Calculate(gtinWithoutCheckDigit);
    }

    /// <summary>
    /// Checks whether a GTIN is valid
    /// </summary>
    public bool ValidateGTIN(string gtin)
    {
        if (string.IsNullOrWhiteSpace(gtin) || gtin.Length < 8 || gtin.Length > 14)
            return false;

        // Left-padding with zeros to 14 digits does not change the check digit
        return GS1CheckDigit.IsValid(gtin);
    }

    /// <summary>
    /// Generates a random GLN (Global Location Number) for demo purposes.
    /// Format: 869 XXXX XXXXX C (13 digits) - the 869 GS1 prefix, random digits and a valid check digit.
    /// Uniqueness is not guaranteed.
    /// </summary>
    public string GenerateGLN()
    {
        var random = new Random();
        var prefix = "869"; // GS1 prefix used for the demo GLNs
        var companyNumber = random.Next(0, 10000).ToString("D4");
        var locationRef = random.Next(0, 100000).ToString("D5");

        var glnWithoutCheck = prefix + companyNumber + locationRef;
        var checkDigit = CalculateGLNCheckDigit(glnWithoutCheck);

        return glnWithoutCheck + checkDigit;
    }

    /// <summary>
    /// Calculates the GLN check digit (GS1 mod-10 algorithm)
    /// </summary>
    public int CalculateGLNCheckDigit(string glnWithoutCheckDigit)
    {
        return GS1CheckDigit.Calculate(glnWithoutCheckDigit);
    }

    /// <summary>
    /// Checks whether a GLN is valid: exactly 13 digits with a correct check digit
    /// </summary>
    public bool ValidateGLN(string gln)
    {
        if (string.IsNullOrWhiteSpace(gln) || gln.Length != 13)
            return false;

        return GS1CheckDigit.IsValid(gln);
    }
}
