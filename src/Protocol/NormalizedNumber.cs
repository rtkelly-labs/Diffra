using System.Globalization;

namespace Diffra.Protocol;

/// <summary>
/// A JSON number as (sign, significant digits, decimal exponent), so that two tokens are numerically equal exactly
/// when their normalized forms are equal. Zero has a single form regardless of sign or exponent.
/// </summary>
internal readonly record struct NormalizedNumber(bool Negative, string Digits, long Exponent)
{
    /// <summary>
    /// Reads a JSON number token. False when its exponent is too large to normalize.
    /// </summary>
    public static bool TryParse(string token, out NormalizedNumber number)
    {
        number = default;
        var text = token.AsSpan();

        var negative = text.Length > 0 && text[0] == '-';
        if (negative)
        {
            text = text[1..];
        }

        long exponent = 0;
        var exponentIndex = text.IndexOfAny('e', 'E');
        if (exponentIndex >= 0)
        {
            if (!long.TryParse(text[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
            {
                return false;
            }

            // Keep headroom so shifting by the digit count below cannot overflow.
            if (exponent is > long.MaxValue / 2 or < long.MinValue / 2)
            {
                return false;
            }

            text = text[..exponentIndex];
        }

        string digits;
        var pointIndex = text.IndexOf('.');
        if (pointIndex >= 0)
        {
            var fraction = text[(pointIndex + 1)..];
            digits = string.Concat(text[..pointIndex], fraction);
            exponent -= fraction.Length;
        }
        else
        {
            digits = text.ToString();
        }

        digits = digits.TrimStart('0');
        if (digits.Length == 0)
        {
            number = new NormalizedNumber(Negative: false, Digits: "0", Exponent: 0);
            return true;
        }

        var trimmed = digits.TrimEnd('0');
        exponent += digits.Length - trimmed.Length;
        number = new NormalizedNumber(negative, trimmed, exponent);
        return true;
    }
}
