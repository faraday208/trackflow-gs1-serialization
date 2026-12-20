namespace Trackflow.Application.GS1;

/// <summary>
/// GS1 mod-10 check digit shared by GTIN, GLN and SSCC.
/// Weights are applied from the right: the rightmost data digit x3, the next x1, alternating.
/// Works for any length (GTIN-8/12/13/14 data parts, GLN 12 digits, SSCC 17 digits).
/// </summary>
internal static class GS1CheckDigit
{
    public static int Calculate(string dataDigits)
    {
        if (string.IsNullOrEmpty(dataDigits) || !dataDigits.All(char.IsAsciiDigit))
            throw new ArgumentException("Value must be a non-empty string of digits", nameof(dataDigits));

        var sum = 0;
        for (int i = 0; i < dataDigits.Length; i++)
        {
            var fromRight = dataDigits.Length - i; // 1 = rightmost data digit
            sum += (dataDigits[i] - '0') * (fromRight % 2 == 1 ? 3 : 1);
        }

        return (10 - (sum % 10)) % 10;
    }

    /// <summary>True when the last digit is the correct check digit for the preceding digits.</summary>
    public static bool IsValid(string digitsWithCheckDigit)
    {
        if (string.IsNullOrEmpty(digitsWithCheckDigit) || digitsWithCheckDigit.Length < 2 || !digitsWithCheckDigit.All(char.IsAsciiDigit))
            return false;

        return digitsWithCheckDigit[^1] - '0' == Calculate(digitsWithCheckDigit[..^1]);
    }
}
