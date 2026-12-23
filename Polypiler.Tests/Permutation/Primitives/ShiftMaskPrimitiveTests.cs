using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Permutation.Evaluation;
using Polypiler.Permutation.Model;
using Polypiler.Permutation.Networks;
using Polypiler.Permutation.Primitives;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Permutation.Primitives;

/// <summary>The shift-and-mask primitive (#539), one case per row of the issue's test design.</summary>
[TestFixture]
public sealed class ShiftMaskPrimitiveTests {

  private static readonly ShiftMaskPrimitive _shift = new();

  private static PrimitiveCostTable Costs(string name) => PrimitiveCostTable.Load(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "permutations", "costs", name + ".yaml"));

  private static readonly PrimitiveCostTable _modern = Costs("bitperm-modern");

  private static BigInteger All(int width) => (BigInteger.One << width) - 1;

  private static List<PrimitiveCandidate> Candidates(BitMapping mapping, PrimitiveCostTable? costs = null, BigInteger? remaining = null)
    => [.. _shift.FindRoutings(new RoutingProblem(mapping, remaining ?? All(mapping.OutputWidth), costs ?? _modern))];

  private static List<PrimitiveCandidate> Candidates(string mapping, PrimitiveCostTable? costs = null) => Candidates(BitMapping.Parse(mapping), costs);

  private static string[] Summary(IEnumerable<PrimitiveCandidate> candidates)
    => [.. candidates.Select(candidate => $"{candidate.Description} {NetworkText.Hex(candidate.Routed)} {candidate.Cost.ToString(CultureInfo.InvariantCulture)}")];

  /// <summary>The term's own network over the mapping's input.</summary>
  private static BitOperationNetwork Term(BitMapping mapping, PrimitiveCandidate candidate) {
    var builder = new NetworkBuilder(mapping.InputWidth);
    return builder.Build(candidate.Emit(builder));
  }

  /// <summary>Every candidate together, which partition the sourced outputs: the whole mapping.</summary>
  private static BitOperationNetwork Assembled(BitMapping mapping) => CompositeNetwork.Assemble(mapping, Candidates(mapping));

  /// <summary>The network's lowered function in the reference interpreter.</summary>
  private static BigInteger Interpret(BitOperationNetwork network, BigInteger input) {
    var function = NetworkLowering.ToFunction(network, "F");
    var module = new IrModule("Network", [function], []);
    Assert.That(IrVerifier.Verify(module), Is.Empty, "the lowered IR must be legal");
    var argument = network.InputWidth switch { 8 => (object)(byte)input, 16 => (ushort)input, 32 => (uint)input, _ => (ulong)input };
    return IrInterpreter.Call(module, "F", [argument]) switch {
      byte value => value,
      ushort value => value,
      uint value => value,
      ulong value => value,
      var other => throw new InvalidOperationException($"unexpected {other}")
    };
  }

  // 1, 2 - happy path

  [Test]
  public void AGroupMovedUpByFour_IsOneMaskedShift() {
    var mapping = BitMapping.Parse("8:[?,?,?,?,0,1,2,3]");
    var candidates = Candidates(mapping);

    Assert.That(Summary(candidates), Is.EqualTo(new[] { "left 4 0xF0 2" }));
    Assert.That(NetworkText.Print(Term(mapping, candidates[0])), Is.EqualTo("v1 = And(v0, 0x0F); v2 = ShiftLeft(v1, 4)"));
    Assert.That(NetworkEvaluator.Evaluate(Term(mapping, candidates[0]), 0xB4), Is.EqualTo(new BigInteger(0x40)));
  }

  [Test]
  public void AGroupMovedDownByFour_IsOneMaskedRightShift() {
    var mapping = BitMapping.Parse("8:[4,5,6,7,?,?,?,?]");
    var candidates = Candidates(mapping);

    Assert.That(Summary(candidates), Is.EqualTo(new[] { "right 4 0x0F 2" }));
    Assert.That(NetworkText.Print(Term(mapping, candidates[0])), Is.EqualTo("v1 = And(v0, 0xF0); v2 = ShiftRightLogical(v1, 4)"));
    Assert.That(NetworkEvaluator.Evaluate(Term(mapping, candidates[0]), 0xB4), Is.EqualTo(new BigInteger(0x0B)));
  }

  // 3, 4, 5 - equivalence classes

  [Test]
  public void InPlaceLeftAndRight_AreSeparateCandidatesInThatOrder() {
    Assert.That(Summary(Candidates("8:[0,0,?,?,?,?,7,7]")), Is.EqualTo(new[] { "mask 0x81 1", "left 1 0x02 2", "right 1 0x40 2" }));
  }

  [Test]
  public void AReversal_DecomposesIntoSingleBitShifts() {
    Assert.That(Summary(Candidates("8:[7,6,5,4,3,2,1,0]")), Is.EqualTo(new[] {
      "left 1 0x10 2", "left 3 0x20 2", "left 5 0x40 2", "left 7 0x80 2",
      "right 1 0x08 2", "right 3 0x04 2", "right 5 0x02 2", "right 7 0x01 2"
    }));
  }

  [Test]
  public void AWrapAroundRoute_IsNotOneShift() {
    var candidates = Candidates("8:[7,0,1,2,3,4,5,6]");

    Assert.That(candidates.Select(candidate => candidate.Routed), Has.None.EqualTo(new BigInteger(0xFF)));
    Assert.That(Summary(candidates), Is.EqualTo(new[] { "left 1 0xFE 2", "right 7 0x01 2" }));
  }

  [Test]
  public void AnInvertedSource_CountsAsItsSource_AndTheInversionIsLeftToTheAssembly() {
    var mapping = BitMapping.Parse("8:[?,~0,?,?,?,?,?,?]");
    var candidates = Candidates(mapping);

    Assert.That(Summary(candidates), Is.EqualTo(new[] { "left 1 0x02 2" }));
    Assert.That(NetworkEvaluator.Evaluate(Term(mapping, candidates[0]), 0x01), Is.EqualTo(new BigInteger(0x02)));
    Assert.That(NetworkEvaluator.Evaluate(Assembled(mapping), 0x01) & 0x02, Is.EqualTo(BigInteger.Zero));
  }

  [Test]
  public void ConstantsAndDontCares_AreNoCandidate() {
    Assert.That(Candidates("8:[=1,?,=0,?,?,?,?,?]"), Is.Empty);
  }

  [Test]
  public void OnlyRemainingOutputs_AreRouted() {
    var mapping = BitMapping.Parse("8:[0,1,2,3,0,1,2,3]");

    Assert.That(Summary(Candidates(mapping, remaining: 0x3C)), Is.EqualTo(new[] { "mask 0x0C 1", "left 4 0x30 2" }));
    Assert.That(Candidates(mapping, remaining: 0), Is.Empty);
  }

  // 6 - BitPerm parity

  private static IEnumerable<TestCaseData> BitPermRoutings() {
    var path = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "permutation", "prim-shift", "bitperm-routings.json");
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    foreach (var routing in document.RootElement.GetProperty("routings").EnumerateObject()) {
      string[] Found(string side) => [.. routing.Value.GetProperty(side).EnumerateArray().Select(found
        => $"{side} {found.GetProperty("amount").GetInt32().ToString(CultureInfo.InvariantCulture)} {NetworkText.Hex(BigInteger.Parse("0" + found.GetProperty("routed").GetString()![2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture))}")];
      yield return new TestCaseData(routing.Name, routing.Value.GetProperty("width").GetInt32(), Found("left").Concat(Found("right")).ToArray()).SetName($"TheShiftCandidates_AreBitPerms({routing.Name})");
    }
  }

  [TestCaseSource(nameof(BitPermRoutings))]
  public void TheShiftCandidates_AreBitPerms(string name, int width, string[] expected) {
    using var stream = File.OpenRead(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "bitperm", "mappings", name + ".json"));
    var mapping = BitPermState.Read(stream, name);
    var candidates = Candidates(mapping).Where(candidate => candidate.Description != "mask");

    Assert.That(mapping.OutputWidth, Is.EqualTo(width));
    Assert.That(candidates.Select(candidate => $"{candidate.Description} {NetworkText.Hex(candidate.Routed)}"), Is.EqualTo(expected));
  }

  [Test]
  public void TheParityFixture_CoversTheNineteenTestRouteMaps() {
    Assert.That(BitPermRoutings().Count(), Is.EqualTo(19));
  }

  // 7 - smallest and largest amount

  [TestCase("8:[?,0,?,?,?,?,?,?]", "left 1 0x02 2")]
  [TestCase("8:[?,?,?,?,?,?,?,0]", "left 7 0x80 2")]
  [TestCase("8:[7,?,?,?,?,?,?,?]", "right 7 0x01 2")]
  public void TheAmount_RunsFromOneToOneBelowTheWidth(string mapping, string candidate) {
    Assert.That(Summary(Candidates(mapping)), Is.EqualTo(new[] { candidate }));
  }

  // 8 - mask elision

  [Test]
  public void AMaskOfAllOnes_DisappearsAndAPartialMaskStays() {
    var identity = BitMapping.Identity(8);
    var kept = BitMapping.Parse("8:[=0,=0,=0,=0,0,1,2,3]");

    Assert.That(Term(identity, Candidates(identity).Single()).Steps, Is.Empty);
    Assert.That(Assembled(identity).Steps, Is.Empty);
    Assert.That(NetworkText.Print(Term(kept, Candidates(kept).Single())), Is.EqualTo("v1 = And(v0, 0x0F); v2 = ShiftLeft(v1, 4)"));
  }

  // 9 - width 1, 64 and 128

  [Test]
  public void WidthOne_HasOnlyTheMask() {
    Assert.That(Summary(Candidates("1:[0]")), Is.EqualTo(new[] { "mask 0x01 1" }));
    Assert.That(_shift.Supports(1), Is.True);
    Assert.That(_shift.Supports(0), Is.False);
  }

  [TestCase(64)]
  [TestCase(128)]
  public void TheTopBitOfAWideValue_IsALeftShiftByOneBelowTheWidth(int width) {
    var outputs = Enumerable.Repeat(BitSource.DontCare, width).ToArray();
    outputs[width - 1] = BitSource.From(0);
    var mapping = BitMapping.Create(width, outputs);
    var candidates = Candidates(mapping);

    Assert.That(candidates.Select(candidate => candidate.Description), Is.EqualTo(new[] { $"left {width - 1}" }));
    Assert.That(NetworkEvaluator.Evaluate(Term(mapping, candidates[0]), 1), Is.EqualTo(BigInteger.One << (width - 1)));
  }

  [Test]
  public void ANonSquareMapping_IsRoutedAtTheLargerWidth() {
    var widened = BitMapping.Create(4, [BitSource.DontCare, BitSource.DontCare, BitSource.DontCare, BitSource.DontCare, BitSource.From(0), BitSource.From(1), BitSource.From(2), BitSource.From(3)]);
    var narrowed = BitMapping.Create(8, [BitSource.From(4), BitSource.From(5), BitSource.From(6), BitSource.From(7)]);

    Assert.That(Summary(Candidates(widened)), Is.EqualTo(new[] { "left 4 0xF0 2" }));
    Assert.That(NetworkEvaluator.Evaluate(Assembled(widened), 0xB), Is.EqualTo(new BigInteger(0xB0)));
    Assert.That(Summary(Candidates(narrowed)), Is.EqualTo(new[] { "right 4 0x0F 2" }));
    Assert.That(NetworkEvaluator.Evaluate(Assembled(narrowed), 0xB4), Is.EqualTo(new BigInteger(0x0B)));
  }

  // 10, 11 - exceptions

  [TestCase("v1 = ShiftLeft(v0, 0)", "PLY0810: network step 1 (ShiftLeft): amount 0 is outside 1..7")]
  [TestCase("v1 = ShiftLeft(v0, 8)", "PLY0810: network step 1 (ShiftLeft): amount 8 is outside 1..7")]
  [TestCase("v1 = ShiftRightLogical(v0, 8)", "PLY0810: network step 1 (ShiftRightLogical): amount 8 is outside 1..7")]
  public void AHandBuiltShiftOutsideTheWidth_IsPly0810(string text, string expected) {
    var diagnostic = NetworkVerifier.Check(NetworkText.Parse(text, 8, 8)).Single();

    Assert.That($"{diagnostic.Code}: {diagnostic.Message}", Is.EqualTo(expected));
  }

  [Test]
  public void ATableWithoutShift_GetsOnlyTheMask() {
    var costs = new PrimitiveCostTable("synthetic", new Dictionary<string, long>(StringComparer.Ordinal) { ["and"] = 3 });

    Assert.That(Summary(Candidates("8:[0,0,?,?,?,?,7,7]", costs)), Is.EqualTo(new[] { "mask 0x81 3" }));
  }

  [Test]
  public void TheCosts_ComeFromTheTable() {
    Assert.That(Summary(Candidates("8:[0,0,?,?,?,?,?,?]", Costs("bitperm-6502"))), Is.EqualTo(new[] { "mask 0x01 2", "left 1 0x02 4" }));
  }

  [Test]
  public void TheIdentityAndOps_AreThoseOfTheShiftPrimitive() {
    Assert.That((_shift.Id, ShiftMaskPrimitive.Name), Is.EqualTo(("shift", "shift")));
    Assert.That(_shift.Ops, Is.EqualTo(new[] { NetworkOp.And, NetworkOp.ShiftLeft, NetworkOp.ShiftRightLogical }));
    Assert.That(new PrimitiveRegistry().Register(_shift).Require("shift", 8, _modern), Is.SameAs(_shift));
    Assert.Throws<ArgumentNullException>(() => _shift.FindRoutings(null!).ToList());
  }

  // Measurement - every candidate keeps the term contract, and the assembled network equals the mapping

  private static BitMapping Random(Random random, int width) {
    var outputs = new BitSource[width];
    for (var output = 0; output < width; ++output)
      outputs[output] = random.Next(8) switch {
        0 => BitSource.DontCare,
        1 => BitSource.Zero,
        2 => BitSource.One,
        3 => BitSource.Not(random.Next(width)),
        _ => BitSource.From(random.Next(width))
      };
    return BitMapping.Create(width, outputs);
  }

  [Test, Category("Slow")]
  public void EveryEightBitMapping_IsComputedByItsCandidates_ForEveryInput() {
    var random = new Random(539);
    for (var round = 0; round < 40; ++round) {
      var mapping = Random(random, 8);
      var network = Assembled(mapping);
      for (var input = 0; input < 256; ++input) {
        var actual = NetworkEvaluator.Evaluate(network, input);
        Assert.That(MappingEvaluator.AgreesOnRequired(mapping, input, actual), Is.True, $"{mapping} at {input}");
        Assert.That(Interpret(network, input), Is.EqualTo(actual), $"{mapping} lowered at {input}");
      }
    }
  }

  [TestCase(16)]
  [TestCase(32)]
  [TestCase(64)]
  [Category("Slow")]
  public void AWideMapping_IsComputedByItsCandidates_OnSeededInputs(int width) {
    var random = new Random(width);
    var mapping = Random(random, width);
    var network = Assembled(mapping);
    var bytes = new byte[width / 8];
    for (var round = 0; round < 10_000; ++round) {
      random.NextBytes(bytes);
      var input = new BigInteger(bytes, isUnsigned: true);
      var actual = NetworkEvaluator.Evaluate(network, input);
      Assert.That(MappingEvaluator.AgreesOnRequired(mapping, input, actual), Is.True, $"{mapping} at {input}");
      Assert.That(Interpret(network, input), Is.EqualTo(actual), $"{mapping} lowered at {input}");
    }
  }

}
