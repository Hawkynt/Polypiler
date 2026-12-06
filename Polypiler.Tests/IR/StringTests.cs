using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Strings;
using static Polypiler.Tests.IR.EncodedStrings;

namespace Polypiler.Tests.IR;

/// <summary>
/// The encoded strings of #379 built by hand: the rows of the test design of
/// <c>tests/features/ir/ir-string.feature</c>, the typing rule, the verifier's checks, the interpreter
/// and its boundary, the module format and the literal syntax. The outcomes of the source languages are
/// held against these operations in <see cref="StringTwinTests"/>.
/// </summary>
[TestFixture]
public sealed class StringTests {

  private const TextEncoding Utf8 = TextEncoding.Utf8;
  private const TextEncoding Utf16 = TextEncoding.Utf16Le;

  private static IrText T(TextEncoding encoding, params ushort[] units) => new(encoding, units);

  /// <summary>Test design 1: concatenate and measure.</summary>
  [Test]
  public void Concat_JoinsAndMeasures() {
    var joined = Concat(Text(Utf8, "ab"), Text(Utf8, "c"));
    Assert.That(Run(joined), Is.EqualTo(IrText.Of(Utf8, "abc")));
    Assert.That(Run(Length(joined, IndexUnit.CodeUnit)), Is.EqualTo(3L));
    Assert.That(Run(Concat(Text(Utf8, "a"), Text(Utf8, "b"), Text(Utf8, "c"))), Is.EqualTo(IrText.Of(Utf8, "abc")));
  }

  /// <summary>The lengths of the feature, each in its encoding and unit.</summary>
  [TestCase("né", TextEncoding.Utf8, IndexUnit.CodeUnit, 3)]
  [TestCase("né", TextEncoding.Utf8, IndexUnit.Scalar, 2)]
  [TestCase("né", TextEncoding.Utf16Le, IndexUnit.CodeUnit, 2)]
  [TestCase("\U0001F600", TextEncoding.Utf16Le, IndexUnit.CodeUnit, 2)]
  [TestCase("\U0001F600", TextEncoding.Utf16Le, IndexUnit.Scalar, 1)]
  [TestCase("\U0001F600", TextEncoding.Utf8, IndexUnit.CodeUnit, 4)]
  [TestCase("\U0001F600", TextEncoding.Utf8, IndexUnit.Scalar, 1)]
  [TestCase("né", TextEncoding.Latin1, IndexUnit.CodeUnit, 2)]
  [TestCase("abc", TextEncoding.Ascii, IndexUnit.Scalar, 3)]
  public void Length_CountsTheUnit(string text, TextEncoding encoding, IndexUnit unit, long length) {
    foreach (var type in StringOpcodes.LengthTypes)
      Assert.That(Run(Length(Text(encoding, text), unit, type)), Is.EqualTo(length), type.ToString());
  }

  /// <summary>Test design 3: the same index in code units and in scalars of "a😀b".</summary>
  [Test]
  public void At_ReadsTheUnitItIsGiven() {
    Assert.That(Run(At(Text(Utf8, "a\U0001F600b"), 1, IndexUnit.CodeUnit)), Is.EqualTo(0xF0L));
    Assert.That(Run(At(Text(Utf16, "a\U0001F600b"), 1, IndexUnit.CodeUnit)), Is.EqualTo(0xD83DL));
    Assert.That(Run(At(Text(Utf8, "a\U0001F600b"), 1, IndexUnit.Scalar)), Is.EqualTo(0x1F600L));
    Assert.That(Run(At(Text(Utf16, "a\U0001F600b"), 2, IndexUnit.Scalar)), Is.EqualTo((long)'b'));
  }

  /// <summary>Test design 4: a lone surrogate is refused by validation and kept by an unvalidated string, as C# keeps it.</summary>
  [Test]
  public void LoneSurrogate_IsRefusedOrKept() {
    Assert.That(Trap(FromUnits(Utf16, UnitsPolicy.Validate, 0xD800)), Is.EqualTo(IrTrap.InvalidCast));
    var kept = FromUnits(Utf16, UnitsPolicy.Unvalidated, 0xD800);
    Assert.That(Run(kept), Is.EqualTo(T(Utf16, 0xD800)));
    Assert.That(Run(Length(kept, IndexUnit.CodeUnit)), Is.EqualTo(1L));
    Assert.That(Run(Length(kept, IndexUnit.Scalar)), Is.EqualTo(1L));
    Assert.That(Run(At(kept, 0, IndexUnit.Scalar)), Is.EqualTo((long)Utf.Replacement));
    Assert.That(Run(FromUnits(Utf16, UnitsPolicy.Lossy, 0x61, 0xDC00, 0x62)), Is.EqualTo(T(Utf16, 0x61, 0xFFFD, 0x62)));
  }

