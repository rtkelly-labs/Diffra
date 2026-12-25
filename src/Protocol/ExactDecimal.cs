using System.Globalization;
using System.Numerics;

namespace Diffra.Protocol;

/// <summary>
/// A decimal number held exactly, as a whole number and a count of decimal places. Recorded values are
/// decimal strings of any length, so a comparison may not round them (docs/datasets.md#the-shape-of-data).
/// </summary>
public readonly record struct ExactDecimal : IComparable<ExactDecimal>
{
    private const int MaximumLength = 400;
    private const int MaximumExponent = 400;

    private ExactDecimal(BigInteger digits, int places)
    {
        while (places > 0 && !digits.IsZero && digits % 10 == 0)
        {
            digits /= 10;
            places--;
        }

        Digits = digits;
        Places = digits.IsZero ? 0 : places;
    }

    /// <summary>The number without its decimal point.</summary>
    public BigInteger Digits { get; }

    /// <summary>How many of <see cref="Digits"/> follow the decimal point.</summary>
    public int Places { get; }

    public static ExactDecimal Zero { get; } = new(BigInteger.Zero, 0);

    public bool IsZero => Digits.IsZero;

    public int Sign => Digits.Sign;

    public static ExactDecimal From(long value) => new(value, 0);

    /// <summary>
    /// Reads a number as people and tools write it: an optional sign, digits, a point and an exponent.
    /// False for anything else, including <c>NaN</c>, infinities and a number longer than 400 digits.
    /// </summary>
    public static bool TryParse(string? text, out ExactDecimal value)
    {
        value = Zero;
        if (string.IsNullOrEmpty(text) || text.Length > MaximumLength)
        {
            return false;
        }

        var span = text.AsSpan();
        var negative = span[0] == '-';
        if (span[0] is '-' or '+')
        {
            span = span[1..];
        }

        var exponent = 0;
        var e = span.IndexOfAny('e', 'E');
        if (e >= 0)
        {
            if (!int.TryParse(span[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent)
                || Math.Abs((long)exponent) > MaximumExponent)
            {
                return false;
            }

            span = span[..e];
        }

        var point = span.IndexOf('.');
        var fraction = point < 0 ? 0 : span.Length - point - 1;
        var digits = point < 0 ? span.ToString() : string.Concat(span[..point], span[(point + 1)..]);
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit))
        {
            return false;
        }

        var number = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        var places = fraction - exponent;
        if (places < 0)
        {
            number *= BigInteger.Pow(10, -places);
            places = 0;
        }

        value = new ExactDecimal(negative ? -number : number, places);
        return true;
    }

    public static ExactDecimal Parse(string text) =>
        TryParse(text, out var value) ? value : throw new FormatException($"'{text}' is not a decimal number.");

    public static ExactDecimal operator +(ExactDecimal left, ExactDecimal right)
    {
        var places = Math.Max(left.Places, right.Places);
        return new ExactDecimal(left.At(places) + right.At(places), places);
    }

    public static ExactDecimal operator -(ExactDecimal left, ExactDecimal right) => left + right.Negate();

    public static ExactDecimal operator *(ExactDecimal left, ExactDecimal right) =>
        new(left.Digits * right.Digits, left.Places + right.Places);

    public static bool operator <(ExactDecimal left, ExactDecimal right) => left.CompareTo(right) < 0;

    public static bool operator >(ExactDecimal left, ExactDecimal right) => left.CompareTo(right) > 0;

    public static bool operator <=(ExactDecimal left, ExactDecimal right) => left.CompareTo(right) <= 0;

    public static bool operator >=(ExactDecimal left, ExactDecimal right) => left.CompareTo(right) >= 0;

    public ExactDecimal Negate() => new(-Digits, Places);

    public ExactDecimal Abs() => new(BigInteger.Abs(Digits), Places);

    /// <summary>The quotient rounded half to even at <paramref name="places"/> decimal places.</summary>
    public ExactDecimal DivideBy(ExactDecimal divisor, int places)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(places);
        if (divisor.IsZero)
        {
            throw new DivideByZeroException();
        }

        var numerator = Digits * BigInteger.Pow(10, divisor.Places + places);
        var denominator = divisor.Digits * BigInteger.Pow(10, Places);
        return new ExactDecimal(HalfEven(numerator, denominator), places);
    }

    /// <summary>The number rounded half to even at <paramref name="places"/> decimal places.</summary>
    public ExactDecimal Round(int places) =>
        Places <= places ? this : new ExactDecimal(HalfEven(Digits, BigInteger.Pow(10, Places - places)), places);

    public int CompareTo(ExactDecimal other)
    {
        var places = Math.Max(Places, other.Places);
        return At(places).CompareTo(other.At(places));
    }

    /// <summary>The nearest double, for drawing and statistics only; never for a recorded value.</summary>
    public double ToDouble() => double.Parse(ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>The canonical form a record entry holds: no exponent, no trailing zeros, no negative zero.</summary>
    public override string ToString()
    {
        var text = BigInteger.Abs(Digits).ToString(CultureInfo.InvariantCulture);
        if (Places > 0)
        {
            text = text.PadLeft(Places + 1, '0');
            text = text[..^Places] + "." + text[^Places..];
        }

        return Digits.Sign < 0 ? "-" + text : text;
    }

    private static BigInteger HalfEven(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.Sign < 0)
        {
            numerator = -numerator;
            denominator = -denominator;
        }

        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        var twice = BigInteger.Abs(remainder) * 2;
        return twice > denominator || (twice == denominator && !quotient.IsEven) ? quotient + numerator.Sign : quotient;
    }

    private BigInteger At(int places) => Digits * BigInteger.Pow(10, places - Places);
}
