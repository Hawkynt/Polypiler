using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Polypiler.Permutation.Model;
using Polypiler.Permutation.Networks;

namespace Polypiler.Permutation.Primitives;

/// <summary>
/// The shift-and-mask primitive (<c>shift</c>): output bits that keep their position are one masked
/// value, and output bits that read an input bit a fixed distance below or above are one masked logical
/// shift. Converted from BitPerm's blocks <c>shl</c> and <c>shr</c> and the delta-0 case of its solver
/// (see <c>THIRD-PARTY-NOTICE.BitPerm.txt</c>).
/// </summary>
/// <remarks>
/// The candidates come in a fixed order: <c>mask</c> (cost <c>and</c>), then <c>left n</c> and
/// <c>right n</c> for <c>n = 1 … w−1</c> ascending (cost <c>and + shift</c>), where <c>w</c> is the
/// larger of the mapping's widths, at which <see cref="CompositeNetwork.Assemble"/> works. An inverted
/// source counts as its source: the assembly applies the inversion once. A route that would wrap around
/// is never a shift, and a cost table without <c>shift</c> gets only the <c>mask</c> candidate.
/// </remarks>
public sealed class ShiftMaskPrimitive : IPermutationPrimitive {

  /// <summary>The primitive's name in cost tables.</summary>
  public const string Name = "shift";

  /// <inheritdoc />
  public string Id => Name;

  /// <inheritdoc />
  public IReadOnlyList<NetworkOp> Ops { get; } = [NetworkOp.And, NetworkOp.ShiftLeft, NetworkOp.ShiftRightLogical];

  /// <inheritdoc />
  public bool Supports(int width) => width >= 1;

  /// <inheritdoc />
  public IEnumerable<PrimitiveCandidate> FindRoutings(RoutingProblem problem) {
    ArgumentNullException.ThrowIfNull(problem);
    var mapping = problem.Mapping;
    var width = Math.Max(mapping.InputWidth, mapping.OutputWidth);
    var and = problem.Costs.Cycles("and");

    var inPlace = Routed(problem, 0);
    if (!inPlace.IsZero)
      yield return new(Name, inPlace, and, "mask", builder => builder.AndConstant(Input(builder, width), inPlace));

    if (!problem.Costs.Has(Name))
      yield break;

    var cost = and + problem.Costs.Cycles(Name);
    for (var amount = 1; amount < width; ++amount) {
      var routed = Routed(problem, amount);
      var n = amount;
      if (!routed.IsZero)
        yield return new(Name, routed, cost, $"left {Text(n)}", builder => builder.ShiftLeft(builder.AndConstant(Input(builder, width), routed >> n), n));
    }

    for (var amount = 1; amount < width; ++amount) {
      var routed = Routed(problem, -amount);
      var n = amount;
      if (!routed.IsZero)
        yield return new(Name, routed, cost, $"right {Text(n)}", builder => builder.ShiftRightLogical(builder.AndConstant(Input(builder, width), routed << n), n));
    }
  }

  /// <summary>The remaining outputs <c>d</c> that read input <c>d − delta</c>, plain or inverted.</summary>
  private static BigInteger Routed(RoutingProblem problem, int delta) {
    var routed = BigInteger.Zero;
    var outputs = problem.Mapping.Outputs;
    for (var output = 0; output < outputs.Count; ++output)
      if (!(problem.Remaining >> output).IsEven && outputs[output] is { ReadsInput: true } source && output - source.Index == delta)
        routed |= BigInteger.One << output;

    return routed;
  }

  /// <summary>The input at the assembly width; the same value on every call, so the builder shares it.</summary>
  private static int Input(NetworkBuilder builder, int width) => builder.ZeroExtend(NetworkBuilder.Input, width);

  private static string Text(int amount) => amount.ToString(CultureInfo.InvariantCulture);

}