  /// <summary>Test design 5: the empty string.</summary>
  [Test]
  public void Empty_IsTheIdentity() {
    var empty = Text(Utf8, "");
    Assert.That(Run(Length(empty, IndexUnit.CodeUnit)), Is.EqualTo(0L));
    Assert.That(Run(Length(empty, IndexUnit.Scalar)), Is.EqualTo(0L));
    Assert.That(Run(Slice(empty, 0, 0, IndexUnit.CodeUnit, SliceBoundary.Trap)), Is.EqualTo(T(Utf8)));
    Assert.That(Run(Concat(empty, Text(Utf8, "x"))), Is.EqualTo(IrText.Of(Utf8, "x")));
    Assert.That(Run(Concat(Text(Utf8, "x"), empty)), Is.EqualTo(IrText.Of(Utf8, "x")));
    Assert.That(Run(Compare(empty, Text(Utf8, ""))), Is.EqualTo(0L));
    Assert.That(Run(Equal(empty, Text(Utf8, ""))), Is.True);
  }

  /// <summary>Test design 6: an index just outside, on both ends and just outside again.</summary>
  [TestCase(-1, null)]
  [TestCase(0, 0x61L)]
  [TestCase(2, 0x63L)]
  [TestCase(3, null)]
  public void At_TrapsOutsideTheString(long index, long? unit) {
    foreach (var by in new[] { IndexUnit.CodeUnit, IndexUnit.Scalar })
      Assert.That(Outcome(At(Text(Utf8, "abc"), index, by)), Is.EqualTo(unit is { } found ? (object)found : "trap IndexOutOfRange"), by.ToString());
  }

  /// <summary>Test design 7: each length of a UTF-8 sequence and each class of ill-formed input.</summary>
  [TestCase("41", true, "41")]
  [TestCase("C3A9", true, "C3A9")]
  [TestCase("E282AC", true, "E282AC")]
  [TestCase("F09F9880", true, "F09F9880")]
  [TestCase("C080", false, "EFBFBDEFBFBD")]
  [TestCase("E08080", false, "EFBFBDEFBFBDEFBFBD")]
  [TestCase("F09F98", false, "EFBFBD")]
  [TestCase("EDA080", false, "EFBFBDEFBFBDEFBFBD")]
  [TestCase("F4908080", false, "EFBFBDEFBFBDEFBFBDEFBFBD")]
  [TestCase("F880808080", false, "EFBFBDEFBFBDEFBFBDEFBFBDEFBFBD")]
  [TestCase("C2", false, "EFBFBD")]
  public void FromUnits_ValidatesOrReplacesMaximalSubparts(string bytes, bool wellFormed, string lossy) {
    var units = FromHex(bytes);
    Assert.That(Outcome(FromUnits(Utf8, UnitsPolicy.Validate, units)), Is.EqualTo(wellFormed ? T(Utf8, units) : "trap InvalidCast"));
    Assert.That(Run(FromUnits(Utf8, UnitsPolicy.Lossy, units)), Is.EqualTo(T(Utf8, FromHex(lossy))));
    Assert.That(Run(FromUnits(Utf8, UnitsPolicy.Unvalidated, units)), Is.EqualTo(T(Utf8, units)));
  }

  /// <summary>Test design 8: a slice of "a😀" from 0 cut at every code unit.</summary>
  [TestCase(0, true)]
  [TestCase(1, true)]
  [TestCase(2, false)]
  [TestCase(3, false)]
  [TestCase(4, false)]
  [TestCase(5, true)]
  public void Slice_TrapsOnACutInsideAScalar(int length, bool whole) {
    var text = Text(Utf8, "a\U0001F600");
    var units = IrText.Of(Utf8, "a\U0001F600").Units.Take(length).ToArray();
    Assert.That(Outcome(Slice(text, 0, length, IndexUnit.CodeUnit, SliceBoundary.Trap)), Is.EqualTo(whole ? T(Utf8, units) : "trap InvalidCast"));
    Assert.That(Run(Slice(text, 0, length, IndexUnit.CodeUnit, SliceBoundary.Allow)), Is.EqualTo(T(Utf8, units)));
  }

  [Test]
  public void Slice_InScalarsCutsBetweenThem() {
    var text = Text(Utf8, "a\U0001F600b");
    Assert.That(Run(Slice(text, 1, 1, IndexUnit.Scalar, SliceBoundary.Trap)), Is.EqualTo(IrText.Of(Utf8, "\U0001F600")));
    Assert.That(Run(Slice(text, 1, 2, IndexUnit.Scalar, SliceBoundary.Allow)), Is.EqualTo(IrText.Of(Utf8, "\U0001F600b")));
    Assert.That(Run(Slice(text, 3, 0, IndexUnit.Scalar, SliceBoundary.Trap)), Is.EqualTo(T(Utf8)));
    Assert.That(Trap(Slice(text, 2, 2, IndexUnit.Scalar, SliceBoundary.Trap)), Is.EqualTo(IrTrap.IndexOutOfRange));
  }

