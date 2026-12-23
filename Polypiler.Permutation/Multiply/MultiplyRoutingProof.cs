using System;
using System.Numerics;
using Polypiler.Core;
using Polypiler.Permutation.Evaluation;
using Polypiler.Permutation.Model;
using Polypiler.Permutation.Networks;

namespace Polypiler.Permutation.Multiply;

/// <summary>The verdict on a multiply routing: anything but <see cref="Proved"/> rejects the candidate.</summary>
public abstract record MultiplyVerdict {

  private MultiplyVerdict() { }

  /// <summary>The routing holds for every input.</summary>
  /// <param name="ProofClass"><c>carry-free-columns</c>, <c>exhaustive-&lt;n&gt;bit</c> or <c>smt-bitvector</c>.</param>
  /// <param name="Cases">The inputs multiplied: 2^n for an exhaustive proof, 0 otherwise.</param>
  public sealed record Proved(string ProofClass, long Cases) : MultiplyVerdict;

  /// <summary>An input on which the exact product breaks the claim.</summary>
  /// <param name="Input">The input.</param>
  /// <param name="Actual">The exact value of the form for it.</param>
  /// <param name="Expected">What the claim requires, on its required bits.</param>
  /// <param name="Mask">The claim's required bits.</param>
  public sealed record Refuted(BigInteger Input, BigInteger Actual, BigInteger Expected, BigInteger Mask) : MultiplyVerdict;

  /// <summary>Neither proved nor refuted.</summary>
  /// <param name="Reason">Why, such as <c>timeout</c>.</param>
  public sealed record Inconclusive(string Reason) : MultiplyVerdict;

}

/// <summary>
/// Decides a multiply routing too wide to enumerate - the SMT bitvector prover of #71 behind it. The
/// permutation layer cannot reference the verification layer, so the prover is handed in.
/// </summary>
public interface IMultiplyRoutingSolver {

  /// <summary>Whether the form computes the claim on its required bits for every input.</summary>
  /// <param name="form">The form.</param>
  /// <param name="claim">The claim.</param>
  /// <returns>Proved with <c>smt-bitvector</c>, Refuted, or Inconclusive.</returns>
  MultiplyVerdict Decide(MultiplyForm form, BitMapping claim);

}

/// <summary>What a routing proof may spend.</summary>
/// <param name="MaxInputBits">The most free input bits it multiplies out exhaustively.</param>
/// <param name="Solver">The solver for wider claims; without one such a claim is Inconclusive.</param>
public sealed record MultiplyProofBudget(int MaxInputBits = 24, IMultiplyRoutingSolver? Solver = null) {

  /// <summary>The budget a proof has unless told otherwise: 24 bits and no solver.</summary>
  public static MultiplyProofBudget Default { get; } = new();

}

/// <summary>
/// Decides whether a multiply routes bits as a mapping claims (#531), by exact arithmetic only:
/// (1) every required bit lies in a clean column of <see cref="MultiplyLanding"/> and names that column's
/// single input bit, or <c>=0</c> for a column nothing reaches - <c>carry-free-columns</c>; (2) otherwise
/// every input over the free bits is multiplied - <c>exhaustive-&lt;n&gt;bit</c>, or the first mismatch in
/// ascending order; (3) otherwise the solver decides. An inverted or constant-1 claim bit is never proved
/// by step 1, and the landing map is never taken for the product.
/// </summary>
public static class MultiplyRoutingProof {

  /// <summary>The proof class of step 1.</summary>
  public const string CarryFree = "carry-free-columns";

  /// <summary>Decides a claim.</summary>
  /// <param name="form">The form.</param>
  /// <param name="claim">The mapping it is claimed to compute, compared on its <see cref="BitMapping.RequiredOutputMask"/>; square at the form's width.</param>
  /// <param name="budget">What the proof may spend.</param>
  /// <returns>The verdict.</returns>
  /// <exception cref="ArgumentException">The claim is not a mapping of the form's width.</exception>
  public static MultiplyVerdict Prove(MultiplyForm form, BitMapping claim, MultiplyProofBudget budget) {
    ArgumentNullException.ThrowIfNull(form);
    ArgumentNullException.ThrowIfNull(claim);
    ArgumentNullException.ThrowIfNull(budget);
    if (claim.InputWidth != form.Width || claim.OutputWidth != form.Width)
      throw new ArgumentException($"The claim maps {claim.InputWidth} to {claim.OutputWidth} bits, the form is {form.Width} bits wide.", nameof(claim));

    if (CarryFreeColumns(form, claim))
      return new MultiplyVerdict.Proved(CarryFree, 0);

    if (BigInteger.PopCount(Free(form, claim)) <= budget.MaxInputBits)
      return Exhaustive(form, claim);

    return budget.Solver?.Decide(form, claim) ?? new MultiplyVerdict.Inconclusive("no solver");
  }

