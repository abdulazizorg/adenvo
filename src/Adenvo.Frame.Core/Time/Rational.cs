using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Adenvo.Frame.Core.Time;

/// <summary>
/// Exact rational number (num/den, den &gt; 0, always reduced). Used for frame rates,
/// pixel aspect ratios and source durations so 30000/1001 never drifts.
/// Serialized as the string "num/den".
/// </summary>
[JsonConverter(typeof(RationalJsonConverter))]
public readonly record struct Rational : IComparable<Rational>
{
    public long Num { get; }
    public long Den { get; }

    public Rational(long num, long den)
    {
        if (den == 0) throw new ArgumentException("Denominator must not be zero.", nameof(den));
        if (den < 0) { num = -num; den = -den; }
        var g = (long)BigInteger.GreatestCommonDivisor(num, den);
        if (g > 1) { num /= g; den /= g; }
        Num = num;
        Den = den;
    }

    public static Rational FromInt(long value) => new(value, 1);
    public static readonly Rational Zero = new(0, 1);

    public bool IsPositive => Num > 0;
    public double ToDouble() => (double)Num / Den;

    public static Rational operator +(Rational a, Rational b) => Make((BigInteger)a.Num * b.Den + (BigInteger)b.Num * a.Den, (BigInteger)a.Den * b.Den);
    public static Rational operator -(Rational a, Rational b) => Make((BigInteger)a.Num * b.Den - (BigInteger)b.Num * a.Den, (BigInteger)a.Den * b.Den);
    public static Rational operator *(Rational a, Rational b) => Make((BigInteger)a.Num * b.Num, (BigInteger)a.Den * b.Den);
    public static Rational operator /(Rational a, Rational b)
    {
        if (b.Num == 0) throw new DivideByZeroException();
        return Make((BigInteger)a.Num * b.Den, (BigInteger)a.Den * b.Num);
    }

    public static bool operator <(Rational a, Rational b) => a.CompareTo(b) < 0;
    public static bool operator >(Rational a, Rational b) => a.CompareTo(b) > 0;
    public static bool operator <=(Rational a, Rational b) => a.CompareTo(b) <= 0;
    public static bool operator >=(Rational a, Rational b) => a.CompareTo(b) >= 0;

    public int CompareTo(Rational other) => ((BigInteger)Num * other.Den).CompareTo((BigInteger)other.Num * Den);

    /// <summary>Largest integer &lt;= value.</summary>
    public long Floor()
    {
        var q = Num / Den;
        if (Num % Den != 0 && Num < 0) q--;
        return q;
    }

    /// <summary>Smallest integer &gt;= value.</summary>
    public long Ceiling()
    {
        var q = Num / Den;
        if (Num % Den != 0 && Num > 0) q++;
        return q;
    }

    /// <summary>Nearest integer, halves rounded away from zero.</summary>
    public long Round() => Num >= 0 ? (this + new Rational(1, 2)).Floor() : (this - new Rational(1, 2)).Ceiling();

    private static Rational Make(BigInteger num, BigInteger den)
    {
        if (den.IsZero) throw new DivideByZeroException();
        if (den.Sign < 0) { num = -num; den = -den; }
        var g = BigInteger.GreatestCommonDivisor(num, den);
        if (!g.IsOne && !g.IsZero) { num /= g; den /= g; }
        if (num < long.MinValue || num > long.MaxValue || den > long.MaxValue)
            throw new OverflowException("Rational value out of range.");
        return new Rational((long)num, (long)den);
    }

    /// <summary>Parses "30000/1001", "25", "0/0" is rejected. Also accepts ffprobe-style "30000/1001".</summary>
    public static bool TryParse(string? text, out Rational value)
    {
        value = Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split('/', ':');
        if (parts.Length == 1)
        {
            if (long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) { value = FromInt(whole); return true; }
            if (decimal.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var dec)) { value = FromDecimal(dec); return true; }
            return false;
        }
        if (parts.Length != 2) return false;
        if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return false;
        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) || d == 0) return false;
        value = new Rational(n, d);
        return true;
    }

    public static Rational Parse(string text) =>
        TryParse(text, out var r) ? r : throw new FormatException($"Invalid rational '{text}'.");

    /// <summary>Exact conversion of a decimal such as ffprobe's "12.345000".</summary>
    public static Rational FromDecimal(decimal value)
    {
        var bits = decimal.GetBits(value);
        var scale = (bits[3] >> 16) & 0xFF;
        var mantissa = new BigInteger((uint)bits[0]) | (new BigInteger((uint)bits[1]) << 32) | (new BigInteger((uint)bits[2]) << 64);
        if (value < 0) mantissa = -mantissa;
        return Make(mantissa, BigInteger.Pow(10, scale));
    }

    public override string ToString() => Den == 1 ? Num.ToString(CultureInfo.InvariantCulture) : $"{Num.ToString(CultureInfo.InvariantCulture)}/{Den.ToString(CultureInfo.InvariantCulture)}";
}

public sealed class RationalJsonConverter : JsonConverter<Rational>
{
    public override Rational Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var whole)) return Rational.FromInt(whole);
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Rational must be a string like \"30000/1001\".");
        var s = reader.GetString();
        if (!Rational.TryParse(s, out var r)) throw new JsonException($"Invalid rational '{s}'.");
        return r;
    }

    public override void Write(Utf8JsonWriter writer, Rational value, JsonSerializerOptions options) =>
        writer.WriteStringValue($"{value.Num.ToString(CultureInfo.InvariantCulture)}/{value.Den.ToString(CultureInfo.InvariantCulture)}");
}