  [TestCase(-1, 1)]
  [TestCase(0, -1)]
  [TestCase(2, 2)]
  [TestCase(4, 0)]
  public void Slice_TrapsOutsideTheString(long start, long length)
    => Assert.That(Trap(Slice(Text(Utf8, "abc"), start, length, IndexUnit.CodeUnit, SliceBoundary.Allow)), Is.EqualTo(IrTrap.IndexOutOfRange));

  /// <summary>A cut through an ill-formed subpart splits no scalar that was whole: the trap is for a well-formed sequence only.</summary>
  [Test]
  public void Slice_OfAnUnvalidatedStringCutsIllFormedSubpartsFreely() {
    var text = Units(Utf8, false, 0xF0, 0x9F, 0x98, 0x41);
    Assert.That(Run(Slice(text, 1, 2, IndexUnit.CodeUnit, SliceBoundary.Trap)), Is.EqualTo(T(Utf8, 0x9F, 0x98)));
    Assert.That(Run(Slice(text, 1, 1, IndexUnit.Scalar, SliceBoundary.Trap)), Is.EqualTo(T(Utf8, 0x41)));
    Assert.That(Run(Length(text, IndexUnit.Scalar)), Is.EqualTo(2L));
  }

  [Test]
  public void Compare_IsByCodeUnitAndAPrefixComesFirst() {
    Assert.That(Run(Compare(Text(Utf16, "～"), Text(Utf16, "\U0001F600"))), Is.EqualTo(1L));
    Assert.That(Run(Compare(Text(Utf8, "～"), Text(Utf8, "\U0001F600"))), Is.EqualTo(-1L));
    Assert.That(Run(Compare(Text(Utf8, "ab"), Text(Utf8, "abc"))), Is.EqualTo(-1L));
    Assert.That(Run(Compare(Text(Utf8, "abc"), Text(Utf8, "ab"))), Is.EqualTo(1L));
    Assert.That(Run(Equal(Text(Utf8, "ab"), Text(Utf8, "abc"))), Is.False);
  }

  /// <summary>No normalization: "é" precomposed and decomposed are two strings.</summary>
  [Test]
  public void Equal_DoesNotNormalize()
    => Assert.That(Run(Equal(Text(Utf8, "é"), Text(Utf8, "é"))), Is.False);

  [Test]
  public void Units_AreANewArrayOfTheCodeUnit() {
    Assert.That(Run(UnitsOf(Text(Utf8, "né"))), Is.EqualTo(new byte[] { 0x6E, 0xC3, 0xA9 }));
    Assert.That(Run(UnitsOf(Text(Utf16, "né"))), Is.EqualTo(new ushort[] { 0x6E, 0xE9 }));
  }

  [TestCase(TextEncoding.Ascii, 0x7FL, "7F")]
  [TestCase(TextEncoding.Ascii, 0x80L, null)]
  [TestCase(TextEncoding.Latin1, 0xFFL, "FF")]
  [TestCase(TextEncoding.Latin1, 0x100L, null)]
  [TestCase(TextEncoding.Utf8, 0x10FFFFL, "F48FBFBF")]
  [TestCase(TextEncoding.Utf8, 0x110000L, null)]
  [TestCase(TextEncoding.Utf8, 0xD800L, null)]
  [TestCase(TextEncoding.Utf8, 0xDFFFL, null)]
  [TestCase(TextEncoding.Utf16Le, 0x1F600L, "D83DDE00")]
  [TestCase(TextEncoding.Utf16Le, 0xE000L, "E000")]
  public void FromScalar_EncodesOrTraps(TextEncoding encoding, long scalar, string? units) {
    var digits = encoding == TextEncoding.Utf16Le ? 4 : 2;
    var expected = units is null ? "trap InvalidCast"
      : (object)T(encoding, [.. Enumerable.Range(0, units.Length / digits).Select(index => Convert.ToUInt16(units.Substring(index * digits, digits), 16))]);
    Assert.That(Outcome(FromScalar(encoding, scalar)), Is.EqualTo(expected));
  }

  [TestCase(TextEncoding.Ascii, new ushort[] { 0x61, 0x80 }, false)]
  [TestCase(TextEncoding.Ascii, new ushort[] { 0x61, 0x7F }, true)]
  [TestCase(TextEncoding.Latin1, new ushort[] { 0xFF, 0x00 }, true)]
  public void FromUnits_OfTheByteEncodings(TextEncoding encoding, ushort[] units, bool wellFormed)
    => Assert.That(Outcome(FromUnits(encoding, UnitsPolicy.Validate, units)), Is.EqualTo(wellFormed ? T(encoding, units) : "trap InvalidCast"));

