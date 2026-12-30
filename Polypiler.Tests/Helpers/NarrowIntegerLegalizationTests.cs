using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Tests.Helpers.Support;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Helpers;

/// <summary>
/// The legalization of #2233 into narrow limbs (<see cref="NarrowIntegerLibrary"/>, ADR 0303): every
/// operation on integers of 32 and 64 bits, legalized into the calls of the runtime library at the limb
/// widths 8 and 4, computes in the interpreter what the operation computes - the value, or the class of
/// the trap - and the legalized module, the library it carries included, computes on bytes alone.
/// </summary>
[TestFixture]
public sealed class NarrowIntegerLegalizationTests {

  private static readonly int[] _widths = [8, 4];

  private static readonly IrType[] _wide = [IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  private static readonly long[] _edges = [0, 1, -1, 2, 7, -10, 0x7F, 0x80, 0x100, int.MaxValue, int.MinValue, 0x1_0000_0001, long.MinValue, long.MaxValue];

  private static readonly IrBinaryOp[] _binary = [
    IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.Divide, IrBinaryOp.Remainder,
    IrBinaryOp.AddChecked, IrBinaryOp.SubtractChecked, IrBinaryOp.MultiplyChecked,
    IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor,
    IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual
  ];

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  private static IEnumerable<TestCaseData> Binaries()
    => from op in _binary
       from type in _wide
       from width in _widths
       select new TestCaseData(op, type, width).SetArgDisplayNames(op.ToString(), type.ToString(), width.ToString(System.Globalization.CultureInfo.InvariantCulture));

  private static IEnumerable<TestCaseData> Conversions()
    => from source in _integers
       from target in _integers
       where source != target && (source.Bits >= 32 || target.Bits >= 32)
       from contract in new[] { IrConversion.Wrap, IrConversion.Trap }
       select new TestCaseData(source, target, contract).SetArgDisplayNames(source.ToString(), target.ToString(), contract.ToString());

  /// <summary>
  /// Every operator at every width on every pair of the edge values. Interpreting the helpers of 64-bit
  /// division on 196 pairs takes minutes under the coverage collector, which runs the slice below.
  /// </summary>
  [TestCaseSource(nameof(Binaries)), Category("Slow"), Category("Exhaustive")]
  public void Operator_ComputesWhatTheOperationComputes(IrBinaryOp op, IrType type, int width) {
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var node = new IrBinary(op, new IrLocalRef(a), new IrLocalRef(b));
    Agree(Function(node.Type, [a, b], node), Pairs(type), width);
  }

  private static readonly long[] _slice = [0, 1, -1, 0x80, int.MinValue, long.MinValue];

  /// <summary>The slice of the fast tier: every operator and type at one width, on the pairs of six edge values.</summary>
  private static IEnumerable<TestCaseData> BinarySlice()
    => from op in _binary
       from type in _wide
       let width = type.Kind is IrTypeKind.I32 or IrTypeKind.U64 ? 4 : 8
       select new TestCaseData(op, type, width).SetArgDisplayNames(op.ToString(), type.ToString(), width.ToString(System.Globalization.CultureInfo.InvariantCulture));

  [TestCaseSource(nameof(BinarySlice))]
  public void Operator_ComputesWhatTheOperationComputesOnASlice(IrBinaryOp op, IrType type, int width) {
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var node = new IrBinary(op, new IrLocalRef(a), new IrLocalRef(b));
    var values = _slice.Select(value => HelperHarness.Host(type, value)).Distinct().ToList();
    Agree(Function(node.Type, [a, b], node), from left in values from right in values select new[] { left, right }, width);
  }

  [Test]
  public void Shift_ComputesWhatTheOperationComputes([Values(IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight, IrBinaryOp.ShiftRightLogical)] IrBinaryOp op, [ValueSource(nameof(_wide))] IrType type, [ValueSource(nameof(_widths))] int width) {
    var (a, count) = (new IrLocal("a", type), new IrLocal("count", IrType.I32));
    var module = Function(type, [a, count], new IrBinary(op, new IrLocalRef(a), new IrLocalRef(count)));
    int[] counts = [0, 1, width - 1, width, 31, 32, 33, 63, 64, -1, 300];
    Agree(module, Values(type).SelectMany(value => counts.Select(shift => new object[] { value, shift })), width);
  }

  /// <summary>The negations of the signed types, which the IR negates alone, and the complement of every type.</summary>
  private static IEnumerable<TestCaseData> Unaries()
    => from op in new[] { IrUnaryOp.Negate, IrUnaryOp.NegateChecked, IrUnaryOp.BitNot }
       from type in _wide
       where IrOperators.Accepts(op, type)
       from width in _widths
       select new TestCaseData(op, type, width).SetArgDisplayNames(op.ToString(), type.ToString(), width.ToString(System.Globalization.CultureInfo.InvariantCulture));

  [TestCaseSource(nameof(Unaries))]
  public void Unary_ComputesWhatTheOperationComputes(IrUnaryOp op, IrType type, int width) {
    var a = new IrLocal("a", type);
    Agree(Function(type, [a], new IrUnary(op, new IrLocalRef(a))), Values(type).Select(value => new[] { value }), width);
  }

  [TestCaseSource(nameof(Conversions))]
  public void IntegerConversion_ComputesWhatTheOperationComputes(IrType from, IrType to, IrConversion contract) {
    var a = new IrLocal("a", from);
    var module = Function(to, [a], new IrConvert(to, new IrLocalRef(a), contract));
    Agree(module, Values(from).Select(value => new[] { value }), 8);
  }

  [Test]
  public void GenericEqualityAndOrder_AreThoseOfTheNumbers([ValueSource(nameof(_wide))] IrType type) {
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    Agree(Function(IrType.Bool, [a, b], new IrGenericEquals(new IrLocalRef(a), new IrLocalRef(b))), Pairs(type), 8);
    Agree(Function(IrType.I32, [a, b], new IrGenericCompare(new IrLocalRef(a), new IrLocalRef(b))), Pairs(type), 4);
  }

  /// <summary>A step of a variable as the value before or after, wrapping or trapping.</summary>
  [Test]
  public void Steps_AreThoseOfTheOperation([Values(IrTypeKind.I32, IrTypeKind.U64)] IrTypeKind kind, [Values] bool increment, [Values] bool postfix, [Values] bool trap) {
    var type = kind == IrTypeKind.I32 ? IrType.I32 : IrType.U64;
    var a = new IrLocal("a", type);
    var module = Function(type, [a], new IrBinary(IrBinaryOp.Xor, new IrStep(new IrLocalRef(a), increment, postfix, trap), new IrLocalRef(a)));
    Agree(module, Values(type).Select(value => new[] { value }), 8);
  }

  /// <summary>An intrinsic comes from the library of the operations, whose own arithmetic is legalized into limbs in turn.</summary>
  [Test]
  public void Intrinsic_IsTheHelperOfTheOperationOverLimbs([Values(IrIntrinsicOp.RotateLeft, IrIntrinsicOp.PopCount, IrIntrinsicOp.MulHigh)] IrIntrinsicOp op) {
    var (a, b) = (new IrLocal("a", IrType.U32), new IrLocal("b", op == IrIntrinsicOp.RotateLeft ? IrType.I32 : IrType.U32));
    var arguments = op == IrIntrinsicOp.PopCount ? new IrExpr[] { new IrLocalRef(a) } : [new IrLocalRef(a), new IrLocalRef(b)];
    var result = op == IrIntrinsicOp.PopCount ? IrType.I32 : IrType.U32;
    var parameters = op == IrIntrinsicOp.PopCount ? new[] { a } : [a, b];
    var module = Function(result, parameters, new IrIntrinsic(op, result, arguments));
    var lists = Values(IrType.U32).SelectMany(value => new long[] { 0, 3, 31, 0xFFFF_FFFF }.Select(other => parameters.Length == 1 ? new[] { value } : [value, HelperHarness.Host(b.Type, other)]));
    Agree(module, lists, 8);
  }

  /// <summary>
  /// A narrow signed value passed to a helper over a wider parameter is sign-extended by the library, as
  /// any signed widening is, and legalizing the result again changes nothing.
  /// </summary>
  [Test]
  public void ANarrowSignedArgumentOfAHelper_IsSignExtendedByTheLibrary() {
    var x = new IrLocal("x", IrType.I16);
    var module = Function(IrType.I16, [x], new IrIntrinsic(IrIntrinsicOp.Abs, IrType.I16, [new IrLocalRef(x)]));
    Agree(module, new long[] { 0, 1, -1, -5, 300, -300, short.MaxValue, short.MinValue + 1 }.Select(value => new[] { HelperHarness.Host(IrType.I16, value) }), 4);
    var once = Legalized(module, 4);
    Assert.That(IrText.Of(Legalized(once, 4)), Is.EqualTo(IrText.Of(once)));
  }

  /// <summary>
  /// The runtime library computes with the operations of the nibble tables of DOS Batch alone (ADR 0303):
  /// no helper multiplies, divides or takes a remainder of bytes, which no table of that profile computes.
  /// </summary>
  [Test]
  public void TheLibrary_NeitherMultipliesNorDividesBytes() {
    var helpers = HelperHarness.Library.Functions.Where(function => function.Name.Contains("Limb", StringComparison.Ordinal)).ToList();
    Assert.That(helpers, Has.Count.GreaterThan(20));
    var found = helpers.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrBinary>()
        .Where(binary => binary.Op is IrBinaryOp.Multiply or IrBinaryOp.Divide or IrBinaryOp.Remainder)
        .Select(binary => $"{function.Name}: {binary.Op}"))
      .ToList();
    Assert.That(found, Is.Empty);
  }

