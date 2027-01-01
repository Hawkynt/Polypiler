using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Precomputed;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.VolatileAccess;

/// <summary>
/// The volatile qualifier of pointers and views (#146): part of the type's identity, carried by the module
/// format, and checked by the verifier - no bulk operation on a volatile view, no cast that drops the
/// qualifier (<c>PLY4024</c>), no access at another width (<c>PLY4023</c>).
/// </summary>
[TestFixture]
public sealed class VolatileTypeTests {

  private static readonly IrType _words = IrType.Span(IrType.U32).Volatile();

  [Test]
  public void TheQualifier_IsPartOfTheType() {
    Assert.That(_words.IsVolatile, Is.True);
    Assert.That(_words, Is.Not.EqualTo(IrType.Span(IrType.U32)));
    Assert.That(_words.Unqualified, Is.EqualTo(IrType.Span(IrType.U32)));
    Assert.That(IrType.Span(IrType.U32).Unqualified, Is.SameAs(IrType.Span(IrType.U32)).Or.EqualTo(IrType.Span(IrType.U32)));
    Assert.That(_words.Representation, Is.EqualTo(IrType.Span(IrType.U32)));
    Assert.That(_words.Element, Is.EqualTo(IrType.U32));
    Assert.That(_words.ToString(), Is.EqualTo("volatile span<u32>"));
    Assert.That(IrType.ReadOnlySpan(IrType.I8).Volatile().ToString(), Is.EqualTo("volatile readonly span<i8>"));
    Assert.That(IrType.Pointer(IrType.I32).Volatile().IsVolatile, Is.True);
  }

  /// <summary>Test design 12: only a pointer or a view is volatile.</summary>
  [Test]
  public void AnyOtherType_IsNoVolatileType()
    => Assert.That(() => IrType.I32.Volatile(), Throws.ArgumentException.With.Message.Contains("not i32"));

  /// <summary>A plain view passes for a volatile one, as C converts <c>int*</c> to <c>volatile int*</c>; never the other way.</summary>
  [Test]
  public void APlainView_IsAssignableToAVolatileOne() {
    Assert.That(IrType.Span(IrType.U32).IsAssignableTo(_words), Is.True);
    Assert.That(_words.IsAssignableTo(IrType.Span(IrType.U32)), Is.False);
    Assert.That(IrType.Span(IrType.I32).IsAssignableTo(_words), Is.False);
  }

