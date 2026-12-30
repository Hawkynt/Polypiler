using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Intrinsics;
using Polypiler.Core.Legalize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Helpers.Support;

namespace Polypiler.Tests.Intrinsics;

/// <summary>
/// <c>Interleave</c>, <c>Deinterleave</c> and their pairwise forms (#102): the rows of the test design
/// on the evaluator, the helper of the library, the decomposition into parallel deposits and extracts
/// and a group-by-group loop on <see cref="BigInteger"/>, exhaustively for halves of 8 bits and on
/// 100 000 pairs from seed 257 for the wider ones. The IR has no integers of 128 bits, so there is no
/// interleave of two 64-bit halves; and it has no tuples, so a deinterleave packs its two halves into
/// one value of its operand type, the even groups below the odd ones.
/// </summary>
[TestFixture]
public sealed class InterleaveTests {

  private const int Seed = 257;
  private const int Draws = 100_000;
  private static readonly int[] _groups = [1, 2, 4, 8, 16, 32];

  private static readonly Lazy<IIntrinsicRegistry> _registry = new(() => IntrinsicCatalog.Build(
    new[] { "interleave", "deinterleave", "pairwiseinterleave", "pairwisedeinterleave", "parallelbitdeposit", "parallelbitextract" }
      .Select(name => ContractConformanceTests.Read(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "intrinsics", "shuffle", name + ".yaml")))));

  // ---------------------------------------------------------------- the oracle

  /// <summary>The interleave as the issue defines it, one group at a time on <see cref="BigInteger"/>.</summary>
  private static ulong Woven(ulong a, ulong b, int width, int group) {
    BigInteger result = 0, ones = (BigInteger.One << group) - 1;
    for (var j = 0; j < width / group; ++j) {
      result |= ((new BigInteger(a) >> (j * group)) & ones) << (2 * j * group);
      result |= ((new BigInteger(b) >> (j * group)) & ones) << ((2 * j + 1) * group);
    }

    return (ulong)result;
  }

  /// <summary>The pair whose interleave is the value, one group at a time on <see cref="BigInteger"/>.</summary>
  private static (ulong Even, ulong Odd) Unwoven(ulong x, int width, int group) {
    BigInteger even = 0, odd = 0, ones = (BigInteger.One << group) - 1;
    for (var j = 0; j < width / group; ++j) {
      even |= ((new BigInteger(x) >> (2 * j * group)) & ones) << (j * group);
      odd |= ((new BigInteger(x) >> ((2 * j + 1) * group)) & ones) << (j * group);
    }

    return ((ulong)even, (ulong)odd);
  }

  // ---------------------------------------------------------------- the implementations

  private static IrType Half(int width) => width switch { 8 => IrType.U8, 16 => IrType.U16, _ => IrType.U32 };

  private static IrType Whole(int width) => width switch { 8 => IrType.U16, 16 => IrType.U32, _ => IrType.U64 };

  private static ulong Ones(int width) => width == 64 ? ulong.MaxValue : (1UL << width) - 1;

  private static ulong Evaluated(ulong a, ulong b, int width, int group)
    => unchecked((ulong)IntegerOperations.Interleave(Half(width), (long)a, (long)b, group)) & Ones(2 * width);

  private static ulong Separated(ulong x, int width, int group)
    => unchecked((ulong)IntegerOperations.Deinterleave(Whole(width), (long)x, group)) & Ones(2 * width);

  private static ulong Packed((ulong Even, ulong Odd) pair, int width) => pair.Even | (pair.Odd << width);

  /// <summary>A function of the halves that interleaves them with a constant group size, or deinterleaves its one operand.</summary>
  private static IrModule Constant(IrIntrinsicOp op, int width, int group) {
    var pairwise = op is IrIntrinsicOp.PairwiseInterleave or IrIntrinsicOp.PairwiseDeinterleave;
    var interleaves = op is IrIntrinsicOp.Interleave or IrIntrinsicOp.PairwiseInterleave;
    var operand = interleaves ? Half(width) : Whole(width);
    var parameters = (interleaves ? new[] { "a", "b" } : ["x"]).Select(name => new IrLocal(name, operand)).ToList();
    var node = new IrIntrinsic(op, Whole(width), [.. parameters.Select(parameter => (IrExpr)new IrLocalRef(parameter)), .. pairwise ? Array.Empty<IrExpr>() : [new IrConst(IrType.I32, group)]]);
    return new IrModule("Interleaves", [new IrFunction("F", true, node.Type, parameters, [], new IrBlock([new IrReturn(node)]))]);
  }

  /// <summary>The module with the nodes of an operation replaced by their decomposition, nothing else.</summary>
  private static IrModule Expanded(IrModule module, IrIntrinsicOp op)
    => ExpandIntrinsics.Run(module, _registry.Value, node => node.Op == op, () => HelperHarness.Library);

  private static ulong Called(IrModule module, IrType type, params object[] arguments)
    => Convert.ToUInt64(IrInterpreter.Call(module, "F", arguments), CultureInfo.InvariantCulture) & Ones(type.Bits);

  private static object Host(IrType type, ulong pattern) => HelperHarness.Host(type, unchecked((long)pattern));

  private static IReadOnlyList<IrIntrinsic> Intrinsics(IrModule module)
    => [.. module.Functions.Where(function => function.Name == "F").SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>()];

  // ---------------------------------------------------------------- test design 1 to 4, the scenarios

  /// <summary>Test design 1 to 4 and the scenario "Interleaving two halves", with <c>g = w</c> the concatenation.</summary>
  [TestCase(8, 1, 0xFFUL, 0x00UL, 0x5555UL)]
  [TestCase(8, 1, 0x00UL, 0xFFUL, 0xAAAAUL)]
  [TestCase(8, 1, 0x0FUL, 0x33UL, 0x0A5FUL)]
  [TestCase(8, 2, 0x12UL, 0x34UL, 0x0D42UL)]
  [TestCase(8, 8, 0x12UL, 0x34UL, 0x3412UL)]
  [TestCase(16, 8, 0x1234UL, 0xABCDUL, 0xAB12CD34UL)]
  [TestCase(32, 32, 0x12345678UL, 0x9ABCDEF0UL, 0x9ABCDEF012345678UL)]
  public void Interleave_GivesTheEvenGroupsToA(int width, int group, ulong a, ulong b, ulong expected) {
    Assert.That(Woven(a, b, width, group), Is.EqualTo(expected), "oracle");
    Assert.That(Evaluated(a, b, width, group), Is.EqualTo(expected), "evaluator");
    Assert.That(HelperOperations.Interleave64(a, b, group, width), Is.EqualTo(expected), "helper");
    var module = Constant(IrIntrinsicOp.Interleave, width, group);
    Assert.That(Called(module, Whole(width), Host(Half(width), a), Host(Half(width), b)), Is.EqualTo(expected), "interpreter");
    Assert.That(Called(Expanded(module, IrIntrinsicOp.Interleave), Whole(width), Host(Half(width), a), Host(Half(width), b)), Is.EqualTo(expected), "decomposition");
  }

  /// <summary>The scenario "Deinterleaving returns the even groups first": the even groups in the lower half, the odd ones above.</summary>
  [TestCase(8, 1, 0x0F5AUL, 0x3CUL, 0x33UL)]
  [TestCase(8, 1, 0x0A5FUL, 0x0FUL, 0x33UL)]
  [TestCase(8, 2, 0x1E4CUL, 0x60UL, 0x37UL)]
  [TestCase(16, 8, 0xAB12CD34UL, 0x1234UL, 0xABCDUL)]
  [TestCase(32, 16, 0x9ABC1234DEF05678UL, 0x12345678UL, 0x9ABCDEF0UL)]
  public void Deinterleave_GivesTheEvenGroupsFirst(int width, int group, ulong x, ulong a, ulong b) {
    var expected = a | (b << width);
    Assert.That(Unwoven(x, width, group), Is.EqualTo((a, b)), "oracle");
    Assert.That(Separated(x, width, group), Is.EqualTo(expected), "evaluator");
    Assert.That(HelperOperations.Deinterleave64(x, group, width), Is.EqualTo(expected), "helper");
    var module = Constant(IrIntrinsicOp.Deinterleave, width, group);
    Assert.That(Called(module, Whole(width), Host(Whole(width), x)), Is.EqualTo(expected), "interpreter");
    Assert.That(Called(Expanded(module, IrIntrinsicOp.Deinterleave), Whole(width), Host(Whole(width), x)), Is.EqualTo(expected), "decomposition");
  }

  /// <summary>Test design 4: <c>g = w</c> is <c>b·256 + a</c> for every pair of bytes.</summary>
  [Test]
  public void GroupOfTheWholeWidth_Concatenates() {
    var mismatches = 0;
    for (var a = 0UL; a < 256; ++a)
      for (var b = 0UL; b < 256; ++b)
        if (Evaluated(a, b, 8, 8) != b * 256 + a || HelperOperations.Interleave64(a, b, 8, 8) != b * 256 + a)
          ++mismatches;

    Assert.That(mismatches, Is.Zero);
  }

  /// <summary>The scenario "The fallback lowers to parallel deposit with constant masks": the masks, and both versions on all 65 536 pairs.</summary>
  [Test]
  public void TheFallback_DepositsUnderConstantMasks() {
    var module = Constant(IrIntrinsicOp.Interleave, 8, 1);
    var expanded = Expanded(module, IrIntrinsicOp.Interleave);
    Assert.That(IrVerifier.Verify(expanded), Is.Empty);
    var deposits = Intrinsics(expanded).Where(node => node.Op == IrIntrinsicOp.ParallelBitDeposit).ToList();
    Assert.That(deposits.Select(node => (node.Type, ((IrConst)node.Arguments[1]).Value)), Is.EquivalentTo(new[] { (IrType.U16, 0x5555L), (IrType.U16, 0xAAAAL) }));
    Assert.That(Intrinsics(expanded).Any(node => node.Op == IrIntrinsicOp.Interleave), Is.False);

    var mismatches = 0;
    for (var a = 0; a < 256; ++a)
      for (var b = 0; b < 256; ++b)
        if (Called(module, IrType.U16, (byte)a, (byte)b) != Called(expanded, IrType.U16, (byte)a, (byte)b))
          ++mismatches;

    TestContext.Out.WriteLine($"Interleave.u8[g=1]: 65536 pairs, {mismatches} mismatches");
    Assert.That(mismatches, Is.Zero);
  }

  /// <summary>Deinterleave lowers to the extracts of the same masks.</summary>
  [Test]
  public void TheDeinterleaveFallback_ExtractsUnderConstantMasks() {
    var expanded = Expanded(Constant(IrIntrinsicOp.Deinterleave, 8, 1), IrIntrinsicOp.Deinterleave);
    Assert.That(IrVerifier.Verify(expanded), Is.Empty);
    Assert.That(Intrinsics(expanded).Where(node => node.Op == IrIntrinsicOp.ParallelBitExtract).Select(node => ((IrConst)node.Arguments[1]).Value),
      Is.EquivalentTo(new[] { 0x5555L, 0xAAAAL }));
  }

  // ---------------------------------------------------------------- test design 4, 5, 10, 11: refusals

  /// <summary>Test design 4 and 5 and the scenario "A group size that does not divide the width is refused".</summary>
  [TestCase("Interleave", "u8", 16, "intrinsic 'Interleave': attribute 'g' = 16 is outside the divisors of 8")]
  [TestCase("Interleave", "u8", 3, "intrinsic 'Interleave': attribute 'g' = 3 is outside the divisors of 8")]
  [TestCase("Interleave", "u32", 64, "intrinsic 'Interleave': attribute 'g' = 64 is outside [1, 32]")]
  [TestCase("Interleave", "u16", 0, "intrinsic 'Interleave': attribute 'g' = 0 is outside [1, 32]")]
  [TestCase("Deinterleave", "u16", 16, "intrinsic 'Deinterleave': attribute 'g' = 16 is outside the divisors of 8")]
  [TestCase("Deinterleave", "u64", 6, "intrinsic 'Deinterleave': attribute 'g' = 6 is outside the divisors of 32")]
  public void GroupSizes_ThatDoNotDivide_AreRefused(string name, string operand, int group, string message) {
    var op = Enum.Parse<IrIntrinsicOp>(name);
    var type = BitPermutationTests.TypeOf(operand);
    var interleaves = op == IrIntrinsicOp.Interleave;
    var node = new IrIntrinsic(op, interleaves ? Whole(type.Bits) : type,
      [.. Enumerable.Repeat<IrExpr>(new IrLocalRef(new IrLocal("x", type)), interleaves ? 2 : 1), new IrConst(IrType.I32, group)]);
    var problem = _registry.Value.Get(IntrinsicId.Of(op)).Check(node);
    Assert.That((problem?.Code, problem?.Message), Is.EqualTo(((string?)"PLY0255", (string?)message)));

    // The IR's own verifier refuses the constant too, with the same words.
    var module = new IrModule("M", [new IrFunction("F", true, node.Type, [new IrLocal("x", type)], [], new IrBlock([new IrReturn(node)]))]);
    Assert.That(IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message), Has.Some.Contains(message[(message.IndexOf(':', StringComparison.Ordinal) + 2)..]));
  }

  /// <summary>Test design 10 and 11 and the scenario "Signed operands are refused".</summary>
  [TestCase("i8", "u8", "intrinsic 'Interleave' does not admit i8 as operand 0")]
  [TestCase("u8", "i8", "intrinsic 'Interleave' does not admit i8 as operand 1")]
  [TestCase("u8", "u16", "intrinsic 'Interleave' does not admit u16 as operand 1")]
  [TestCase("f32", "f32", "intrinsic 'Interleave' does not admit f32 as operand 0")]
  public void SignedOrMixedOperands_AreRefused(string first, string second, string message) {
    var node = new IrIntrinsic(IrIntrinsicOp.Interleave, IrType.U16,
      [new IrLocalRef(new IrLocal("a", BitPermutationTests.TypeOf(first))), new IrLocalRef(new IrLocal("b", BitPermutationTests.TypeOf(second))), new IrConst(IrType.I32, 1)]);
    var problem = _registry.Value.Get(new("Interleave")).Check(node);
    Assert.That((problem?.Code, problem?.Message), Is.EqualTo(((string?)"PLY0252", (string?)message)));
  }

  /// <summary>A group size that is no constant is refused by the contract; the IR traps on a wrong one when it runs.</summary>
  [Test]
  public void AVariableGroupSize_IsRefusedByTheContractAndTrapsWhenWrong() {
    var module = HelperHarness.Module(IrIntrinsicOp.Interleave, IrType.U16, [IrType.U8, IrType.U8, IrType.I32]);
    var node = (IrIntrinsic)((IrReturn)module.Functions[0].Body.Statements[0]).Value!;
    Assert.That(_registry.Value.Get(new("Interleave")).Check(node)?.Code, Is.EqualTo("PLY0252"));
    foreach (var group in new[] { 0, 3, 16, -1 }) {
      Assert.That(() => IntegerOperations.Interleave(IrType.U8, 1, 2, group), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.InvalidOperation));
      Assert.That(() => HelperOperations.Interleave64(1, 2, group, 8), Throws.TypeOf<ArithmeticException>());
      Assert.That(() => HelperOperations.Deinterleave64(1, group, 8), Throws.TypeOf<ArithmeticException>());
      var interpreted = HelperHarness.Outcome(module, [(byte)1, (byte)2, group]);
      Assert.That(interpreted, Does.StartWith("throws"));
      Assert.That(HelperHarness.Outcome(HelperHarness.Legalized(module), [(byte)1, (byte)2, group]), Is.EqualTo(interpreted));
    }
  }

  // ---------------------------------------------------------------- test design 6 to 9: equivalence

  /// <summary>Test design 9 and the exhaustive measurement: every pair of bytes at g = 1, 2, 4 and 8, both directions, evaluator, helper, decomposition and oracle.</summary>
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(4)]
  [TestCase(8)]
  public void EightBitHalves_AgreeExhaustively(int group) {
    var interleave = Expanded(Constant(IrIntrinsicOp.Interleave, 8, group), IrIntrinsicOp.Interleave);
    var deinterleave = Expanded(Constant(IrIntrinsicOp.Deinterleave, 8, group), IrIntrinsicOp.Deinterleave);
    var mismatches = 0;
    for (var a = 0UL; a < 256; ++a)
      for (var b = 0UL; b < 256; ++b) {
        var x = Woven(a, b, 8, group);
        var packed = a | (b << 8);
        if (Unwoven(x, 8, group) != (a, b))
          ++mismatches;
        if (Evaluated(a, b, 8, group) != x || HelperOperations.Interleave64(a, b, group, 8) != x || Called(interleave, IrType.U16, (byte)a, (byte)b) != x)
          ++mismatches;
        if (Separated(x, 8, group) != packed || HelperOperations.Deinterleave64(x, group, 8) != packed || Called(deinterleave, IrType.U16, (ushort)x) != packed)
          ++mismatches;
      }

    TestContext.Out.WriteLine($"8-bit halves, g = {group}: 65536 pairs, both directions, {mismatches} mismatches");
    Assert.That(mismatches, Is.Zero);
  }

  private static IEnumerable<TestCaseData> WideGroups()
    => from width in new[] { 16, 32 } from @group in _groups where @group <= width select new TestCaseData(width, @group);

  /// <summary>
  /// Test design 6, 7 and 9 and the randomized measurement: 100 000 pairs from seed 257 per width and
  /// group size, both directions, evaluator, helper and oracle, and the round trip.
  /// </summary>
  [TestCaseSource(nameof(WideGroups))]
  public void WideHalves_AgreeOnSeededPairs(int width, int group) {
    var random = new Random(Seed);
    var mismatches = 0;
    for (var draw = 0; draw < Draws; ++draw) {
      var a = (ulong)random.NextInt64() & Ones(width);
      var b = (ulong)random.NextInt64() & Ones(width);
      var x = Woven(a, b, width, group);
      if (Evaluated(a, b, width, group) != x || HelperOperations.Interleave64(a, b, group, width) != x)
        ++mismatches;
      if (Unwoven(x, width, group) != (a, b) || Separated(x, width, group) != Packed((a, b), width) || HelperOperations.Deinterleave64(x, group, width) != Packed((a, b), width))
        ++mismatches;
    }

    TestContext.Out.WriteLine($"{width}-bit halves, g = {group}: {Draws} pairs from seed {Seed}, both directions, {mismatches} mismatches");
    Assert.That(mismatches, Is.Zero);
  }

  /// <summary>The decomposition at the wider halves: 1 000 seeded pairs per group size through the interpreter.</summary>
  [TestCaseSource(nameof(WideGroups))]
  public void WideHalves_DecomposeAlike(int width, int group) {
    var interleave = Expanded(Constant(IrIntrinsicOp.Interleave, width, group), IrIntrinsicOp.Interleave);
    var deinterleave = Expanded(Constant(IrIntrinsicOp.Deinterleave, width, group), IrIntrinsicOp.Deinterleave);
    var random = new Random(Seed);
    for (var draw = 0; draw < 1000; ++draw) {
      var a = (ulong)random.NextInt64() & Ones(width);
      var b = (ulong)random.NextInt64() & Ones(width);
      var x = Woven(a, b, width, group);
      Assert.That(Called(interleave, Whole(width), Host(Half(width), a), Host(Half(width), b)), Is.EqualTo(x));
      Assert.That(Called(deinterleave, Whole(width), Host(Whole(width), x)), Is.EqualTo(Packed((a, b), width)));
    }
  }

  /// <summary>Test design 8: the pairwise forms are the group size 2, on every width and through every implementation.</summary>
  [TestCase(8)]
  [TestCase(16)]
  [TestCase(32)]
  public void PairwiseForms_AreTheGroupSizeTwo(int width) {
    var random = new Random(Seed);
    var pairwise = Constant(IrIntrinsicOp.PairwiseInterleave, width, 2);
    var unpaired = Constant(IrIntrinsicOp.PairwiseDeinterleave, width, 2);
    var (pairwiseExpanded, unpairedExpanded) = (Expanded(pairwise, IrIntrinsicOp.PairwiseInterleave), Expanded(unpaired, IrIntrinsicOp.PairwiseDeinterleave));
    for (var draw = 0; draw < 1000; ++draw) {
      var a = (ulong)random.NextInt64() & Ones(width);
      var b = (ulong)random.NextInt64() & Ones(width);
      var x = Evaluated(a, b, width, 2);
      foreach (var module in new[] { pairwise, pairwiseExpanded, HelperHarness.Legalized(pairwise) })
        Assert.That(Called(module, Whole(width), Host(Half(width), a), Host(Half(width), b)), Is.EqualTo(x));
      foreach (var module in new[] { unpaired, unpairedExpanded, HelperHarness.Legalized(unpaired) })
        Assert.That(Called(module, Whole(width), Host(Whole(width), x)), Is.EqualTo(Separated(x, width, 2)));
    }
  }

  // ---------------------------------------------------------------- the vectors

  /// <summary>
  /// Every vector of <c>tests/fixtures/intrinsics/permute/interleave.vectors.json</c> on the evaluator, the
  /// helper and the decomposition, and the contract partitions: every operation, width and group size
  /// has vectors.
  /// </summary>
  [Test]
  public void TheVectors_AreWhatEveryImplementationGives() {
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "intrinsics", "permute", "interleave.vectors.json")));
    var partitions = new HashSet<string>(StringComparer.Ordinal);
    var count = 0;
    foreach (var vector in document.RootElement.GetProperty("vectors").EnumerateArray()) {
      var name = vector.GetProperty("name").GetString()!;
      var form = name[..name.IndexOf('#', StringComparison.Ordinal)];
      partitions.Add(form);
      var op = Enum.Parse<IrIntrinsicOp>(form[..form.IndexOf('.', StringComparison.Ordinal)]);
      var args = vector.GetProperty("input").GetProperty("args").EnumerateArray().ToList();
      var interleaves = op is IrIntrinsicOp.Interleave or IrIntrinsicOp.PairwiseInterleave;
      var group = op is IrIntrinsicOp.Interleave or IrIntrinsicOp.Deinterleave ? args[^1].GetInt32() : 2;
      var operand = BitPermutationTests.TypeOf(form[(form.IndexOf('.', StringComparison.Ordinal) + 1)..].Split('[')[0]);
      var width = interleaves ? operand.Bits : operand.Bits / 2;
      var module = Constant(op, width, group);
      var expanded = Expanded(module, op);
      var legalized = HelperHarness.Legalized(module);
      if (interleaves) {
        var (a, b) = (Hex(args[0]), Hex(args[1]));
        var expected = Hex(vector.GetProperty("expected").GetProperty("value"));
        Assert.That(Evaluated(a, b, width, group), Is.EqualTo(expected), name);
        Assert.That(HelperOperations.Interleave64(a, b, group, width), Is.EqualTo(expected), name);
        foreach (var version in new[] { expanded, legalized })
          Assert.That(Called(version, Whole(width), Host(Half(width), a), Host(Half(width), b)), Is.EqualTo(expected), name);
      } else {
        var x = Hex(args[0]);
        var pair = vector.GetProperty("expected").GetProperty("value").EnumerateArray().Select(Hex).ToList();
        var expected = pair[0] | (pair[1] << width);
        Assert.That(Separated(x, width, group), Is.EqualTo(expected), name);
        Assert.That(HelperOperations.Deinterleave64(x, group, width), Is.EqualTo(expected), name);
        foreach (var version in new[] { expanded, legalized })
          Assert.That(Called(version, Whole(width), Host(Whole(width), x)), Is.EqualTo(expected), name);
      }

      ++count;
    }

    var wanted = new List<string>();
    foreach (var width in new[] { 8, 16, 32 }) {
      foreach (var @group in _groups.Where(@group => @group <= width))
        wanted.AddRange([$"Interleave.u{width}[g={@group}]", $"Deinterleave.u{2 * width}[g={@group}]"]);
    }

    foreach (var width in new[] { 8, 16, 32 })
      wanted.AddRange([$"PairwiseInterleave.u{width}", $"PairwiseDeinterleave.u{2 * width}"]);
    TestContext.Out.WriteLine($"{count} vectors, {partitions.Count} of {wanted.Count} partitions");
    Assert.That(partitions, Is.EquivalentTo(wanted));
  }

  private static ulong Hex(JsonElement element) => ulong.Parse(element.GetString()![2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

}