  /// <summary>Test design 9: strings of two encodings meet only after a transcoding.</summary>
  [Test]
  public void MixedEncodings_AreRefusedWithPly0172() {
    var (utf8, utf16) = (Text(Utf8, "a"), Text(Utf16, "b"));
    foreach (var node in new IrIntrinsic[] { new(IrIntrinsicOp.StrConcat, Type(Utf8), [utf8, utf16]), Equal(utf8, utf16), Compare(utf8, utf16) }) {
      var diagnostics = Verify(node);
      Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0172" }), node.Op.ToString());
      Assert.That(diagnostics[0].Message, Is.EqualTo($"'{node.Op}' mixes strings of utf8 and utf16le; transcode first"));
    }
  }

  /// <summary>Test design 10: a malformed constant of a validated type, and the same units unvalidated.</summary>
  [Test]
  public void MalformedConstant_IsRefusedWithPly0173() {
    var diagnostics = Verify(StringOpcodes.Literal(Type(Utf8), "\\xC3\\x28"));
    Assert.That(diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { ("PLY0173", "string constant is not well-formed utf8 at code unit 0") }));
    Assert.That(Verify(StringOpcodes.Literal(Type(Utf8), "ab\\xC3")).Single().Message, Does.EndWith("at code unit 2"));
    Assert.That(Verify(StringOpcodes.Literal(Type(Utf8, false), "\\xC3\\x28")), Is.Empty);
    Assert.That(Verify(StringOpcodes.Literal(Type(Utf16), "\\xD800")).Single().Message, Is.EqualTo("string constant is not well-formed utf16le at code unit 0"));
  }

  private static IEnumerable<TestCaseData> IllTyped() {
    var text = Text(Utf8, "a");
    var wide = Text(Utf16, "a");
    var i32 = new IrConst(IrType.I32, 0);
    IrIntrinsic Node(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);
    var cases = new (string Name, IrIntrinsic Node)[] {
      ("length of a u8", Node(IrIntrinsicOp.StrLen, IrType.U8, text, StringOpcodes.Unit(IndexUnit.CodeUnit))),
      ("length of a str", Node(IrIntrinsicOp.StrLen, IrType.I32, new IrStrConst("a"), StringOpcodes.Unit(IndexUnit.CodeUnit))),
      ("length without a unit", Node(IrIntrinsicOp.StrLen, IrType.I32, text)),
      ("length with an i64 unit", Node(IrIntrinsicOp.StrLen, IrType.I32, text, new IrConst(IrType.I64, 0))),
      ("unit 2", Node(IrIntrinsicOp.StrLen, IrType.I32, text, new IrConst(IrType.I32, 2))),
      ("unit -1", Node(IrIntrinsicOp.StrLen, IrType.I32, text, new IrConst(IrType.I32, -1))),
      ("unit no constant", Node(IrIntrinsicOp.StrLen, IrType.I32, text, new IrUnary(IrUnaryOp.Negate, i32))),
      ("at as i32", Node(IrIntrinsicOp.StrAt, IrType.I32, text, Number(0), StringOpcodes.Unit(IndexUnit.CodeUnit))),
      ("at of a float index", Node(IrIntrinsicOp.StrAt, IrType.U8, text, new IrConst(IrType.F64, 0), StringOpcodes.Unit(IndexUnit.CodeUnit))),
      ("at as a scalar of code units", Node(IrIntrinsicOp.StrAt, IrType.U8, text, Number(0), StringOpcodes.Unit(IndexUnit.Scalar))),
      ("at as a u8 of utf16", Node(IrIntrinsicOp.StrAt, IrType.U8, wide, Number(0), StringOpcodes.Unit(IndexUnit.CodeUnit))),
      ("at without a unit", Node(IrIntrinsicOp.StrAt, IrType.U8, text, Number(0), new IrConst(IrType.I32, 7))),
      ("slice as an i32", Node(IrIntrinsicOp.StrSlice, IrType.I32, text, Number(0), Number(0), StringOpcodes.Unit(IndexUnit.CodeUnit), StringOpcodes.Boundary(SliceBoundary.Trap))),
      ("slice without a unit", Node(IrIntrinsicOp.StrSlice, Type(Utf8), text, Number(0), Number(0), i32 with { Value = 9 }, StringOpcodes.Boundary(SliceBoundary.Trap))),
      ("slice without a boundary", Node(IrIntrinsicOp.StrSlice, Type(Utf8), text, Number(0), Number(0), StringOpcodes.Unit(IndexUnit.CodeUnit), i32 with { Value = 9 })),
      ("slice allowed as validated", Node(IrIntrinsicOp.StrSlice, Type(Utf8), text, Number(0), Number(0), StringOpcodes.Unit(IndexUnit.CodeUnit), StringOpcodes.Boundary(SliceBoundary.Allow))),
      ("slice into another encoding", Node(IrIntrinsicOp.StrSlice, Type(Utf16), text, Number(0), Number(0), StringOpcodes.Unit(IndexUnit.CodeUnit), StringOpcodes.Boundary(SliceBoundary.Trap))),
      ("concat of one", Node(IrIntrinsicOp.StrConcat, Type(Utf8), text)),
      ("concat with a str", Node(IrIntrinsicOp.StrConcat, Type(Utf8), text, new IrStrConst("a"))),
      ("concat into utf16", Node(IrIntrinsicOp.StrConcat, Type(Utf16), text, text)),
      ("concat of unvalidated as validated", Node(IrIntrinsicOp.StrConcat, Type(Utf8), text, Units(Utf8, false, 0x61))),
      ("eq as i32", Node(IrIntrinsicOp.StrEq, IrType.I32, text, text)),
      ("cmp as bool", Node(IrIntrinsicOp.StrCmp, IrType.Bool, text, text)),
      ("from u16 units into utf8", Node(IrIntrinsicOp.StrFromUnits, Type(Utf8), Array(Utf16, 0x61), StringOpcodes.Policy(UnitsPolicy.Validate))),
      ("from units without a policy", Node(IrIntrinsicOp.StrFromUnits, Type(Utf8), Array(Utf8, 0x61), new IrConst(IrType.I32, 3))),
      ("lossy ascii", Node(IrIntrinsicOp.StrFromUnits, Type(TextEncoding.Ascii), Array(TextEncoding.Ascii, 0x61), StringOpcodes.Policy(UnitsPolicy.Lossy))),
      ("lossy latin1", Node(IrIntrinsicOp.StrFromUnits, Type(TextEncoding.Latin1), Array(TextEncoding.Latin1, 0x61), StringOpcodes.Policy(UnitsPolicy.Lossy))),
      ("unvalidated as validated", Node(IrIntrinsicOp.StrFromUnits, Type(Utf8), Array(Utf8, 0x61), StringOpcodes.Policy(UnitsPolicy.Unvalidated))),
      ("validated as unvalidated", Node(IrIntrinsicOp.StrFromUnits, Type(Utf8, false), Array(Utf8, 0x61), StringOpcodes.Policy(UnitsPolicy.Validate))),
      ("units as u16 of utf8", Node(IrIntrinsicOp.StrUnits, IrType.Array(IrType.U16), text)),
      ("units of a str", Node(IrIntrinsicOp.StrUnits, IrType.Array(IrType.U16), new IrStrConst("a"))),
      ("from a float scalar", Node(IrIntrinsicOp.StrFromScalar, Type(Utf8), new IrConst(IrType.F64, 0))),
      ("from a scalar unvalidated", Node(IrIntrinsicOp.StrFromScalar, Type(Utf8, false), Number(0x41))),
      ("literal of an i32", Node(IrIntrinsicOp.StrLiteral, Type(Utf8), new IrConst(IrType.I32, 0x41))),
      ("literal as an i32", Node(IrIntrinsicOp.StrLiteral, IrType.I32, new IrConst(IrType.U16, 0x41))),
      ("literal unit too wide", Node(IrIntrinsicOp.StrLiteral, Type(Utf8), new IrConst(IrType.U16, 0x100))),
      ("units of a str", Node(IrIntrinsicOp.StrUnits, IrType.Array(IrType.U8), new IrStrConst("a"))),
      ("units as u16 of utf8", Node(IrIntrinsicOp.StrUnits, IrType.Array(IrType.U16), text)),
      ("literal of a u8 unit", Node(IrIntrinsicOp.StrLiteral, Type(Utf8), new IrConst(IrType.U8, 0x41))),
      ("literal unit no constant", Node(IrIntrinsicOp.StrLiteral, Type(Utf8), new IrConvert(IrType.U16, new IrConst(IrType.I32, 0x41), IrConversion.Wrap)))
    };
    return cases.Select(entry => new TestCaseData(entry.Node).SetName($"IllTyped_IsRefusedWithPly0100({entry.Name})"));
  }

  /// <summary>Exceptions: every node the typing rule or the rules refuse is one diagnostic of the verifier, and only that.</summary>
  [TestCaseSource(nameof(IllTyped))]
  public void IllTyped_IsRefusedWithPly0100(IrIntrinsic node) {
    var diagnostics = Verify(node);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0100" }), string.Join("\n", diagnostics));
  }

  [Test]
  public void Rules_SayNothingOfOtherNodes() {
    var other = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("a"), new IrStrConst("b")]);
    Assert.That(StringRules.Problems(other), Is.Empty);
    Assert.That(StringRules.Diagnostics(other), Is.Empty);
    Assert.That(StringOpcodes.Handles(other), Is.False);
    Assert.That(StringOpcodes.Handles(new IrIntrinsic(IrIntrinsicOp.Abs, IrType.I32, [new IrConst(IrType.I32, 1)])), Is.False);
    Assert.That(() => StringOpcodes.Handles(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Operations_AreTheOnesOfTheIssue()
    => Assert.That(StringOpcodes.Operations.Select(op => op.ToString()), Is.EquivalentTo(new[] { "StrLen", "StrAt", "StrSlice", "StrEq", "StrCmp", "StrFromUnits", "StrUnits", "StrFromScalar", "StrLiteral" }));

  [Test]
  public void Helpers_RefuseATypeThatIsNoEncodedString() {
    Assert.That(() => StringOpcodes.ElementType(IrType.String, IndexUnit.CodeUnit), Throws.ArgumentException);
    Assert.That(StringOpcodes.ElementType(IrType.String, IndexUnit.Scalar), Is.EqualTo(IrType.U32));
    Assert.That(() => StringOpcodes.SliceType(IrType.String, IndexUnit.CodeUnit, SliceBoundary.Trap), Throws.ArgumentException);
    Assert.That(() => StringOpcodes.Literal(IrType.String, "a"), Throws.ArgumentException);
    Assert.That(() => StringOpcodes.ElementType(null!, IndexUnit.Scalar), Throws.ArgumentNullException);
    Assert.That(() => StringOpcodes.SliceType(null!, IndexUnit.Scalar, SliceBoundary.Trap), Throws.ArgumentNullException);
    Assert.That(() => StringOpcodes.Literal(null!, "a"), Throws.ArgumentNullException);
  }

  [Test]
  public void Evaluators_RefuseNull() {
    var text = T(Utf8, 0x61);
    Assert.That(() => StringEvaluators.Evaluate(null!, []), Throws.ArgumentNullException);
    Assert.That(() => StringEvaluators.Evaluate(Text(Utf8, "a"), null!), Throws.ArgumentNullException);
    Assert.That(() => StringEvaluators.Length(null!, IndexUnit.Scalar), Throws.ArgumentNullException);
    Assert.That(() => StringEvaluators.At(null!, 0, IndexUnit.Scalar), Throws.ArgumentNullException);
    Assert.That(() => StringEvaluators.Slice(null!, 0, 0, IndexUnit.Scalar, SliceBoundary.Trap), Throws.ArgumentNullException);
    Assert.That(() => StringEvaluators.Compare(null!, text), Throws.ArgumentNullException);
    Assert.That(() => StringEvaluators.Compare(text, null!), Throws.ArgumentNullException);
  }

  /// <summary>An array of u16 handed over as a char[] is taken as its code units.</summary>
  [Test]
  public void FromUnits_TakesTheArraysACallerHandsOver() {
    var units = new IrLocal("units", IrType.Array(IrType.U16));
    var function = new IrFunction("F", true, Type(Utf16), [units], [],
      new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrFromUnits, Type(Utf16), [new IrLocalRef(units), StringOpcodes.Policy(UnitsPolicy.Validate)]))]));
    var module = new IrModule("M", [function]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", [new[] { 'h', 'i' }]), Is.EqualTo(IrText.Of(Utf16, "hi")));
    Assert.That(IrInterpreter.Call(module, "F", [new ushort[] { 0x68 }]), Is.EqualTo(IrText.Of(Utf16, "h")));
  }

  /// <summary>The boundary: a string argument is an <see cref="IrText"/> of the parameter's encoding, well formed when the type says so.</summary>
  [Test]
  public void Arguments_AreTextsOfTheParametersEncoding() {
    IrModule Identity(IrType type) {
      var parameter = new IrLocal("s", type);
      return new("M", [new IrFunction("F", true, type, [parameter], [], new IrBlock([new IrReturn(new IrLocalRef(parameter))]))]);
    }

    var strict = Identity(Type(Utf8));
    var loose = Identity(Type(Utf8, false));
    var malformed = T(Utf8, 0xC3);
    Assert.That(IrVerifier.Verify(strict), Is.Empty);
    Assert.That(IrInterpreter.Call(strict, "F", [IrText.Of(Utf8, "a")]), Is.EqualTo(IrText.Of(Utf8, "a")));
    Assert.That(() => IrInterpreter.Call(strict, "F", [malformed]), Throws.ArgumentException);
    Assert.That(() => IrInterpreter.Call(strict, "F", [IrText.Of(Utf16, "a")]), Throws.ArgumentException);
    Assert.That(() => IrInterpreter.Call(strict, "F", ["a"]), Throws.ArgumentException);
    Assert.That(IrInterpreter.Call(loose, "F", [malformed]), Is.EqualTo(malformed));
  }

  [Test]
  public void Type_IsAStorableValueWithItsEncoding() {
    var type = Type(Utf16, false);
    Assert.That((type.ToString(), Type(Utf8).ToString(), type.IsEncodedString, type.IsString, type.IsStorable, type.Encoding, type.Validated),
      Is.EqualTo(("string<utf16le>[unvalidated]", "string<utf8>", true, false, true, Utf16, false)));
    Assert.That(Type(Utf8), Is.EqualTo(IrType.EncodedString(Utf8, true)).And.Not.EqualTo(Type(Utf8, false)).And.Not.EqualTo(Type(TextEncoding.Ascii)));
    Assert.That((IrType.String.Encoding, IrType.String.Validated, IrType.String.IsEncodedString), Is.EqualTo(((TextEncoding?)null, false, false)));
  }

  /// <summary>A value is its encoding and its units: equal, hashed and written by both, and an 8-bit encoding holds no wider unit.</summary>
  [Test]
  public void Text_IsAValueOfEncodingAndUnits() {
    var text = IrText.Of(Utf8, "né");
    Assert.Multiple(() => {
      Assert.That(text, Is.EqualTo(new IrText(Utf8, [0x6E, 0xC3, 0xA9])));
      Assert.That(text.GetHashCode(), Is.EqualTo(new IrText(Utf8, [0x6E, 0xC3, 0xA9]).GetHashCode()));
      Assert.That(text, Is.Not.EqualTo(new IrText(TextEncoding.Latin1, [0x6E, 0xC3, 0xA9])));
      Assert.That(text.Equals("né"), Is.False);
      object boxed = text;
      Assert.That(boxed.Equals(null), Is.False);
      Assert.That(text.ToString(), Is.EqualTo("utf8[6E C3 A9]"));
      Assert.That(IrText.Of(Utf16, "n").ToString(), Is.EqualTo("utf16le[006E]"));
      Assert.That(new IrText(Utf8, []).ToString(), Is.EqualTo("utf8[]"));
      Assert.That(text.Scalars, Is.EqualTo(new[] { 0x6E, 0xE9 }));
      Assert.That(new IrText(Utf16, [0xD800]).IsWellFormed, Is.False);
      Assert.That(() => new IrText(Utf8, [0x100]), Throws.ArgumentException);
      Assert.That(new IrText(Utf16, [0x100]).Units, Is.EqualTo(new ushort[] { 0x100 }));
      Assert.That(() => IrText.Of(Utf8, null!), Throws.ArgumentNullException);
      Assert.That(() => IrText.Of(Utf8, new string((char)0xD800, 1)), Throws.ArgumentException);
      Assert.That(() => IrText.Of(TextEncoding.Ascii, "é"), Throws.ArgumentException);
      Assert.That(IrText.Of(Utf16, "\U0001F600").Units, Is.EqualTo(new ushort[] { 0xD83D, 0xDE00 }));
    });
  }

  /// <summary>A name that is no encoding, or none at all, parses to nothing.</summary>
  [TestCase(null)]
  [TestCase("")]
  [TestCase("UTF8")]
  [TestCase("utf32")]
  public void Encoding_ParsesNoOtherName(string? name) => Assert.That(TextEncodings.Parse(name), Is.Null);

  /// <summary>A high surrogate at the end of UTF-16 units is an ill-formed subpart of one unit.</summary>
  [Test]
  public void Utf16_ALoneHighSurrogateAtTheEnd_IsOneReplacement()
    => Assert.That(Utf.Segments(Utf16, [0x41, 0xD800]).Select(segment => (segment.Length, segment.Scalar, segment.WellFormed)), Is.EqualTo(new[] { (1, 0x41, true), (1, 0xFFFD, false) }));

  /// <summary>The module format writes the encoding and whether the type is validated, and reads them back.</summary>
  [Test]
  public void ModuleFormat_RoundTripsTheType() {
    foreach (var type in TextEncodings.All.SelectMany(encoding => new[] { Type(encoding), Type(encoding, false) })) {
      var parameter = new IrLocal("s", type);
      var module = new IrModule("M", [new IrFunction("F", true, IrType.U64, [parameter], [],
        new IrBlock([new IrReturn(Length(new IrLocalRef(parameter), IndexUnit.Scalar))]))]);
      var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
      Assert.That(read.Functions[0].Parameters[0].Type, Is.EqualTo(type));
      Assert.That(IrInterpreter.Call(read, "F", [new IrText(type.Encoding!.Value, [0x41])]), Is.EqualTo(1UL));
    }
  }

  /// <summary>A constant string is static: it may initialize a global of the module.</summary>
  [Test]
  public void Literal_MayInitializeAGlobal() {
    var global = new IrGlobal("g", Type(Utf8), Text(Utf8, "hi"));
    var module = new IrModule("M", [new IrFunction("F", true, Type(Utf8), [], [], new IrBlock([new IrReturn(new IrGlobalRef(global))]))]) { Globals = [global] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(IrText.Of(Utf8, "hi")));
  }

  /// <summary>
  /// Test design 11: the byte-string operations of PowerBASIC's <c>STRINGS.BAS</c> (PB-Compiler, pinned in
  /// <c>tests/fixtures/ir/string</c>) re-expressed on <c>string&lt;latin1&gt;</c>: the lines of
  /// <c>STRINGS.expected</c> that print LEN, LEFT$, RIGHT$, MID$, CHR$ and ASC and the assignment to MID$.
  /// UCASE$, LCASE$, INSTR, STR$, VAL, STRING$ and SPACE$ are library functions, not operations of the IR.
  /// </summary>
  [Test]
  public void PowerBasicStrings_GiveTheLinesOfStringsExpected() {
    var expected = File.ReadAllLines(Path.Combine(Polypiler.Prototype.Testing.PrototypeFixture.RepositoryRoot, "tests", "fixtures", "ir", "string", "STRINGS.expected"));
    const TextEncoding Latin1 = TextEncoding.Latin1;
    var a = Text(Latin1, "HELLO");
    var b = Concat(a, Text(Latin1, ", "), Text(Latin1, "WORLD"));
    string Shown(object? value) => value is IrText text ? string.Concat(text.Scalars.Select(char.ConvertFromUtf32)) : $" {value}";
    IrIntrinsic Mid(IrExpr text, long start, long length) => Slice(text, start - 1, length, IndexUnit.CodeUnit, SliceBoundary.Trap);
    var length = (long)(ulong)Run(Length(b, IndexUnit.CodeUnit))!;
    var lines = new[] {
      Shown(Run(b)),
      Shown(length),
      Shown(Run(Mid(b, 1, 5))),
      Shown(Run(Mid(b, length - 4, 5))),
      Shown(Run(Mid(b, 8, 5))),
      $"{Shown(Run(FromScalar(Latin1, 65)))}{Shown(Run(At(Text(Latin1, "A"), 0, IndexUnit.CodeUnit)))}",
      Shown(Run(Concat(Text(Latin1, "HOWDY"), Slice(b, 5, length - 5, IndexUnit.CodeUnit, SliceBoundary.Trap))))
    };
    Assert.That(lines, Is.EqualTo(new[] { expected[0], expected[1], expected[2], expected[3], expected[4], expected[7], expected[11] }));
  }

  /// <summary>The text of a constant: scalars, code units and the escapes.</summary>
  [TestCase(TextEncoding.Utf8, "né", "6EC3A9")]
  [TestCase(TextEncoding.Utf8, "\\u{1F600}", "F09F9880")]
  [TestCase(TextEncoding.Utf8, "\U0001F600", "F09F9880")]
  [TestCase(TextEncoding.Utf8, "\\xC3\\x28", "C328")]
  [TestCase(TextEncoding.Utf8, "\\\\\\\"", "5C22")]
  [TestCase(TextEncoding.Utf8, "", "-")]
  [TestCase(TextEncoding.Latin1, "\\u{E9}", "E9")]
  [TestCase(TextEncoding.Utf16Le, "\\xD800", "00D800")]
  public void Literal_WritesItsCodeUnits(TextEncoding encoding, string body, string units) {
    var parsed = StringLiterals.Parse(encoding, body);
    Assert.That(encoding == TextEncoding.Utf16Le ? "00" + Hex(parsed, 4) : Hex(parsed), Is.EqualTo(units));
  }

  [TestCase(TextEncoding.Utf8, "\\q")]
  [TestCase(TextEncoding.Utf8, "\\")]
  [TestCase(TextEncoding.Utf8, "\\xC")]
  [TestCase(TextEncoding.Utf8, "\\xZZ")]
  [TestCase(TextEncoding.Utf8, "\\u{}")]
  [TestCase(TextEncoding.Utf8, "\\u{1234567}")]
  [TestCase(TextEncoding.Utf8, "\\u1234")]
  [TestCase(TextEncoding.Utf8, "\\u{D800}")]
  [TestCase(TextEncoding.Utf8, "\\u{110000}")]
  [TestCase(TextEncoding.Ascii, "é")]
  [TestCase(TextEncoding.Utf8, "\\u{12")]
  public void Literal_RefusesAMalformedEscape(TextEncoding encoding, string body)
    => Assert.That(() => StringLiterals.Parse(encoding, body), Throws.TypeOf<FormatException>());

  /// <summary>A lone surrogate of the .NET text is no scalar. Built here: an attribute would store it as U+FFFD.</summary>
  [Test]
  public void Literal_RefusesALoneSurrogate()
    => Assert.That(() => StringLiterals.Parse(Utf8, new string((char)0xD800, 1)), Throws.TypeOf<FormatException>());

  [Test]
  public void Literal_RefusesNull() => Assert.That(() => StringLiterals.Parse(Utf8, null!), Throws.ArgumentNullException);

}
