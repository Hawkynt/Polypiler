using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using Polypiler.Permutation.Evaluation;
using Polypiler.Permutation.Model;
using Polypiler.Permutation.Multiply;

namespace Polypiler.Core.Verification.Proofs;

/// <summary>
/// Step 3 of <see cref="MultiplyRoutingProof"/> (#531): a multiply routing too wide to enumerate, decided by
/// the SMT bitvector prover of #71. The form and the claim become an obligation at the form's own width -
/// the exact product with its carries on one side, the claim's bit moves on the other, both cut to the
/// claim's required bits - so the solver decides the same question the exhaustive step answers.
/// </summary>
public sealed class SmtMultiplyRoutingSolver : IMultiplyRoutingSolver {

  private readonly ProofBudget _budget;
  private readonly IEquivalenceProver _prover;

  /// <summary>A solver on Z3 with a budget.</summary>
  /// <param name="budget">What each decision may spend; only the solver's time and work are read.</param>
  public SmtMultiplyRoutingSolver(ProofBudget budget) : this(budget, new SmtBitvectorProver()) { }

  /// <summary>A solver on a prover with a budget.</summary>
  /// <param name="budget">What each decision may spend.</param>
  /// <param name="prover">The prover the obligations go to.</param>
  public SmtMultiplyRoutingSolver(ProofBudget budget, IEquivalenceProver prover) {
    ArgumentNullException.ThrowIfNull(budget);
    ArgumentNullException.ThrowIfNull(prover);
    this._budget = budget;
    this._prover = prover;
  }

  /// <inheritdoc/>
  public MultiplyVerdict Decide(MultiplyForm form, BitMapping claim) {
    ArgumentNullException.ThrowIfNull(form);
    ArgumentNullException.ThrowIfNull(claim);
    return this._prover.Prove(Obligation(form, claim), this._budget) switch {
      ProofResult.Proved => new MultiplyVerdict.Proved(SmtBitvectorProver.ProofClass, 0),
      ProofResult.Refuted refuted => Refuted(form, claim, refuted.Inputs["x"]),
      ProofResult.Inconclusive inconclusive => new MultiplyVerdict.Inconclusive(inconclusive.Reason),
      var other => new MultiplyVerdict.Inconclusive($"the prover answered {other.GetType().Name}")
    };
  }

  /// <summary>The obligation of a claim: the form and the claim, both cut to the claim's required bits.</summary>
  /// <param name="form">The form.</param>
  /// <param name="claim">The claim, square at the form's width.</param>
  /// <returns>The obligation over the input <c>x</c>.</returns>
  public static ProofObligation Obligation(MultiplyForm form, BitMapping claim) {
    ArgumentNullException.ThrowIfNull(form);
    ArgumentNullException.ThrowIfNull(claim);
    var type = "u" + Text(form.Width);
    var required = claim.RequiredOutputMask;
    var before = $"%a = And.{type} %x, {Hex(form.PreMask)}; %b = LShr.{type} %a, {Text(form.PreShift)}; %c = Mul.{type} %b, {Hex(form.Multiplier)}; "
      + $"%d = LShr.{type} %c, {Text(form.PostShift)}; %r = And.{type} %d, {Hex(form.PostMask & required)}";

    var after = new StringBuilder($"%n = Not.{type} %x; %o0 = Or.{type} %n, {Hex(form.Mask)}; %k0 = Xor.{type} %o0, {Hex(form.Mask ^ claim.OnesMask)}");
    var last = "%k0";
    for (var output = 0; output < claim.OutputWidth; ++output) {
      var entry = claim.Outputs[output];
      if (entry.Kind is not (BitSourceKind.Source or BitSourceKind.InvertedSource) || (required >> output).IsEven)
        continue;

      var d = Text(output);
      var source = entry.Kind == BitSourceKind.Source ? "%x" : "%n";
      after.Append($"; %s{d} = LShr.{type} {source}, {Text(entry.Index)}; %t{d} = And.{type} %s{d}, 1; %v{d} = Shl.{type} %t{d}, {d}; %k{d}x = Or.{type} {last}, %v{d}");
      last = $"%k{d}x";
    }

    after.Append($"; %r = And.{type} {last}, {Hex(required)}");
    return new ProofObligation("multiply-routing", before, after.ToString(), [new ProofInput("x", type)]);
  }

  private static MultiplyVerdict Refuted(MultiplyForm form, BitMapping claim, ulong bits) {
    var input = new BigInteger(bits) & form.Mask;
    var required = claim.RequiredOutputMask;
    return new MultiplyVerdict.Refuted(input, form.Evaluate(input), MappingEvaluator.Evaluate(claim, input) & required, required);
  }

  private static string Hex(BigInteger value) {
    var digits = value.ToString("X", CultureInfo.InvariantCulture).TrimStart('0');
    return "0x" + (digits.Length == 0 ? "0" : digits);
  }

  private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

}
