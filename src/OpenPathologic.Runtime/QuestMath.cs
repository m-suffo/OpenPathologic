using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>Vector forms used by compiled actor distance and camera routines. Scalars keep world arithmetic.</summary>
public static class QuestMath
{
    /// <summary>Requires a vector operand from a script slot.</summary>
    public static Vector3 Vector(object? value) => value is Vector3 vector ? vector :
        throw new UnsupportedFormatException("Expected a vector operand.");

    /// <summary>Adds two positions or uses scalar addition.</summary>
    public static object Add(object? left, object? right) => left is Vector3 vector
        ? vector + Vector(right) : WorldStart.Add(left, right);

    /// <summary>Subtracts positions or uses scalar subtraction.</summary>
    public static object Subtract(object? left, object? right) => left is Vector3 vector
        ? vector - Vector(right) : WorldStart.Subtract(left, right);

    /// <summary>Scales a direction or uses scalar multiplication.</summary>
    public static object Multiply(object? left, object? right) => left is Vector3 vector
        ? vector * Convert.ToSingle(right, CultureInfo.InvariantCulture) : WorldStart.Multiply(left, right);

    /// <summary>The bar operator: the dot product of two vectors or the joined bits of two integers.</summary>
    public static object Or(object? left, object? right) => (left, right) is (int first, int second)
        ? first | second : Vector3.Dot(Vector(left), Vector(right));

    /// <summary>Scales a direction by the reciprocal length or uses world integer division.</summary>
    public static object Divide(object? left, object? right, object? destination)
    {
        if (left is not Vector3 vector) return WorldStart.Divide(left, right, destination);
        float length = Convert.ToSingle(right, CultureInfo.InvariantCulture);
        if (!float.IsFinite(length) || length <= 0) throw new UnsupportedFormatException("Expected a positive vector length.");
        return vector / length;
    }
}
