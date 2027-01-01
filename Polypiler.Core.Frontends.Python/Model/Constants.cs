using System.Collections.Generic;
using System.Numerics;
using Polypiler.Core.Frontends.Python.Ast;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>The values of constants of the tree: integers of any size, and strs exactly as Python holds them.</summary>
internal static class Constants {

  /// <summary>The value of an integer constant, also negated by a unary minus; <see langword="null"/> for anything else.</summary>
  public static BigInteger? Integer(PyNode node) {
    var negated = false;
    while (node.Is("UnaryOp") && node.Operator() is "USub" or "UAdd") {
      negated ^= node.Operator() == "USub";
      node = node.Node("operand")!;
    }

    if (!node.Is("Constant") || node.Value is not BigInteger value)
      return null;

    return negated ? -value : value;
  }

  /// <summary>
  /// The positions a slice of constant bounds takes from a sequence of a known length, in order, as
  /// <c>slice.indices</c> clamps them (CPython's <c>PySlice_AdjustIndices</c>); <see langword="null"/>
  /// where a bound is not a constant or the step is zero.
  /// </summary>
  public static IReadOnlyList<int>? SlicePositions(PyNode slice, int length) {
    if (!Bound(slice, "lower", out var start) || !Bound(slice, "upper", out var stop) || !Bound(slice, "step", out var step) || step is { IsZero: true })
      return null;

    var by = step ?? 1;

    var (lower, upper) = by.Sign < 0 ? (BigInteger.MinusOne, (BigInteger)length - 1) : (BigInteger.Zero, (BigInteger)length);
    BigInteger Adjust(BigInteger? bound, BigInteger absent) {
      if (bound is not { } value)
        return absent;

      if (value.Sign < 0)
        return BigInteger.Max(value + length, lower);

      return BigInteger.Min(value, upper);
    }

    var first = Adjust(start, by.Sign < 0 ? upper : lower);
    var end = Adjust(stop, by.Sign < 0 ? lower : upper);
    var positions = new List<int>();
    for (var position = first; by.Sign > 0 ? position < end : position > end; position += by)
      positions.Add((int)position);

    return positions;
  }

  /// <summary>A bound of a slice: absent or <c>None</c> (<see langword="null"/>), or an integer constant; <see langword="false"/> for anything else.</summary>
  private static bool Bound(PyNode slice, string field, out BigInteger? value) {
    value = null;
    if (slice.Node(field) is not { } bound || (bound.Is("Constant") && bound.ConstantKind == "none"))
      return true;

    value = Integer(bound);
    return value is not null;
  }

  /// <summary>
  /// The text of a str constant, exactly: a lone surrogate is one UTF-16 code unit of its own, as the
  /// tree keeps it.
  /// </summary>
  public static string Text(PyNode node) => (string)node.Value!;

}