  /// <summary>The diagnostic of a verdict that rejects the candidate with a counterexample.</summary>
  /// <param name="verdict">The verdict.</param>
  /// <returns><c>PLY0813</c> for a refuted routing; <see langword="null"/> otherwise.</returns>
  public static Diagnostic? Diagnose(MultiplyVerdict verdict) {
    ArgumentNullException.ThrowIfNull(verdict);
    return verdict is MultiplyVerdict.Refuted refuted
      ? Diagnostic.Create(MultiplyDiagnostics.Refuted, null, NetworkText.Hex(refuted.Input), NetworkText.Hex(refuted.Actual), NetworkText.Hex(refuted.Expected), NetworkText.Hex(refuted.Mask))
      : null;
  }

  /// <summary>Step 1: whether every required output bit is a clean column's single input bit, or a column nothing reaches, as the claim says.</summary>
  private static bool CarryFreeColumns(MultiplyForm form, BitMapping claim) {
    var landing = MultiplyLanding.Analyze(form);
    for (var output = 0; output < claim.OutputWidth; ++output) {
      var entry = claim.Outputs[output];
      if (entry.Kind == BitSourceKind.DontCare)
        continue;

      var column = output + form.PostShift;
      var kept = column < form.Width && !(form.PostMask >> output).IsEven;
      if (!kept || landing.Contributors[column].Count == 0) {
        if (kept && (landing.CleanMask >> column).IsEven || entry.Kind != BitSourceKind.Zero)
          return false;
        continue;
      }

      if ((landing.CleanMask >> column).IsEven || entry.Kind != BitSourceKind.Source || entry.Index != landing.Contributors[column][0].InputBit)
        return false;
    }

    return true;
  }

  /// <summary>The input bits that decide a claim: those the form reads and those the claim reads - an input bit the form ignores can still break the claim.</summary>
  private static BigInteger Free(MultiplyForm form, BitMapping claim) => (form.PreMask & form.Mask) | claim.UsedInputMask;

  /// <summary>
  /// Step 2: every assignment of the free bits, in ascending order of the input. Through <see cref="Prove"/>
  /// it only ever refutes at the widths swept so far: a claim step 1 cannot prove has been false there.
  /// </summary>
  internal static MultiplyVerdict Exhaustive(MultiplyForm form, BitMapping claim) {
    var free = Free(form, claim);
    var bits = (int)BigInteger.PopCount(free);
    var required = claim.RequiredOutputMask;
    var cases = 1L << bits;
    for (var index = 0L; index < cases; ++index) {
      var input = Deposit(index, free);
      var actual = form.Evaluate(input);
      var expected = MappingEvaluator.Evaluate(claim, input) & required;
      if (((actual ^ expected) & required) != 0)
        return new MultiplyVerdict.Refuted(input, actual, expected, required);
    }

    return new MultiplyVerdict.Proved($"exhaustive-{bits}bit", cases);
  }

  /// <summary>The bits of a count spread over the set bits of a mask, lowest first; ascending counts give ascending values.</summary>
  private static BigInteger Deposit(long count, BigInteger mask) {
    var value = BigInteger.Zero;
    for (var bit = 0; count != 0; ++bit) {
      if ((mask >> bit).IsEven)
        continue;

      if ((count & 1) != 0)
        value |= BigInteger.One << bit;
      count >>= 1;
    }

    return value;
  }

}

/// <summary>The diagnostic of multiply routings, <c>PLY0813</c> of the permutation block.</summary>
public static class MultiplyDiagnostics {

  /// <summary><c>PLY0813</c>: a multiply routing the exact product refutes. Arguments: the input, the product, what the mapping requires, its mask.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Refuted = new("PLY0813", DiagnosticSeverity.Error, ExitCode.SemanticMismatch,
    "multiply routing refuted: x={0} gives {1}, the mapping requires {2} on mask {3}", "permutation.multiply.exact");

}