  /// <summary>An operation whose operands lie within a byte is one of the narrowest integer, which the profile keeps; one wider is a call.</summary>
  [Test]
  public void AnOperationOnBytes_IsKept() {
    var (a, b) = (new IrLocal("a", IrType.U8), new IrLocal("b", IrType.U8));
    var sum = new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I32, new IrLocalRef(a)), new IrConvert(IrType.I32, new IrLocalRef(b)));
    var bytes = Function(IrType.U8, [a, b], new IrConvert(IrType.U8, sum));
    Assert.That(Legalized(bytes, 8), Is.SameAs(bytes));

    var wider = Function(IrType.I32, [a, b], new IrBinary(IrBinaryOp.Add, sum, new IrConst(IrType.I32, 1)));
    Assert.That(Legalized(wider, 8).Functions, Has.Count.GreaterThan(1));
    Assert.That(NarrowIntegerLibrary.Wider(wider), Is.Not.Empty);
  }

  /// <summary>
  /// An operation on two bytes whose result may leave a byte and is not cut back to one - a difference
  /// below zero, a sum, a product or a shift kept as an <c>int</c> - is no operation of the narrowest
  /// integer: it is computed by the library, exactly, and the module then computes on bytes alone.
  /// </summary>
  [Test]
  public void AnOperationOnBytesWithAWiderResult_IsComputedByTheLibrary(
    [Values(IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.ShiftLeft, IrBinaryOp.Xor)] IrBinaryOp op, [ValueSource(nameof(_widths))] int width) {
    var (a, b) = (new IrLocal("a", IrType.U8), new IrLocal("b", IrType.U8));
    var module = Function(IrType.I32, [a, b], new IrBinary(op, new IrConvert(IrType.I32, new IrLocalRef(a)), new IrConvert(IrType.I32, new IrLocalRef(b))));
    var bytes = new byte[] { 0, 1, 2, 7, 31, 127, 128, 200, 255 };
    Agree(module, from x in bytes from y in bytes select new object[] { x, y }, width);
  }

  /// <summary>
  /// A product, quotient or remainder of two bytes, cut back to a byte or not, comes from the library's
  /// operations on bytes, which multiply and divide bit by bit; a zero divisor traps as before.
  /// </summary>
  [Test]
  public void AProductOrQuotientOfBytes_IsComputedBitByBit(
    [Values(IrBinaryOp.Multiply, IrBinaryOp.MultiplyChecked, IrBinaryOp.Divide, IrBinaryOp.Remainder)] IrBinaryOp op, [Values] bool cut) {
    var (a, b) = (new IrLocal("a", IrType.U8), new IrLocal("b", IrType.U8));
    IrExpr value = new IrBinary(op, new IrConvert(IrType.I32, new IrLocalRef(a)), new IrConvert(IrType.I32, new IrLocalRef(b)));
    var module = cut ? Function(IrType.U8, [a, b], new IrConvert(IrType.U8, value)) : Function(IrType.I32, [a, b], value);
    var legalized = Legalized(module, 4);
    Assert.That(IrTree.Nodes(legalized.Functions[0].Body).OfType<IrBinary>().Where(binary => binary.Op == op), Is.Empty);
    var bytes = new byte[] { 0, 1, 2, 3, 7, 16, 127, 128, 200, 255 };
    Agree(module, from x in bytes from y in bytes select new object[] { x, y }, 4);
  }

  /// <summary>A profile that declares the equality of two integers its own keeps it; one that does not compares their limbs.</summary>
  [Test]
  public void Equality_IsKeptWhereTheProfileDeclaresIt([ValueSource(nameof(_wide))] IrType type, [Values] bool native) {
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var module = Function(IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)));
    var legalized = LibraryLegalization.Lower(module, () => HelperHarness.Library, NarrowIntegerLibrary.Rewrite(4, native ? NarrowPrimitives.Equality : NarrowPrimitives.None));
    Assert.That(legalized.Functions.Any(function => function.Name.Contains("CompareLimbs", StringComparison.Ordinal)), Is.EqualTo(!native));
    foreach (var pair in Pairs(type))
      Assert.That(HelperHarness.Outcome(legalized, pair), Is.EqualTo(HelperHarness.Outcome(module, pair)));
  }

  /// <summary>A negation or complement of a byte leaves it; cut back to a byte it is one of the narrowest integer.</summary>
  [Test]
  public void AUnaryOnAByte_IsKeptOnlyWhereCutBack([Values(IrUnaryOp.Negate, IrUnaryOp.BitNot)] IrUnaryOp op) {
    var a = new IrLocal("a", IrType.U8);
    var value = new IrUnary(op, new IrConvert(IrType.I32, new IrLocalRef(a)));
    var cut = Function(IrType.U8, [a], new IrConvert(IrType.U8, value));
    Assert.That(Legalized(cut, 8), Is.SameAs(cut));
    var bytes = new byte[] { 0, 1, 127, 128, 255 };
    Agree(Function(IrType.I32, [a], value), bytes.Select(x => new object[] { x }), 8);
  }

  /// <summary>The runtime library at both limb widths, legalized for a profile of narrow limbs, computes on bytes alone: no helper calls another for its own arithmetic.</summary>
  [Test]
  public void TheLibrary_ComputesOnBytesAlone([ValueSource(nameof(_widths))] int width) {
    var calls = _binary.SelectMany(op => _wide.Select(type => (IrExpr)new IrBinary(op, new IrConst(type, 3), new IrLocalRef(new IrLocal("p" + type, type)))))
      .Concat(_wide.SelectMany(type => new[] { IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight, IrBinaryOp.ShiftRightLogical }.Select(op => (IrExpr)new IrBinary(op, new IrLocalRef(new IrLocal("p" + type, type)), new IrLocalRef(new IrLocal("n", IrType.I32))))))
      .Concat(_wide.Select(type => (IrExpr)new IrUnary(IrUnaryOp.BitNot, new IrLocalRef(new IrLocal("p" + type, type)))))
      .Concat([new IrConvert(IrType.I64, new IrLocalRef(new IrLocal("pi32", IrType.I32)))])
      .ToList();
    var parameters = calls.SelectMany(IrTree.Nodes).OfType<IrLocalRef>().Select(reference => reference.Local).Distinct().ToList();
    var body = new IrBlock([.. calls.Select(call => (IrStmt)new IrExprStmt(call)), new IrReturn(null)]);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, parameters, [], body)]);
    var legalized = Legalized(module, width);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    Assert.That(NarrowIntegerLibrary.Wider(legalized), Is.Empty);
    Assert.That(legalized.Functions.Select(function => function.Name), Has.Some.Contains("DivideLimbs64"));
  }

  [Test]
  public void Specialize_DropsTheWidthAndComputesTheSame([Values(IrBinaryOp.Multiply, IrBinaryOp.Divide, IrBinaryOp.ShiftLeft, IrBinaryOp.Less)] IrBinaryOp op, [Values(IrTypeKind.I32, IrTypeKind.U64)] IrTypeKind kind) {
    var type = kind == IrTypeKind.I32 ? IrType.I32 : IrType.U64;
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", op == IrBinaryOp.ShiftLeft ? IrType.I32 : type));
    var node = new IrBinary(op, new IrLocalRef(a), new IrLocalRef(b));
    var module = Function(node.Type, [a, b], node);
    var specialized = NarrowIntegerLibrary.Specialize(Legalized(module, 4), 4);
    Assert.That(IrVerifier.Verify(specialized), Is.Empty);
    Assert.That(NarrowIntegerLibrary.Wider(specialized), Is.Empty);
    Assert.That(specialized.Functions.SelectMany(function => function.Parameters).Select(local => local.Name), Has.None.EqualTo("width"));
    foreach (var list in from x in Values(type) from y in Values(b.Type) select new[] { x, y })
      Assert.That(HelperHarness.Outcome(specialized, list), Is.EqualTo(HelperHarness.Outcome(module, list)), $"F({string.Join(", ", list)})");
    Assert.That(NarrowIntegerLibrary.Specialize(module, 4), Is.SameAs(module));
  }

  [Test]
  public void TheLambdasOfASequenceOperation_AreLegalized() {
    var x = new IrLocal("x", IrType.I32);
    var square = new IrLambda(IrType.Function(IrType.I32, IrType.I32), [], [x], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(x), new IrLocalRef(x)))]));
    var values = new IrLocal("values", IrType.Array(IrType.I32));
    var source = new IrSequence(IrSequenceOp.FromArray, IrType.Sequence(IrType.I32, true), [new IrLocalRef(values)]);
    var sum = new IrSequence(IrSequenceOp.Sum, IrType.I32, [new IrSequence(IrSequenceOp.Select, IrType.Sequence(IrType.I32, true), [source, square])]);
    var legalized = Legalized(Function(IrType.I32, [values], sum), 4);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    Assert.That(NarrowIntegerLibrary.Wider(legalized), Is.Empty);
  }

  [Test]
  public void Bounds_FollowTheOperations() {
    var b = new IrConvert(IrType.I32, new IrLocalRef(new IrLocal("b", IrType.U8)));
    var s = new IrConvert(IrType.I32, new IrLocalRef(new IrLocal("s", IrType.I8)));
    var unknown = new IrLocalRef(new IrLocal("x", IrType.I32));
    IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);
    IrConst Int(int value) => new(IrType.I32, value);
    Assert.Multiple(() => {
      Assert.That(NarrowIntegerLibrary.Bounds(b), Is.EqualTo(((Int128)0, (Int128)255)));
      Assert.That(NarrowIntegerLibrary.Bounds(s), Is.EqualTo(((Int128)(-128), (Int128)127)));
      Assert.That(NarrowIntegerLibrary.Bounds(unknown), Is.Null);
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Add, b, b)), Is.EqualTo(((Int128)0, (Int128)510)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Subtract, b, Int(1))), Is.EqualTo(((Int128)(-1), (Int128)254)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Multiply, b, Int(2))), Is.EqualTo(((Int128)0, (Int128)510)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Multiply, s, s)), Is.Null);
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.And, unknown, Int(15))), Is.EqualTo(((Int128)0, (Int128)15)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.And, s, b)), Is.EqualTo(((Int128)0, (Int128)255)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.And, s, s)), Is.Null);
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Or, b, Int(256))), Is.EqualTo(((Int128)0, (Int128)511)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.ShiftRight, b, Int(4))), Is.EqualTo(((Int128)0, (Int128)15)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.ShiftRightLogical, b, b)), Is.EqualTo(((Int128)0, (Int128)255)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.ShiftLeft, b, Int(1))), Is.EqualTo(((Int128)0, (Int128)510)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.ShiftLeft, b, b)), Is.Null);
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Divide, b, Int(16))), Is.EqualTo(((Int128)0, (Int128)15)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Remainder, b, Int(10))), Is.EqualTo(((Int128)0, (Int128)9)));
      Assert.That(NarrowIntegerLibrary.Bounds(Binary(IrBinaryOp.Less, b, b)), Is.Null);
      Assert.That(NarrowIntegerLibrary.Bounds(new IrConditional(new IrConst(IrType.Bool, 1), Int(1), Int(300))), Is.EqualTo(((Int128)1, (Int128)300)));
      Assert.That(NarrowIntegerLibrary.Bounds(new IrConvert(IrType.U8, unknown)), Is.Null);
      Assert.That(NarrowIntegerLibrary.Bounds(new IrConvert(IrType.I64, b)), Is.EqualTo(((Int128)0, (Int128)255)));
    });
  }

  [Test]
  public void Arguments_AreChecked() {
    Assert.Multiple(() => {
      Assert.That(() => NarrowIntegerLibrary.Rewrite(3), Throws.TypeOf<ArgumentOutOfRangeException>());
      Assert.That(() => NarrowIntegerLibrary.Rewrite(16), Throws.TypeOf<ArgumentOutOfRangeException>());
      Assert.That(() => NarrowIntegerLibrary.Call(new IrConst(IrType.I32, 0), null!, 8), Throws.ArgumentNullException);
      Assert.That(() => NarrowIntegerLibrary.Bounds(null!), Throws.ArgumentNullException);
      Assert.That(() => NarrowIntegerLibrary.Wider(null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>The test profile narrow8 is the C# backend of .NET 10 with 8-bit limbs; it is named, but no framework.</summary>
  [Test]
  public void Narrow8_IsATestProfileWithByteLimbs() {
    var profile = CSharpProfile.Parse("narrow8");
    Assert.Multiple(() => {
      Assert.That(profile.LimbWidth, Is.EqualTo(8));
      Assert.That(profile.LanguageVersionName, Is.EqualTo("14"));
      Assert.That(CSharpProfile.All, Does.Not.Contain(CSharpProfile.Narrow8));
      Assert.That(CSharpProfile.Tests, Is.EqualTo(new[] { CSharpProfile.Narrow8 }));
      Assert.That(CSharpProfile.Parse("net10.0").LimbWidth, Is.Null);
      Assert.That(CSharpProfile.Parse("narrow8", "14").LimbWidth, Is.EqualTo(8));
    });
  }

  private static IrModule Function(IrType result, IReadOnlyList<IrLocal> parameters, IrExpr value)
    => new("M", [new IrFunction("F", true, result, parameters, [], new IrBlock([new IrReturn(value)]))]);

  private static IrModule Legalized(IrModule module, int width) => LibraryLegalization.Lower(module, () => HelperHarness.Library, NarrowIntegerLibrary.Rewrite(width));

  private static IEnumerable<object> Values(IrType type) => _edges.Select(value => HelperHarness.Host(type, value)).Distinct();

  private static IEnumerable<object[]> Pairs(IrType type) => from a in Values(type) from b in Values(type) select new[] { a, b };

  /// <summary>The module and its legalization give the same outcome for every argument list, and the legalization computes on bytes alone.</summary>
  private static void Agree(IrModule module, IEnumerable<object[]> lists, int width) {
    var legalized = Legalized(module, width);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    Assert.That(NarrowIntegerLibrary.Wider(legalized), Is.Empty);
    foreach (var list in lists)
      Assert.That(HelperHarness.Outcome(legalized, list), Is.EqualTo(HelperHarness.Outcome(module, list)), $"F({string.Join(", ", list)})");
  }

}