  /// <summary>Test design 14: volatile types read back as they were written.</summary>
  [Test]
  public void AModuleWithVolatileTypes_ReadsBackAsTheSameGraph() {
    var module = Function(IrType.Void, [new IrReturn(null)], _words, IrType.Pointer(IrType.U8).Volatile());
    var bytes = IrModuleFormat.Write(module);
    var read = IrModuleFormat.Read(bytes);
    Assert.That(IrGraph.Difference(module, read), Is.Null);
    Assert.That(read.Functions[0].Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { _words, IrType.Pointer(IrType.U8).Volatile() }));
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(bytes));
  }

  [Test]
  public void AVolatileTypeThatIsNoPointerNorView_IsRefusedByTheReader() {
    var bytes = IrModuleFormatTests.Expression(writer => {
      writer.Write(IrModuleFormatTests.Const);
      writer.Write((byte)0xF9);
      writer.Write(IrModuleFormatTests.I32);
      writer.Write(7L);
    });
    Assert.That(() => IrModuleFormat.Read(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("volatile i32 is neither a pointer nor a view"));
  }

  private static IrModule Function(IrType result, IReadOnlyList<IrStmt> body, params IrType[] parameters)
    => new("M", [new IrFunction("F", true, result, [.. parameters.Select((type, index) => new IrLocal("p" + index, type))], [], new IrBlock(body))]);

  private static IrExpr P(int index, IrType type) => new IrLocalRef(new IrLocal("p" + index, type));

  private static IrIntrinsic Node(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrModule Returning(IrIntrinsic value, params IrType[] parameters) => Function(value.Type, [new IrReturn(value)], parameters);

  /// <summary>A function that loads through a pointer an intrinsic makes: a pointer is never stored outside the stack.</summary>
  private static IrModule Loading(IrIntrinsic pointer, params IrType[] parameters)
    => Returning(Node(IrIntrinsicOp.PointerLoad, pointer.Type.Element!, pointer), parameters);

  private static IrModule Doing(IrIntrinsic value, params IrType[] parameters) => Function(IrType.Void, [new IrExprStmt(value), new IrReturn(null)], parameters);

  private static IEnumerable<string> Codes(IrModule module) => IrVerifier.Verify(module).Select(problem => $"{problem.Code}: {problem.Message}");

  private static IEnumerable<TestCaseData> Refused() {
    var bytes = IrType.Span(IrType.U8).Volatile();
    var readOnlyBytes = IrType.ReadOnlySpan(IrType.U8).Volatile();
    var pointer = IrType.Pointer(IrType.I32).Volatile();
    yield return new TestCaseData(Returning(Node(IrIntrinsicOp.Reinterpret, IrType.ReadOnlySpan(IrType.U8).Volatile(), P(0, IrType.ReadOnlySpan(IrType.U32).Volatile())), IrType.ReadOnlySpan(IrType.U32).Volatile()),
      "PLY4023: volatile access of volatile readonly span<u32> cannot be resized to volatile readonly span<u8>").SetName("Verifier_AReinterpretToBytesIsAResize");
    yield return new TestCaseData(Loading(Node(IrIntrinsicOp.PointerCast, IrType.Pointer(IrType.U8).Volatile(), P(0, pointer)), pointer),
      "PLY4023: volatile access of volatile i32* cannot be resized to volatile u8*").SetName("Verifier_APointerCastToBytesIsAResize");
    yield return new TestCaseData(Returning(Node(IrIntrinsicOp.LoadLittle, IrType.U32, P(0, readOnlyBytes), new IrConst(IrType.I32, 0)), readOnlyBytes),
      "PLY4023: volatile access of volatile readonly span<u8> cannot be resized to u32").SetName("Verifier_AnEndianLoadIsAResize");
    yield return new TestCaseData(Doing(Node(IrIntrinsicOp.StoreBig, IrType.Void, P(0, bytes), new IrConst(IrType.I32, 0), P(1, IrType.U16)), bytes, IrType.U16),
      "PLY4023: volatile access of volatile span<u8> cannot be resized to u16").SetName("Verifier_AnEndianStoreIsAResize");
    yield return new TestCaseData(Doing(Node(IrIntrinsicOp.ViewFill, IrType.Void, P(0, bytes), P(1, IrType.U8)), bytes, IrType.U8),
      "PLY4024: 'ViewFill' in 'F' cannot be applied to the volatile view volatile span<u8>; expand it to single volatile accesses").SetName("Verifier_AFillOfAVolatileViewIsRefused");
    yield return new TestCaseData(Doing(Node(IrIntrinsicOp.ViewCopy, IrType.Void, P(0, IrType.ReadOnlySpan(IrType.U8)), P(1, bytes)), IrType.ReadOnlySpan(IrType.U8), bytes),
      "PLY4024: 'ViewCopy' in 'F' cannot be applied to the volatile view volatile span<u8>; expand it to single volatile accesses").SetName("Verifier_ACopyIntoAVolatileViewIsRefused");
    yield return new TestCaseData(Loading(Node(IrIntrinsicOp.PointerCast, IrType.Pointer(IrType.I32), P(0, pointer)), pointer),
      "PLY4024: 'PointerCast' in 'F' drops the volatile qualifier of volatile i32*").SetName("Verifier_ACastThatDropsTheQualifierIsRefused");
    yield return new TestCaseData(Returning(Node(IrIntrinsicOp.Slice, IrType.Span(IrType.U8), P(0, bytes), new IrConst(IrType.I32, 1)), bytes),
      "PLY4024: 'Slice' in 'F' drops the volatile qualifier of volatile span<u8>").SetName("Verifier_ASliceThatDropsTheQualifierIsRefused");
  }

  /// <summary>Test design 9 to 11 and the scenarios "A bulk fill of a volatile view is refused" and "A volatile view of 32-bit words reinterpreted as bytes is refused".</summary>
  [TestCaseSource(nameof(Refused))]
  public void TheVerifier_RefusesWhatBreaksTheContract(IrModule module, string expected)
    => Assert.That(Codes(module), Is.EqualTo(new[] { expected }));

  private static IEnumerable<TestCaseData> Verified() {
    var bytes = IrType.Span(IrType.U8).Volatile();
    var pointer = IrType.Pointer(IrType.I32).Volatile();
    yield return new TestCaseData(Returning(Node(IrIntrinsicOp.ViewOf, bytes, P(0, IrType.Array(IrType.U8))), IrType.Array(IrType.U8))).SetName("Verifier_AViewOfAnArrayGainsTheQualifier");
    yield return new TestCaseData(Returning(Node(IrIntrinsicOp.Slice, bytes, P(0, IrType.Span(IrType.U8)), new IrConst(IrType.I32, 1)), IrType.Span(IrType.U8))).SetName("Verifier_ASliceGainsTheQualifier");
    yield return new TestCaseData(Returning(Node(IrIntrinsicOp.Slice, bytes, P(0, bytes), new IrConst(IrType.I32, 1)), bytes)).SetName("Verifier_ASliceKeepsTheQualifier");
    yield return new TestCaseData(Loading(Node(IrIntrinsicOp.PointerCast, IrType.Pointer(IrType.U32).Volatile(), P(0, pointer)), pointer)).SetName("Verifier_ACastToTheSameWidthIsNoResize");
    yield return new TestCaseData(Doing(Node(IrIntrinsicOp.PointerCast, IrType.Pointer(IrType.Void).Volatile(), P(0, pointer)), pointer)).SetName("Verifier_ACastToVoidIsNoAccess");
    yield return new TestCaseData(Loading(Node(IrIntrinsicOp.PointerCast, pointer, P(0, IrType.Pointer(IrType.Void).Volatile())), IrType.Pointer(IrType.Void).Volatile())).SetName("Verifier_ACastFromVoidIsNoResize");
    yield return new TestCaseData(Returning(Node(IrIntrinsicOp.LoadLittle, IrType.U32, P(0, IrType.ReadOnlySpan(IrType.U8)), new IrConst(IrType.I32, 0)), IrType.ReadOnlySpan(IrType.U8))).SetName("Verifier_AnEndianLoadOfAPlainViewIsNoResize");
    yield return new TestCaseData(Doing(Node(IrIntrinsicOp.ViewFill, IrType.Void, P(0, IrType.Span(IrType.U8)), P(1, IrType.U8)), IrType.Span(IrType.U8), IrType.U8)).SetName("Verifier_AFillOfAPlainViewIsNoBulkAccess");
    yield return new TestCaseData(Function(IrType.U8, [new IrStore(P(0, bytes), new IrConst(IrType.I32, 0), new IrConst(IrType.U8, 4)), new IrReturn(new IrArrayLoad(P(0, bytes), new IrConst(IrType.I32, 0)))], bytes)).SetName("Verifier_SingleAccessesOfAVolatileView");
  }

  /// <summary>A derived pointer or view without its source is ill-typed, and the volatile rules leave it to that check.</summary>
  [Test]
  public void ADerivedViewWithoutASource_IsOnlyIllTyped()
    => Assert.That(Codes(Returning(Node(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8).Volatile()))), Has.All.StartsWith("PLY0100"));

  /// <summary>Test design 7 and 8: what keeps the contract verifies.</summary>
  [TestCaseSource(nameof(Verified))]
  public void TheVerifier_AcceptsWhatKeepsTheContract(IrModule module)
    => Assert.That(Codes(module), Is.Empty);

}
