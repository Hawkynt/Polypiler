using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Permutation.Model;
using Polypiler.Permutation.Multiply;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Permutation.Multiply;

/// <summary>Multiply routings decided by exact arithmetic (#531), one case per row of the issue's test design.</summary>
[TestFixture]
public sealed class MultiplyRoutingProofTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "permutation", "mulfix");

  private static MultiplyForm Form(int width, BigInteger preMask, BigInteger multiplier, int preShift = 0, int postShift = 0, BigInteger? postMask = null)
    => new(width, preMask, preShift, multiplier, postShift, postMask ?? All(width));

  private static BigInteger All(int width) => (BigInteger.One << width) - 1;

  private static BigInteger Hex(string text) => BigInteger.Parse("0" + text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static MultiplyVerdict Prove(MultiplyForm form, string claim, MultiplyProofBudget? budget = null)
    => MultiplyRoutingProof.Prove(form, BitMapping.Parse(claim), budget ?? MultiplyProofBudget.Default);

  /// <summary>A claim of a width with the listed outputs and don't-cares elsewhere.</summary>
  private static BitMapping Claim(int width, params (int Output, BitSource Source)[] entries) {
    var outputs = Enumerable.Repeat(BitSource.DontCare, width).ToArray();
    foreach (var (output, source) in entries)
      outputs[output] = source;
    return BitMapping.Create(width, outputs);
  }

  // The landing analysis

  [Test]
  public void TheLandingAnalysis_IsNotTheProduct() {
    var form = Form(8, 0x03, 0x03);
    var landing = MultiplyLanding.Analyze(form);

    Assert.That((landing.PossibleMask, landing.CollisionMask, landing.CarryReachMask, landing.CleanMask), Is.EqualTo((new BigInteger(0x07), new BigInteger(0x02), new BigInteger(0x0C), new BigInteger(0xF1))));
    Assert.That(form.Evaluate(0x03), Is.EqualTo(new BigInteger(0x09)));
    Assert.That(landing.Contributors[1], Is.EqualTo(new[] { new Contributor(0, 1), new Contributor(1, 0) }));
    Assert.That(landing.Carries.Take(5), Is.EqualTo(new BigInteger[] { 0, 0, 1, 1, 0 }));
    Assert.That(landing.Width, Is.EqualTo(8));
  }

  // 7 - a column of 1, 2, 3 or 4 contributors carries 0, 1, 1 or 2, which reaches 0, 1, 1 or 2 columns

  [TestCase(1, 0, 0)]
  [TestCase(2, 1, 0)]
  [TestCase(3, 1, 0)]
  [TestCase(4, 2, 1)]
  public void AColumnSum_CarriesHalfOfItselfUpwards_PastEmptyColumns(int contributors, int into13, int into14) {
    var inputs = new[] { 0, 4, 8, 12 }.Take(contributors).Aggregate(0L, (mask, bit) => mask | (1L << bit));
    var multiplier = new[] { 12, 8, 4, 0 }.Take(contributors).Aggregate(0L, (mask, bit) => mask | (1L << bit));
    var landing = MultiplyLanding.Analyze(Form(32, inputs, multiplier));

    Assert.That(landing.Contributors[12], Has.Count.EqualTo(contributors));
    Assert.That((landing.Contributors[13].Count, landing.Contributors[14].Count), Is.EqualTo((0, 0)));
    Assert.That((landing.Carries[13], landing.Carries[14], landing.Carries[15]), Is.EqualTo((new BigInteger(into13), new BigInteger(into14), BigInteger.Zero)));
  }

  // 1, 2 - happy path

  [Test]
  public void ACollisionFreeSpread_IsProvedWithoutEnumeration() {
    var form = Form(8, 0x11, 0x09);

    Assert.That(Prove(form, "8:[0,=0,=0,0,4,=0,=0,4]"), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(new[] { 0x00, 0x01, 0x10, 0x11 }.Select(input => form.Evaluate(input)), Is.EqualTo(new BigInteger[] { 0x00, 0x09, 0x90, 0x99 }));
  }

  [Test]
  public void ACleanGather_IsProvedWithoutEnumeration() {
    var form = Form(8, 0x09, 0x50, postMask: 0xC0);

    Assert.That(MultiplyRoutingProof.Prove(form, Claim(8, (6, BitSource.From(0)), (7, BitSource.From(3))), MultiplyProofBudget.Default), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(form.Evaluate(0x09), Is.EqualTo(new BigInteger(0xC0)));
  }

  // 3 - each decision step

  [Test]
  public void TheExhaustiveStep_MultipliesOutEveryFreeBit() {
    Assert.That(MultiplyRoutingProof.Exhaustive(Form(8, 0x03, 0x03), BitMapping.Parse("8:[?,?,?,?,=0,?,?,?]")), Is.EqualTo(new MultiplyVerdict.Proved("exhaustive-2bit", 4)));
    Assert.That(MultiplyRoutingProof.Exhaustive(Form(8, 0x03, 0x03), BitMapping.Parse("8:[?,?,?,=0,?,?,?,?]")), Is.EqualTo(new MultiplyVerdict.Refuted(0x03, 0x09, 0, 0x08)));
  }

  [Test]
  public void AnUncleanClaimOverFewFreeBits_IsMultipliedOut() {
    // Bit 3 of (x & 3) * 3 is reached by a carry; the product 9 sets it.
    Assert.That(Prove(Form(8, 0x03, 0x03), "8:[?,?,?,=0,?,?,?,?]"), Is.EqualTo(new MultiplyVerdict.Refuted(0x03, 0x09, 0, 0x08)));
  }

  [Test]
  public void AnUncleanClaimOverManyFreeBits_GoesToTheSolver() {
    // x < 2^40, so x * 3 < 2^42: bit 50 is clean and 0, bit 41 is reached by a carry and can be 1.
    var form = Form(64, All(40), 3);
    var zero41 = Claim(64, (41, BitSource.Zero));
    var solver = new SmtMultiplyRoutingSolver(ProofBudget.Default);

    Assert.That(MultiplyRoutingProof.Prove(form, zero41, MultiplyProofBudget.Default), Is.EqualTo(new MultiplyVerdict.Inconclusive("no solver")));
    var refuted = (MultiplyVerdict.Refuted)MultiplyRoutingProof.Prove(form, zero41, new MultiplyProofBudget(Solver: solver));
    Assert.That((refuted.Mask, refuted.Expected, refuted.Actual), Is.EqualTo((BigInteger.One << 41, BigInteger.Zero, form.Evaluate(refuted.Input))));
    Assert.That((refuted.Actual >> 41).IsEven, Is.False);
    Assert.That(solver.Decide(form, Claim(64, (50, BitSource.Zero))), Is.EqualTo(new MultiplyVerdict.Proved("smt-bitvector", 0)));
  }

  // 4 - mul_r and mul_l

  [Test]
  public void BothShiftForms_AreProved() {
    var spread = Form(8, 0xFF, 0xFF, preShift: 7);
    var gather = Form(8, 0x09, 0x50, postShift: 6);

    Assert.That(MultiplyRoutingProof.Prove(spread, BitMapping.Create(8, Enumerable.Repeat(BitSource.From(7), 8).ToArray()), MultiplyProofBudget.Default), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(MultiplyRoutingProof.Prove(gather, Claim(8, (0, BitSource.From(0)), (1, BitSource.From(3))), MultiplyProofBudget.Default), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That((spread.Evaluate(0x80), gather.Evaluate(0x09)), Is.EqualTo((new BigInteger(0xFF), new BigInteger(0x03))));
  }

  // 5 - the counterexample suite

  private static IEnumerable<TestCaseData> Counterexamples() {
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, "counterexamples.json")));
    foreach (var row in document.RootElement.GetProperty("counterexamples").EnumerateArray()) {
      string Field(string name) => row.GetProperty(name).GetString()!;
      yield return new TestCaseData(row.GetProperty("width").GetInt32(), Field("preMask"), Field("multiplier"), Field("claim"), Field("input"), Field("actual"), Field("expected"), Field("mask"))
        .SetName($"ACounterexample_IsRefutedWithItsCarry({Field("name")})");
    }
  }

  [TestCaseSource(nameof(Counterexamples))]
  public void ACounterexample_IsRefutedWithItsCarry(int width, string preMask, string multiplier, string claim, string input, string actual, string expected, string mask) {
    var form = new MultiplyForm(width, Hex(preMask), 0, Hex(multiplier), 0, (BigInteger.One << width) - 1);

    Assert.That(Prove(form, claim), Is.EqualTo(new MultiplyVerdict.Refuted(Hex(input), Hex(actual), Hex(expected), Hex(mask))));
    Assert.That(form.Evaluate(Hex(input)), Is.EqualTo(Hex(actual)), "the product, recomputed");
  }

  [Test]
  public void TheCounterexampleSuite_HasItsFourRows() => Assert.That(Counterexamples().Count(), Is.EqualTo(4));

  // 6 - every claim BitPerm makes on its test mappings

  /// <summary>The claims of <c>bitperm-claims.json</c> as forms and mappings.</summary>
  internal static IEnumerable<(string Name, MultiplyForm Form, BitMapping Claim)> BitPermClaims(string path) {
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    foreach (var claim in document.RootElement.GetProperty("claims").EnumerateArray()) {
      var width = claim.GetProperty("width").GetInt32();
      var shift = claim.GetProperty("shift").GetInt32();
      var multiplier = Hex(claim.GetProperty("multiplier").GetString()!);
      var routed = Hex(claim.GetProperty("routed").GetString()!);
      var sources = claim.GetProperty("sources").EnumerateArray().Select(source => source.GetInt32()).ToArray();
      var all = (BigInteger.One << width) - 1;
      var form = claim.GetProperty("type").GetString() == "mul_r"
        ? new MultiplyForm(width, all, shift, multiplier, 0, routed)
        : new MultiplyForm(width, all, 0, multiplier, shift, routed);
      var outputs = Enumerable.Range(0, width).Select(output => (routed >> output).IsEven ? BitSource.DontCare : BitSource.From(sources[output])).ToArray();
      yield return ($"{claim.GetProperty("map").GetString()} {claim.GetProperty("type").GetString()} {shift} {claim.GetProperty("multiplier").GetString()}", form, BitMapping.Create(width, outputs));
    }
  }

  [Test]
  public void EveryMultiplyClaimOfBitPerm_SurvivesExactArithmetic() {
    var claims = BitPermClaims(Path.Combine(_fixtures, "bitperm-claims.json")).ToList();
    var verdicts = claims.Select(claim => (claim.Name, Verdict: MultiplyRoutingProof.Prove(claim.Form, claim.Claim, MultiplyProofBudget.Default))).ToList();

    Assert.That(claims, Has.Count.EqualTo(151));
    Assert.That(verdicts.Where(verdict => verdict.Verdict is not MultiplyVerdict.Proved).Select(verdict => $"{verdict.Name}: {verdict.Verdict}"), Is.Empty);
    TestContext.Out.WriteLine(string.Join(", ", verdicts.GroupBy(verdict => ((MultiplyVerdict.Proved)verdict.Verdict).ProofClass).Select(group => $"{group.Key}: {group.Count()}")));
  }

  // 8, 9 - boundaries of the product

  [Test]
  public void ACopyAboveTheWidth_IsDropped() {
    var form = Form(8, 0x40, 0x05);
    var landing = MultiplyLanding.Analyze(form);

    Assert.That((landing.PossibleMask, (landing.CleanMask >> 6).IsEven), Is.EqualTo((new BigInteger(0x40), false)));
    Assert.That(form.Evaluate(0x40), Is.EqualTo(new BigInteger(0x40)));
    Assert.That(MultiplyRoutingProof.Prove(form, Claim(8, (6, BitSource.From(6))), MultiplyProofBudget.Default), Is.TypeOf<MultiplyVerdict.Proved>());
  }

  [Test]
  public void MultipliersZeroOneAndASingleBit_AreClean() {
    var zero = MultiplyLanding.Analyze(Form(8, 0xFF, 0));

    Assert.That((zero.PossibleMask, zero.CleanMask), Is.EqualTo((BigInteger.Zero, new BigInteger(0xFF))));
    Assert.That(MultiplyRoutingProof.Prove(Form(8, 0xFF, 0), Claim(8, (3, BitSource.Zero)), MultiplyProofBudget.Default), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(MultiplyRoutingProof.Prove(Form(8, 0xFF, 1), BitMapping.Identity(8), MultiplyProofBudget.Default), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(Prove(Form(8, 0x0F, 0x10), "8:[=0,=0,=0,=0,0,1,2,3]"), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
  }

  [Test]
  public void InvertedConstantOneAndWrongSources_AreNeverProvedByTheColumns() {
    var shift = Form(8, 0x0F, 0x10);

    Assert.That(Prove(shift, "8:[?,?,?,?,~0,?,?,?]"), Is.TypeOf<MultiplyVerdict.Refuted>());
    Assert.That(Prove(shift, "8:[?,?,?,?,?,?,?,=1]"), Is.TypeOf<MultiplyVerdict.Refuted>());
    Assert.That(Prove(shift, "8:[?,?,?,?,1,?,?,?]"), Is.TypeOf<MultiplyVerdict.Refuted>());
    Assert.That(Prove(shift, "8:[?,?,?,?,=0,?,?,?]"), Is.TypeOf<MultiplyVerdict.Refuted>());
    Assert.That(Prove(shift, "8:[0,?,?,?,?,?,?,?]"), Is.TypeOf<MultiplyVerdict.Refuted>());
    Assert.That(Prove(Form(8, 0x0F, 0x10, postMask: 0x0F), "8:[?,?,?,?,=0,?,?,?]"), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(Prove(Form(8, 0x0F, 0x10, postShift: 4), "8:[0,1,2,3,=0,=0,=0,=0]"), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(Prove(Form(8, 0x03, 0x03), "8:[?,?,?,?,?,=0,?,?]"), Is.EqualTo(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)));
    Assert.That(Prove(Form(8, 0x03, 0x03), "8:[?,?,?,=0,?,?,?,?]"), Is.TypeOf<MultiplyVerdict.Refuted>());
  }

  // 10 - the free bits at the budget

  [TestCase(4, "refuted")]
  [TestCase(5, "no solver")]
  public void TheFreeBits_AreMultipliedOutUpToTheBudget(int bits, string expected) {
    // Bit 5 of (x & mask) * 3 is reached by a carry, so only the exhaustive step or a solver decides it.
    var form = Form(16, All(bits), 0x03);
    var verdict = MultiplyRoutingProof.Prove(form, Claim(16, (5, BitSource.Zero)), new MultiplyProofBudget(MaxInputBits: 4));

    Assert.That(verdict switch { MultiplyVerdict.Refuted => "refuted", MultiplyVerdict.Inconclusive inconclusive => inconclusive.Reason, var other => other.ToString() }, Is.EqualTo(expected));
  }

  [Test]
  public void AnInputBitOnlyTheClaimReads_IsEnumeratedToo() {
    Assert.That(Prove(Form(8, 0x01, 0x01), "8:[?,5,?,?,?,?,?,?]"), Is.EqualTo(new MultiplyVerdict.Refuted(0x20, 0, 0x02, 0x02)));
  }

  // 11 - the diagnostic of a refuted claim

  [Test]
  public void ARefutedCandidate_IsReportedWithItsCounterexample() {
    var diagnostic = MultiplyRoutingProof.Diagnose(Prove(Form(8, 0x03, 0x03), "8:[0,?,1,?,?,?,?,?]"));

    Assert.That($"{diagnostic!.Code}: {diagnostic.Message}", Is.EqualTo("PLY0813: multiply routing refuted: x=0x03 gives 0x09, the mapping requires 0x05 on mask 0x05"));
    Assert.That(MultiplyRoutingProof.Diagnose(new MultiplyVerdict.Proved(MultiplyRoutingProof.CarryFree, 0)), Is.Null);
    Assert.That(MultiplyRoutingProof.Diagnose(new MultiplyVerdict.Inconclusive("timeout")), Is.Null);
  }

  // 12 - the solver's budget

  [Test]
  public void ASolverWithoutTime_IsInconclusive() {
    var solver = new SmtMultiplyRoutingSolver(new ProofBudget(SolverTimeout: TimeSpan.Zero));

    Assert.That(MultiplyRoutingProof.Prove(Form(64, All(64), 3), Claim(64, (63, BitSource.Zero)), new MultiplyProofBudget(Solver: solver)), Is.EqualTo(new MultiplyVerdict.Inconclusive("timeout")));
  }

  private sealed class Answering(ProofResult result) : IEquivalenceProver {
    public ProofObligation? Asked { get; private set; }
    public string Id => "fixed";
    public ProofResult Prove(ProofObligation obligation, ProofBudget budget) {
      this.Asked = obligation;
      return result;
    }
  }

  [Test]
  public void AnAnswerTheSolverCannotUse_IsInconclusive() {
    var prover = new Answering(new ProofResult.Unsupported("smt-bitvector", "Mul"));
    var verdict = new SmtMultiplyRoutingSolver(ProofBudget.Default, prover).Decide(Form(8, 0xFF, 3), Claim(8, (7, BitSource.Not(0)), (6, BitSource.One)));

    Assert.That(verdict, Is.EqualTo(new MultiplyVerdict.Inconclusive("the prover answered Unsupported")));
    Assert.That(prover.Asked!.Before, Is.EqualTo("%a = And.u8 %x, 0xFF; %b = LShr.u8 %a, 0; %c = Mul.u8 %b, 0x3; %d = LShr.u8 %c, 0; %r = And.u8 %d, 0xC0"));
    Assert.That(prover.Asked.After, Does.Contain("%s7 = LShr.u8 %n, 0").And.Contain("%k0 = Xor.u8 %o0, 0xBF").And.EndWith("%r = And.u8 %k7x, 0xC0"));
  }

  [Test]
  public void TheObligation_HoldsExactlyWhereTheExhaustiveStepSaysSo() {
    var exhaustive = new ExhaustiveProver();
    Assert.That(SmtMultiplyRoutingSolver.Obligation(Form(8, 0, 3), BitMapping.Parse("8:[=0,?,?,?,?,?,?,?]")).Before, Does.StartWith("%a = And.u8 %x, 0x0;"));
    foreach (var (claim, holds) in new[] { ("8:[?,?,?,?,=0,?,?,?]", true), ("8:[0,?,1,?,?,?,?,?]", false), ("8:[~0,=1,?,?,?,?,?,?]", false) }) {
      var result = exhaustive.Prove(SmtMultiplyRoutingSolver.Obligation(Form(8, 0x03, 0x03), BitMapping.Parse(claim)), ProofBudget.Default);
      Assert.That(result is ProofResult.Proved, Is.EqualTo(holds), claim);
    }
  }

  // 13 - invalid forms and claims

  [TestCase(65, 0, 0, 1, 0)]
  [TestCase(0, 0, 0, 1, 0)]
  [TestCase(8, 1, 1, 1, 0)]
  [TestCase(8, 8, 0, 1, 0)]
  [TestCase(8, -1, 0, 1, 0)]
  [TestCase(8, 0, 8, 1, 0)]
  [TestCase(8, 0, 0, 256, 0)]
  [TestCase(8, 0, 0, -1, 0)]
  [TestCase(8, 0, 0, 1, 256)]
  public void AnInvalidForm_IsRefused(int width, int preShift, int postShift, long multiplier, long preMask) {
    Assert.That(() => new MultiplyForm(width, preMask, preShift, multiplier, postShift, 0), Throws.ArgumentException);
  }

  [Test]
  public void InvalidArguments_AreRefused() {
    var form = Form(8, 0xFF, 3);

    Assert.That(() => MultiplyRoutingProof.Prove(form, BitMapping.Identity(16), MultiplyProofBudget.Default), Throws.ArgumentException);
    Assert.That(() => MultiplyRoutingProof.Prove(form, BitMapping.Create(16, [.. Enumerable.Repeat(BitSource.DontCare, 8)]), MultiplyProofBudget.Default), Throws.ArgumentException);
    Assert.That(() => MultiplyRoutingProof.Prove(null!, BitMapping.Identity(8), MultiplyProofBudget.Default), Throws.ArgumentNullException);
    Assert.That(() => MultiplyRoutingProof.Prove(form, null!, MultiplyProofBudget.Default), Throws.ArgumentNullException);
    Assert.That(() => MultiplyRoutingProof.Prove(form, BitMapping.Identity(8), null!), Throws.ArgumentNullException);
    Assert.That(() => MultiplyRoutingProof.Diagnose(null!), Throws.ArgumentNullException);
    Assert.That(() => MultiplyLanding.Analyze(null!), Throws.ArgumentNullException);
    Assert.That(() => new SmtMultiplyRoutingSolver(null!), Throws.ArgumentNullException);
    Assert.That(() => new SmtMultiplyRoutingSolver(ProofBudget.Default, null!), Throws.ArgumentNullException);
    Assert.That(() => new SmtMultiplyRoutingSolver(ProofBudget.Default).Decide(null!, BitMapping.Identity(8)), Throws.ArgumentNullException);
    Assert.That(() => new SmtMultiplyRoutingSolver(ProofBudget.Default).Decide(form, null!), Throws.ArgumentNullException);
    Assert.That(() => SmtMultiplyRoutingSolver.Obligation(null!, BitMapping.Identity(8)), Throws.ArgumentNullException);
    Assert.That(() => SmtMultiplyRoutingSolver.Obligation(form, null!), Throws.ArgumentNullException);
    Assert.That(MultiplyProofBudget.Default, Is.EqualTo(new MultiplyProofBudget(24, null)));
  }

  // Measurement - every clean column of every 8-bit form is its contributor for every input, and no
  // unclean column is: step 1 decides every single-bit claim there, so steps 2 and 3 only refute.

  [Test, Category("Slow")]
  public void EveryCleanColumnOfEveryEightBitForm_IsItsContributor_AndNoUncleanOneIs() {
    var violations = 0;
    var uncleanButSingle = 0;
    for (var preMask = 0; preMask < 256; ++preMask)
      for (var multiplier = 0; multiplier < 256; ++multiplier) {
        var landing = MultiplyLanding.Analyze(Form(8, preMask, multiplier));
        var clean = (int)landing.CleanMask;
        var single = new int[8];
        for (var column = 0; column < 8; ++column)
          single[column] = landing.Contributors[column].Count == 1 ? landing.Contributors[column][0].InputBit : -1;

        // Whether a column has equalled 0 (source -1) or input bit s (source s) on every input so far.
        var still = new bool[8, 9];
        for (var column = 0; column < 8; ++column)
          for (var source = 0; source < 9; ++source)
            still[column, source] = true;

        for (var input = 0; input < 256; ++input) {
          var product = ((input & preMask) * multiplier) & 0xFF;
          for (var column = 0; column < 8; ++column) {
            var bit = product >> column & 1;
            if ((clean >> column & 1) != 0 && bit != (single[column] < 0 ? 0 : input >> single[column] & 1))
              ++violations;
            for (var source = -1; source < 8; ++source)
              if (bit != (source < 0 ? 0 : input >> source & 1))
                still[column, source + 1] = false;
          }
        }

        for (var column = 0; column < 8; ++column)
          if ((clean >> column & 1) == 0 && Enumerable.Range(0, 9).Any(source => still[column, source]))
            ++uncleanButSingle;
      }

    Assert.That((violations, uncleanButSingle), Is.EqualTo((0, 0)));
  }

}
