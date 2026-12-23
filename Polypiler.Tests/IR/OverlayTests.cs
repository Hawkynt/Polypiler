using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// Bit casts, overlay unions and checked pointer reinterpretation (#375, <c>docs/reference/overlays.md</c>): the
/// typing and the verifier's rules PLY0159 to PLY0161, the interpreter's bytes in both byte orders, the traps of
/// a reinterpreted pointer, the module format and every backend refusing them. Each test names the row of the
/// issue's test design it covers.
/// </summary>
[TestFixture]
public sealed class OverlayTests {

  private static readonly IrType _bcd = IrType.U8.As(IrLogicalType.Bcd);

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic Bytes(params byte[] bytes)
    => Op(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U8), [.. bytes.Select(value => (IrExpr)new IrConst(IrType.U8, value))]);

  private static IrIntrinsic Cast(IrType type, IrExpr operand) => Op(IrIntrinsicOp.BitCast, type, operand);

  private static IrModule Module(IrType returns, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, params IrStmt[] body)
    => new("Overlays", [new IrFunction("F", true, returns, parameters, locals, new IrBlock(body))]);

  private static IReadOnlyList<Diagnostic> Diagnostics(IrModule module) => IrVerifier.Verify(module);

  private static object? Run(IrModule module, params object[] arguments) {
    Assert.That(Diagnostics(module).Select(diagnostic => diagnostic.Message), Is.Empty);
    return IrInterpreter.Call(module, "F", arguments);
  }

  private static IrTrap Trapped(IrModule module, params object[] arguments) {
    Assert.That(Diagnostics(module).Select(diagnostic => diagnostic.Message), Is.Empty);
    return Assert.Throws<IrTrapException>(() => IrInterpreter.Call(module, "F", arguments))!.Trap;
  }

  /// <summary>A function that bit casts its one parameter of one type to another.</summary>
  private static IrModule Casting(IrType from, IrType to, IrIntrinsicOp op = IrIntrinsicOp.BitCast) {
    var value = new IrLocal("v", from);
    return Module(to, [value], [], new IrReturn(Op(op, to, new IrLocalRef(value))));
  }

  // ---------------------------------------------------------------- bit casts

  /// <summary>Test design 1 and the first scenario: the bits of a float, of a word as a float and of a negative zero.</summary>
  [Test]
  public void BitCast_PreservesBits() {
    Assert.That(Run(Casting(IrType.F32, IrType.U32), 1.0f), Is.EqualTo(0x3F800000u));
    Assert.That(Run(Casting(IrType.U32, IrType.F32), 0xC0000000u), Is.EqualTo(-2.0f));
    Assert.That(Run(Casting(IrType.F64, IrType.U64), -0.0), Is.EqualTo(0x8000000000000000ul));
  }

  /// <summary>Test design 2: integer to integer of the other signedness, integer to float and back, every width.</summary>
  [TestCase("i8", "u8", -1L, 255L)]
  [TestCase("u8", "i8", 128L, -128L)]
  [TestCase("i16", "u16", -2L, 65534L)]
  [TestCase("u16", "i16", 0x8000L, -32768L)]
  [TestCase("i32", "u32", -1L, 4294967295L)]
  [TestCase("u32", "i32", 0x80000000L, -2147483648L)]
  [TestCase("i64", "u64", -1L, -1L)]
  [TestCase("u64", "i64", -2L, -2L)]
  [TestCase("i32", "f32", 0x40490FDBL, 0x40490FDBL)]
  [TestCase("i64", "f64", 0x400921FB54442D18L, 0x400921FB54442D18L)]
  public void BitCast_KeepsEveryBitBetweenEveryPairClass(string from, string to, long input, long bits) {
    var (source, target) = (Type(from), Type(to));
    var value = Box(source, input);
    var result = Run(Casting(source, target), value)!;
    Assert.That(Bits(result), Is.EqualTo(bits));
    Assert.That(Bits(Run(Casting(target, source), result)!), Is.EqualTo(Bits(value)), "and back");
  }

  /// <summary>Test design 8: a NaN payload and a signalling NaN come through a bit cast unchanged, both ways.</summary>
  [TestCase(0x7FA00001u)]
  [TestCase(0x7FC00001u)]
  [TestCase(0xFF800001u)]
  public void BitCast_KeepsNanPayloads(uint bits) {
    var single = BitConverter.UInt32BitsToSingle(bits);
    Assert.That(BitConverter.SingleToUInt32Bits((float)Run(Casting(IrType.U32, IrType.F32), bits)!), Is.EqualTo(bits));
    Assert.That(Run(Casting(IrType.F32, IrType.U32), single), Is.EqualTo(bits));
  }

  /// <summary>Test design 8 for doubles: the payload of a signalling NaN.</summary>
  [Test]
  public void BitCast_KeepsTheDoublePayload() {
    const ulong bits = 0x7FF4000000000001ul;
    Assert.That(BitConverter.DoubleToUInt64Bits((double)Run(Casting(IrType.U64, IrType.F64), bits)!), Is.EqualTo(bits));
  }

  /// <summary>Test design 9 and the scenario "Widths must match".</summary>
  [TestCase("f64", "u32", "'BitCast' from f64 (64 bits) to u32 (32 bits): widths differ")]
  [TestCase("u8", "u16", "'BitCast' from u8 (8 bits) to u16 (16 bits): widths differ")]
  [TestCase("bool", "u16", "'BitCast' from bool (8 bits) to u16 (16 bits): widths differ")]
  public void BitCast_OfTwoWidths_IsPly0159(string from, string to, string message) {
    var diagnostics = Diagnostics(Casting(Type(from), Type(to)));
    Assert.That(diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { ("PLY0159", message) }));
    Assert.That(diagnostics[0].Severity, Is.EqualTo(DiagnosticSeverity.Error));
  }

  /// <summary>The validated form of two widths is PLY0159 as well.</summary>
  [Test]
  public void BitCastValidated_OfTwoWidths_IsPly0159()
    => Assert.That(Diagnostics(Casting(IrType.U16, _bcd, IrIntrinsicOp.BitCastValidated)).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0159" }));

  /// <summary>Test design 10 and the scenario "A destination with invalid patterns needs validation".</summary>
  [Test]
  public void BitCast_ToATypeWithInvalidPatterns_IsPly0161() {
    Assert.That(Diagnostics(Casting(IrType.U8, _bcd)).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { ("PLY0161", "'BitCast' to u8'Bcd needs [validate …]: not every bit pattern is a u8'Bcd") }));
    Assert.That(Diagnostics(Casting(IrType.U8, IrType.Bool)).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { ("PLY0161", "'BitCast' to bool needs [validate …]: not every bit pattern is a bool") }));
  }

  /// <summary>Test design 10: the validated form traps for a pattern that is no value and takes every other.</summary>
  [Test]
  public void BitCastValidated_TrapsForAnInvalidPattern() {
    var bcd = Casting(IrType.U8, _bcd, IrIntrinsicOp.BitCastValidated);
    Assert.That(Trapped(bcd, (byte)0x1A), Is.EqualTo(IrTrap.InvalidCast));
    Assert.That(Trapped(bcd, (byte)0xA1), Is.EqualTo(IrTrap.InvalidCast));
    Assert.That(Run(bcd, (byte)0x99), Is.EqualTo((byte)0x99));
    Assert.That(Run(bcd, (byte)0x00), Is.EqualTo((byte)0x00));

    var truth = Casting(IrType.U8, IrType.Bool, IrIntrinsicOp.BitCastValidated);
    Assert.That((Run(truth, (byte)0), Run(truth, (byte)1)), Is.EqualTo((false, true)));
    Assert.That(Trapped(truth, (byte)2), Is.EqualTo(IrTrap.InvalidCast));
    Assert.That(Run(Casting(IrType.Bool, IrType.U8), true), Is.EqualTo((byte)1));
  }

  /// <summary>The typing: a bit cast takes one number or truth value; pointers, strings and arrays are ill-typed.</summary>
  [Test]
  public void BitCast_OfAnythingButANumberOrATruthValue_IsIllTyped() {
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.BitCast, IrType.U32, [IrType.F32]), Is.True);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.BitCastValidated, IrType.Bool, [IrType.U8]), Is.True);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.BitCast, IrType.U64, [IrType.Pointer(IrType.U8)]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.BitCast, IrType.Pointer(IrType.U8), [IrType.U64]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.BitCast, IrType.U32, [IrType.String]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.BitCast, IrType.U32, [IrType.F32, IrType.F32]), Is.False);
    Assert.That(Diagnostics(Casting(IrType.String, IrType.U64)).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0100" }));
  }

  /// <summary>A bit cast is pure and never traps; the validated form and a reinterpretation may trap.</summary>
  [Test]
  public void BitCast_IsTrapFree_AndTheCheckedFormsAreNot() {
    var value = new IrLocalRef(new IrLocal("v", IrType.F32));
    Assert.That(IrPurity.IsTrapFreeNode(Cast(IrType.U32, value)), Is.True);
    Assert.That(IrPurity.IsTrapFreeNode(Op(IrIntrinsicOp.BitCastValidated, IrType.U32, value)), Is.False);
    Assert.That(IrPurity.IsTrapFreeNode(Op(IrIntrinsicOp.PointerReinterpret, IrType.Pointer(IrType.U32), new IrLocalRef(new IrLocal("p", IrType.Pointer(IrType.U8))))), Is.False);
  }

  // ---------------------------------------------------------------- overlay unions

  private static IrStructType Union(string name, IrByteOrder order, int size, params (string Name, IrType Type, int Count)[] fields)
    => new(name, [.. fields.Select(field => new IrField(field.Name, field.Type, false))]) {
      Overlay = new IrOverlay(order, size, [.. fields.Select(field => field.Count)])
    };

  private static IrStructType Word(IrByteOrder order) => Union("W", order, 0, ("word", IrType.U32, 0), ("bytes", IrType.Array(IrType.U8), 4));

  /// <summary>Stores a value to one field of a fresh union and reads another.</summary>
  private static IrModule StoreThenRead(IrStructType union, string stored, IrExpr value, string read) {
    var u = new IrLocal("u", IrType.Struct(union));
    var (into, from) = (union.Fields.Single(field => field.Name == stored), union.Fields.Single(field => field.Name == read));
    return Module(from.Type, [], [u],
      new IrDeclare(u, new IrStructDefault(u.Type)),
      new IrFieldStore(new IrLocalRef(u), into, value),
      new IrReturn(new IrFieldLoad(new IrLocalRef(u), from))) with { Types = [union] };
  }

  /// <summary>The scenario "A union read sees the stored bytes in the profile's byte order".</summary>
  [TestCase(IrByteOrder.Little, new byte[] { 0x44, 0x33, 0x22, 0x11 })]
  [TestCase(IrByteOrder.Big, new byte[] { 0x11, 0x22, 0x33, 0x44 })]
  public void AUnionRead_SeesTheStoredBytesInItsByteOrder(IrByteOrder order, byte[] bytes) {
    var union = Word(order);
    Assert.That(Run(StoreThenRead(union, "word", new IrConst(IrType.U32, 0x11223344L), "bytes")), Is.EqualTo(bytes));
    Assert.That(Run(StoreThenRead(union, "bytes", Bytes([.. bytes]), "word")), Is.EqualTo(0x11223344u));
  }

  /// <summary>Test design 3: the size of members of three sizes, and the half of the widest a narrower field reads.</summary>
  [TestCase(IrByteOrder.Little, 0x55667788u, (byte)0x88)]
  [TestCase(IrByteOrder.Big, 0x11223344u, (byte)0x11)]
  public void AUnionOfThreeSizes_HoldsTheLargest_AndANarrowerFieldReadsItsBytes(IrByteOrder order, uint word, byte low) {
    var union = Union("Q", order, 0, ("b", IrType.U8, 0), ("w", IrType.U32, 0), ("q", IrType.U64, 0));
    var stored = new IrConst(IrType.U64, 0x1122334455667788L);
    Assert.That(IrOverlays.SizeOf(union), Is.EqualTo(8));
    Assert.That(Run(StoreThenRead(union, "q", stored, "w")), Is.EqualTo(word));
    Assert.That(Run(StoreThenRead(union, "q", stored, "b")), Is.EqualTo(low));
    Assert.That(Run(StoreThenRead(union, "q", stored, "q")), Is.EqualTo(0x1122334455667788ul));
  }

  /// <summary>A store writes its own bytes only: the bytes beyond a narrow field keep what was stored before.</summary>
  [Test]
  public void AStore_KeepsTheBytesBeyondItsField() {
    var union = Union("Q", IrByteOrder.Little, 0, ("b", IrType.U8, 0), ("q", IrType.U64, 0));
    var u = new IrLocal("u", IrType.Struct(union));
    var module = Module(IrType.U64, [], [u],
      new IrDeclare(u, new IrStructDefault(u.Type)),
      new IrFieldStore(new IrLocalRef(u), union.Fields[1], new IrConst(IrType.U64, 0x1122334455667788L)),
      new IrFieldStore(new IrLocalRef(u), union.Fields[0], new IrConst(IrType.U8, 0xFFL)),
      new IrReturn(new IrFieldLoad(new IrLocalRef(u), union.Fields[1]))) with { Types = [union] };
    Assert.That(Run(module), Is.EqualTo(0x11223344556677FFul));
  }

  /// <summary>The fields of every number type, floats and signed integers included, read back what was stored.</summary>
  [TestCase("i8", -5L)]
  [TestCase("i16", -300L)]
  [TestCase("i32", -70000L)]
  [TestCase("i64", long.MinValue)]
  [TestCase("f32", 0x3F800000L)]
  [TestCase("f64", 0x3FF0000000000000L)]
  public void AField_ReadsBackItsStore(string name, long input) {
    var type = Type(name);
    var union = Union("N", IrByteOrder.Big, 8, ("n", type, 0), ("q", IrType.U64, 0));
    Assert.That(Bits(Run(StoreThenRead(union, "n", new IrConst(type, input), "n"))!), Is.EqualTo(Bits(Box(type, input))));
  }

  /// <summary>A union is made by its default, all bytes 0; copies are values, and two unions with the same bytes are equal.</summary>
  [Test]
  public void AUnion_IsAValueOfItsBytes() {
    var union = Word(IrByteOrder.Little);
    var type = IrType.Struct(union);
    var (u, v) = (new IrLocal("u", type), new IrLocal("v", type));
    var module = Module(IrType.Bool, [], [u, v],
      new IrDeclare(u, new IrStructDefault(type)),
      new IrDeclare(v, new IrLocalRef(u)),
      new IrFieldStore(new IrLocalRef(u), union.Fields[0], new IrConst(IrType.U32, 7)),
      new IrIf(new IrStructEquals(new IrLocalRef(u), new IrLocalRef(v)), new IrBlock([new IrReturn(new IrConst(IrType.Bool, 0))]), null),
      new IrFieldStore(new IrLocalRef(v), union.Fields[1], Bytes(7, 0, 0, 0)),
      new IrReturn(new IrStructEquals(new IrLocalRef(u), new IrLocalRef(v)))) with { Types = [union] };
    Assert.That(Run(module), Is.EqualTo(true));
    Assert.That(Run(StoreThenRead(union, "bytes", Bytes(1, 2, 3, 4), "bytes")), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
  }

  /// <summary>An array of another length than the field's count traps; the read of a fresh union is all zero.</summary>
  [Test]
  public void AnArrayOfAnotherLength_Traps() {
    var union = Word(IrByteOrder.Little);
    var parameter = new IrLocal("a", IrType.Array(IrType.U8));
    var u = new IrLocal("u", IrType.Struct(union));
    var module = Module(IrType.U32, [parameter], [u],
      new IrDeclare(u, new IrStructDefault(u.Type)),
      new IrFieldStore(new IrLocalRef(u), union.Fields[1], new IrLocalRef(parameter)),
      new IrReturn(new IrFieldLoad(new IrLocalRef(u), union.Fields[0]))) with { Types = [union] };
    Assert.That(Trapped(module, new byte[3]), Is.EqualTo(IrTrap.ArgumentOutOfRange));
    Assert.That(Trapped(module, new byte[5]), Is.EqualTo(IrTrap.ArgumentOutOfRange));
    Assert.That(Run(module, new byte[4]), Is.EqualTo(0u));
  }

  /// <summary>Making a union with the arguments of a struct is ill-typed: it is made by its default alone.</summary>
  [Test]
  public void MakingAUnionFromItsFields_IsIllTyped() {
    var union = Word(IrByteOrder.Little);
    var module = Module(IrType.Struct(union), [], [], new IrReturn(new IrStructNew(IrType.Struct(union), [new IrConst(IrType.U32, 1), new IrNewArray(IrType.Array(IrType.U8), new IrConst(IrType.I32, 4))]))) with { Types = [union] };
    Assert.That(Diagnostics(module).Select(diagnostic => diagnostic.Message), Has.Some.Contains("the overlay union W is made by its default and written field by field"));
  }

  /// <summary>Test design 7 at declaration: a field that takes more bytes than the stated size is PLY0160, one that ends at it is not.</summary>
  [Test]
  public void AFieldBeyondTheStatedSize_IsPly0160() {
    var fits = Union("S", IrByteOrder.Little, 4, ("w", IrType.U32, 0), ("h", IrType.Array(IrType.U16), 2));
    var beyond = Union("T", IrByteOrder.Little, 2, ("w", IrType.U32, 0), ("b", IrType.U8, 0));
    var array = Union("A", IrByteOrder.Little, 4, ("h", IrType.Array(IrType.U16), 3));
    Assert.That(Diagnostics(new IrModule("M", []) { Types = [fits] }), Is.Empty);
    Assert.That(Diagnostics(new IrModule("M", []) { Types = [beyond] }).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { ("PLY0160", "overlay of u32 at offset 0 exceeds the 2 bytes of 'T'") }));
    Assert.That(Diagnostics(new IrModule("M", []) { Types = [array] }).Select(diagnostic => diagnostic.Message),
      Is.EqualTo(new[] { "overlay of u16[3] at offset 0 exceeds the 4 bytes of 'A'" }));
  }

  /// <summary>Test design 10 and 11 at declaration: a field of bool, a BCD byte or a pointer is PLY0161.</summary>
  [TestCase("bool")]
  [TestCase("bcd")]
  [TestCase("pointer")]
  public void AFieldWithInvalidPatternsOrAPointer_IsPly0161(string kind) {
    var type = kind switch { "bool" => IrType.Bool, "bcd" => _bcd, _ => IrType.Pointer(IrType.U8) };
    var union = Union("P", IrByteOrder.Little, 0, ("p", type, 0), ("n", IrType.U64, 0));
    Assert.That(Diagnostics(new IrModule("M", []) { Types = [union] }).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { ("PLY0161", $"'P.p' to {type} needs [validate …]: not every bit pattern is a {type}") }));
  }

  /// <summary>A declaration whose counts do not match its fields, or whose field holds no number, is ill-typed.</summary>
  [Test]
  public void AMalformedDeclaration_IsIllTyped() {
    var counts = new IrStructType("C", [new IrField("a", IrType.U8, false)]) { Overlay = new IrOverlay(IrByteOrder.Little, 0, [0, 0]) };
    var negative = new IrStructType("N", [new IrField("a", IrType.U8, false)]) { Overlay = new IrOverlay(IrByteOrder.Little, -1, [0]) };
    var text = Union("T", IrByteOrder.Little, 0, ("s", IrType.String, 0));
    var empty = Union("E", IrByteOrder.Little, 0, ("a", IrType.Array(IrType.U8), 0));
    var uncounted = Union("U", IrByteOrder.Little, 0, ("n", IrType.U8, 3));
    Assert.That(Diagnostics(new IrModule("M", []) { Types = [counts] }).Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "ill-typed IR in 'C': the overlay union states 2 counts and the size 0 for 1 fields" }));
    Assert.That(Diagnostics(new IrModule("M", []) { Types = [negative] }).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0100" }));
    foreach (var union in new[] { text, empty, uncounted })
      Assert.That(Diagnostics(new IrModule("M", []) { Types = [union] }).Select(diagnostic => diagnostic.Message), Has.Some.Contains("of the overlay union has the type"), union.Name);
  }

  /// <summary>The size rounds the largest field up to the largest alignment, and the rules of the patterns.</summary>
  [Test]
  public void TheSize_AndThePatterns() {
    Assert.That(IrOverlays.SizeOf(Union("R", IrByteOrder.Little, 0, ("b", IrType.Array(IrType.U8), 5), ("w", IrType.U32, 0))), Is.EqualTo(8));
    Assert.That(IrOverlays.SizeOf(Union("S", IrByteOrder.Little, 12, ("w", IrType.U32, 0))), Is.EqualTo(12));
    Assert.That(IrOverlays.SizeOf(Union("E", IrByteOrder.Little, 0)), Is.EqualTo(0));
    Assert.That((IrOverlays.StorageBits(IrType.Bool), IrOverlays.StorageBits(IrType.F64), IrOverlays.StorageBits(IrType.String)), Is.EqualTo((8, 64, 0)));
    Assert.That((IrOverlays.IsValue(_bcd, 0x99), IrOverlays.IsValue(_bcd, 0x9A), IrOverlays.IsValue(IrType.Bool, 1), IrOverlays.IsValue(IrType.U8, 0xFF)), Is.EqualTo((true, false, true, true)));
    Assert.That((IrOverlays.HasInvalidPatterns(_bcd), IrOverlays.HasInvalidPatterns(IrType.U8)), Is.EqualTo((true, false)));
    Assert.That(_bcd.ToString(), Is.EqualTo("u8'Bcd"));
    var overlay = new IrOverlay(IrByteOrder.Big, 4, [0, 2]);
    Assert.That(overlay, Is.EqualTo(new IrOverlay(IrByteOrder.Big, 4, [0, 2])).And.Not.EqualTo(new IrOverlay(IrByteOrder.Big, 4, [0, 3])));
    Assert.That(overlay.GetHashCode(), Is.EqualTo(new IrOverlay(IrByteOrder.Big, 4, [0, 2]).GetHashCode()));
    Assert.That(overlay.Equals(null), Is.False);
  }

  // ---------------------------------------------------------------- reinterpretation

  /// <summary>Pins a byte array at an index and reinterprets the pointer as a pointer to <paramref name="element"/>, then loads it.</summary>
  private static IrModule Reinterpreting(IrType element) {
    var (array, index) = (new IrLocal("a", IrType.Array(IrType.U8)), new IrLocal("i", IrType.I32));
    var (bytes, words) = (new IrLocal("p", IrType.Pointer(IrType.U8)), new IrLocal("q", IrType.Pointer(element)));
    return Module(element, [array, index], [bytes, words],
      new IrDeclare(bytes, Op(IrIntrinsicOp.Pin, bytes.Type, new IrLocalRef(array), new IrLocalRef(index))),
      new IrDeclare(words, Op(IrIntrinsicOp.PointerReinterpret, words.Type, new IrLocalRef(bytes))),
      new IrReturn(Op(IrIntrinsicOp.PointerLoad, element, new IrLocalRef(words))));
  }

  /// <summary>Test design 6 and the scenario "A misaligned reinterpretation traps": offsets 0 to 3 of a 16-byte region.</summary>
  [TestCase(0, false)]
  [TestCase(1, true)]
  [TestCase(2, true)]
  [TestCase(3, true)]
  [TestCase(4, false)]
  public void AReinterpretation_TrapsWhenMisaligned(int offset, bool traps) {
    var module = Reinterpreting(IrType.U32);
    var region = Enumerable.Range(0, 16).Select(index => (byte)index).ToArray();
    if (traps)
      Assert.That(Trapped(module, region, offset), Is.EqualTo(IrTrap.InvalidCast));
    else
      Assert.That(Run(module, region, offset), Is.EqualTo(BitConverter.ToUInt32(region, offset)));
  }

  /// <summary>Test design 7 at run time: an element that ends at the region's end is read, one a byte beyond traps.</summary>
  [Test]
  public void AReinterpretation_TrapsWhenItsElementLeavesTheRegion() {
    var module = Reinterpreting(IrType.U16);
    var region = new byte[] { 1, 2, 3, 4, 5 };
    Assert.That(Run(module, region, 2), Is.EqualTo((ushort)0x0403));
    Assert.That(Trapped(module, region, 4), Is.EqualTo(IrTrap.InvalidCast));
    Assert.That(Trapped(Reinterpreting(IrType.U32), new byte[6], 4), Is.EqualTo(IrTrap.InvalidCast));
  }

  /// <summary>The null pointer traps with NullReference: fixed of an empty array gives it.</summary>
  [Test]
  public void AReinterpretationOfNull_TrapsWithNullReference() {
    var array = new IrLocal("a", IrType.Array(IrType.U8));
    var (bytes, words) = (new IrLocal("p", IrType.Pointer(IrType.U8)), new IrLocal("q", IrType.Pointer(IrType.U32)));
    var module = Module(IrType.Void, [array], [bytes, words],
      new IrDeclare(bytes, Op(IrIntrinsicOp.Pin, bytes.Type, new IrLocalRef(array))),
      new IrDeclare(words, Op(IrIntrinsicOp.PointerReinterpret, words.Type, new IrLocalRef(bytes))));
    Assert.That(Trapped(module, Array.Empty<byte>()), Is.EqualTo(IrTrap.NullReference));
  }

  /// <summary>The typing: a pointer to a pointer of a number type.</summary>
  [Test]
  public void AReinterpretation_TakesAPointerToAPointerOfANumber() {
    var bytes = IrType.Pointer(IrType.U8);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PointerReinterpret, IrType.Pointer(IrType.F64), [bytes]), Is.True);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PointerReinterpret, IrType.Pointer(IrType.Void), [bytes]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PointerReinterpret, IrType.U64, [bytes]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PointerReinterpret, IrType.Pointer(IrType.U32), [IrType.U64]), Is.False);
  }

  /// <summary>
  /// Test design 5 and the scenario "A byte slice reinterpreted as words drops the remainder", held against
  /// <see cref="MemoryMarshal.Cast{TFrom, TTo}(Span{TFrom})"/> for 0 to 64 bytes and elements of 2, 4 and 8 bytes.
  /// </summary>
  [Test]
  public void AViewReinterpretation_DropsTheRemainder_AsMemoryMarshalCastDoes() {
    var mismatches = new List<string>();
    foreach (var (element, size) in new[] { (IrType.U16, 2), (IrType.U32, 4), (IrType.U64, 8) }) {
      var array = new IrLocal("a", IrType.Array(IrType.U8));
      var module = Module(IrType.I32, [array], [],
        new IrReturn(Op(IrIntrinsicOp.ViewLength, IrType.I32, Op(IrIntrinsicOp.Reinterpret, IrType.Span(element), Op(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), new IrLocalRef(array))))));
      Assert.That(Diagnostics(module), Is.Empty);
      for (var bytes = 0; bytes <= 64; ++bytes) {
        var expected = size switch {
          2 => MemoryMarshal.Cast<byte, ushort>(new byte[bytes].AsSpan()).Length,
          4 => MemoryMarshal.Cast<byte, uint>(new byte[bytes].AsSpan()).Length,
          _ => MemoryMarshal.Cast<byte, ulong>(new byte[bytes].AsSpan()).Length
        };
        if (!Equals(IrInterpreter.Call(module, "F", [new byte[bytes]]), expected))
          mismatches.Add($"{bytes} bytes as {element}");
      }
    }

    Assert.That(mismatches, Is.Empty);
  }

  // ---------------------------------------------------------------- aliasing

  /// <summary>A function that stores a word and loads it back through a pointer cast to <paramref name="read"/>.</summary>
  private static IrModule Aliased(IrAliasing aliasing, IrType read, IrIntrinsicOp cast = IrIntrinsicOp.PointerCast) {
    var array = new IrLocal("a", IrType.Array(IrType.U32));
    var pointer = new IrLocal("p", IrType.Pointer(IrType.U32));
    return Module(read, [array], [pointer],
      new IrDeclare(pointer, Op(IrIntrinsicOp.Pin, pointer.Type, new IrLocalRef(array))),
      new IrExprStmt(Op(IrIntrinsicOp.PointerStore, IrType.Void, new IrLocalRef(pointer), new IrConst(IrType.U32, 0x3F800000L))),
      new IrReturn(Op(IrIntrinsicOp.PointerLoad, read, Op(cast, IrType.Pointer(read), new IrLocalRef(pointer))))) with { Aliasing = aliasing };
  }

  /// <summary>Test design 4 and the scenario "Strict C aliasing forbids the read".</summary>
  [Test]
  public void StrictC_ForbidsAReadThroughAnIncompatibleType() {
    Assert.That(Run(Aliased(IrAliasing.Bytes, IrType.F32), new uint[] { 0 }), Is.EqualTo(1.0f));
    Assert.That(Diagnostics(Aliased(IrAliasing.StrictC, IrType.F32)).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { ("PLY0161", "overlay read of u32 through f32 is not allowed under aliasing(strict-c)") }));
    Assert.That(Diagnostics(Aliased(IrAliasing.StrictC, IrType.F32, IrIntrinsicOp.PointerReinterpret)).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0161" }));
  }

  /// <summary>Test design 4: a byte on either side, and the other signedness of one width, are always allowed.</summary>
  [TestCase("u8")]
  [TestCase("i8")]
  [TestCase("i32")]
  [TestCase("u32")]
  public void StrictC_AllowsBytesAndTheOtherSignedness(string read)
    => Assert.That(Diagnostics(Aliased(IrAliasing.StrictC, Type(read))), Is.Empty);

  /// <summary>A store through an incompatible type is refused as a load is.</summary>
  [Test]
  public void StrictC_ForbidsAStoreThroughAnIncompatibleType() {
    var array = new IrLocal("a", IrType.Array(IrType.F64));
    var pointer = new IrLocal("p", IrType.Pointer(IrType.F64));
    var module = Module(IrType.Void, [array], [pointer],
      new IrDeclare(pointer, Op(IrIntrinsicOp.Pin, pointer.Type, new IrLocalRef(array))),
      new IrExprStmt(Op(IrIntrinsicOp.PointerStore, IrType.Void, Op(IrIntrinsicOp.PointerCast, IrType.Pointer(IrType.I64), new IrLocalRef(pointer)), new IrConst(IrType.I64, 1)))) with { Aliasing = IrAliasing.StrictC };
    Assert.That(Diagnostics(module).Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "overlay read of f64 through i64 is not allowed under aliasing(strict-c)" }));
    Assert.That(Diagnostics(module with { Aliasing = IrAliasing.Bytes }), Is.Empty);
  }

  // ---------------------------------------------------------------- module format and backends

  /// <summary>Every node and declaration of #375 survives the module format, and a module without them writes no table.</summary>
  [Test]
  public void TheModuleFormat_RoundTripsUnionsCastsAndAliasing() {
    var union = Word(IrByteOrder.Big);
    var module = StoreThenRead(union, "word", Cast(IrType.U32, new IrConst(IrType.F32, 0x3F800000L)), "bytes") with { Aliasing = IrAliasing.StrictC };
    var written = IrModuleFormat.Write(module);
    var read = IrModuleFormat.Read(written);
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(written));
    Assert.That(read.Aliasing, Is.EqualTo(IrAliasing.StrictC));
    Assert.That(read.Types.OfType<IrStructType>().Single().Overlay, Is.EqualTo(union.Overlay));
    Assert.That(IrInterpreter.Call(read, "F", []), Is.EqualTo(new byte[] { 0x3F, 0x80, 0x00, 0x00 }));

    var plain = Casting(IrType.F32, IrType.U32);
    var bytes = IrModuleFormat.Write(plain);
    Assert.That(bytes, Is.EqualTo(IrModuleFormat.Write(plain with { Aliasing = IrAliasing.Bytes })));
    Assert.That(IrModuleFormat.Read(bytes).Aliasing, Is.EqualTo(IrAliasing.Bytes));
  }

  private static IEnumerable<TestCaseData> Backends() {
    yield return new TestCaseData("batch", (Func<IrModule, IReadOnlyList<Diagnostic>>)BatchEmitter.Check);
    yield return new TestCaseData("dos batch", (Func<IrModule, IReadOnlyList<Diagnostic>>)DosBatchEmitter.Check);
    yield return new TestCaseData("cpp", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => CppEmitter.Check(module)));
    yield return new TestCaseData("csharp", (Func<IrModule, IReadOnlyList<Diagnostic>>)CSharpEmitter.Check);
    yield return new TestCaseData("go", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => GoEmitter.Check(module, GoProfile.Default)));
    yield return new TestCaseData("javascript", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JavaScriptEmitter.Check(module, JavaScriptProfile.Default)));
    yield return new TestCaseData("jvm", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JvmEmitter.Check(module)));
    yield return new TestCaseData("kotlin", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => KotlinEmitter.Check(module, KotlinProfile.Default)));
    yield return new TestCaseData("msil", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => MsilEmitter.Check(module)));
    yield return new TestCaseData("perl", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PerlEmitter.Check(module)));
    yield return new TestCaseData("python", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PythonEmitter.Check(module, PythonProfile.Default)));
    yield return new TestCaseData("rust", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => RustEmitter.Check(module, RustProfile.Default)));
    yield return new TestCaseData("vbscript", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VBScriptEmitter.Check(module)));
    yield return new TestCaseData("visual basic", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VisualBasicEmitter.Check(module, VisualBasicProfile.Default)));
    yield return new TestCaseData("powerbasic", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PowerBasicEmitter.Check(module, PowerBasicProfile.Default)));
  }

  /// <summary>Every backend refuses a bit cast, a reinterpretation and an overlay union; <see cref="Of_NamesTheFunctionsThenTheUnions"/> names where they are.</summary>
  [TestCaseSource(nameof(Backends))]
  public void EveryBackend_RefusesThemUntilItHasATargetForm(string backend, Func<IrModule, IReadOnlyList<Diagnostic>> check) {
    Assert.That(check(Casting(IrType.F32, IrType.U32)).Select(diagnostic => diagnostic.Message), Has.Some.Contains("bit cast or overlay union"), backend);
    Assert.That(check(Reinterpreting(IrType.U32)).Select(diagnostic => diagnostic.Message), Has.Some.Contains("bit cast or overlay union"), backend);
    var union = Word(IrByteOrder.Little);
    var local = new IrLocal("u", IrType.Struct(union));
    Assert.That(check(Module(IrType.Void, [], [local], new IrDeclare(local, new IrStructDefault(local.Type))) with { Types = [union] }).Select(diagnostic => diagnostic.Message), Has.Some.Contains("bit cast or overlay union"), backend);
  }

  /// <summary>What a backend refuses: the functions that use #375, then the unions a module declares.</summary>
  [Test]
  public void Of_NamesTheFunctionsThenTheUnions() {
    var union = Word(IrByteOrder.Little);
    var parameter = new IrLocal("u", IrType.Struct(union));
    var module = new IrModule("M", [
      new IrFunction("Plain", true, IrType.Void, [], [], new IrBlock([])),
      new IrFunction("Takes", true, IrType.Void, [parameter], [], new IrBlock([])),
      new IrFunction("Gives", true, IrType.Struct(union), [], [], new IrBlock([new IrReturn(new IrStructDefault(IrType.Struct(union)))])),
      .. Casting(IrType.F32, IrType.U32).Functions
    ]) { Types = [union] };
    Assert.That(IrOverlays.Of(module), Is.EqualTo(new[] { "Takes", "Gives", "F", "W" }));
    Assert.That(IrOverlays.Of(new IrModule("M", [new IrFunction("Plain", true, IrType.Void, [], [], new IrBlock([]))])), Is.Empty);
  }

  // ---------------------------------------------------------------- the gcc twins

  private static readonly string _twins = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "ir", "overlay");

  /// <summary>The lines <c>twins.c</c> prints, computed by the interpreter.</summary>
  private static string InterpretedTwinLines() {
    string Hex(object value, int digits) => ((ulong)Bits(value) & (digits == 16 ? ulong.MaxValue : (1UL << (digits * 4)) - 1)).ToString($"X{digits}", CultureInfo.InvariantCulture);
    string Bytes(object value) => string.Concat(((byte[])value).Select(octet => $" {octet:X2}"));
    var wide = new Dictionary<IrByteOrder, IrStructType>();
    foreach (var order in new[] { IrByteOrder.Little, IrByteOrder.Big })
      wide[order] = Union("Q", order, 0, ("b", IrType.U8, 0), ("w", IrType.U32, 0), ("q", IrType.U64, 0));

    var q = new IrConst(IrType.U64, 0x1122334455667788L);
    var word = new IrConst(IrType.U32, 0x11223344L);
    string[] lines = [
      $"bitcast-f32-1.0 {Hex(Run(Casting(IrType.F32, IrType.U32), 1.0f)!, 8)}",
      $"bitcast-u32-C0000000 {((float)Run(Casting(IrType.U32, IrType.F32), 0xC0000000u)!).ToString("F1", CultureInfo.InvariantCulture)}",
      $"bitcast-f64-minus-zero {Hex(Run(Casting(IrType.F64, IrType.U64), -0.0)!, 16)}",
      $"nan-7FA00001 {Hex(Run(Casting(IrType.F32, IrType.U32), Run(Casting(IrType.U32, IrType.F32), 0x7FA00001u)!)!, 8)}",
      $"nan-FF800001 {Hex(Run(Casting(IrType.F32, IrType.U32), Run(Casting(IrType.U32, IrType.F32), 0xFF800001u)!)!, 8)}",
      $"nan-7FF4000000000001 {Hex(Run(Casting(IrType.F64, IrType.U64), Run(Casting(IrType.U64, IrType.F64), 0x7FF4000000000001ul)!)!, 16)}",
      $"word-little{Bytes(Run(StoreThenRead(Word(IrByteOrder.Little), "word", word, "bytes"))!)}",
      $"word-big{Bytes(Run(StoreThenRead(Word(IrByteOrder.Big), "word", word, "bytes"))!)}",
      $"wide-size {IrOverlays.SizeOf(wide[IrByteOrder.Little])}",
      $"wide-little {Hex(Run(StoreThenRead(wide[IrByteOrder.Little], "q", q, "w"))!, 8)} {Hex(Run(StoreThenRead(wide[IrByteOrder.Little], "q", q, "b"))!, 2)}",
      $"wide-big {Hex(Run(StoreThenRead(wide[IrByteOrder.Big], "q", q, "w"))!, 8)} {Hex(Run(StoreThenRead(wide[IrByteOrder.Big], "q", q, "b"))!, 2)}",
      $"rounded-size {IrOverlays.SizeOf(Union("R", IrByteOrder.Little, 0, ("b", IrType.Array(IrType.U8), 5), ("w", IrType.U32, 0)))}"
    ];
    return string.Concat(lines.Select(line => line + "\n"));
  }

  /// <summary>The measurement "results vs the gcc twins": the interpreter prints what gcc's build of <c>twins.c</c> printed into <c>gcc.expected</c>.</summary>
  [Test]
  public void TheInterpreter_AgreesWithTheGccTwins()
    => Assert.That(InterpretedTwinLines(), Is.EqualTo(File.ReadAllText(Path.Combine(_twins, "gcc.expected")).Replace("\r\n", "\n", StringComparison.Ordinal)));

  /// <summary>The recorded output of the C twins is what gcc's build prints today, both byte orders on one host.</summary>
  [Test]
  [Category("ExternalInterop")]
  public void TheGccTwins_PrintWhatIsRecorded() {
    var directory = Directory.CreateTempSubdirectory("ply-overlay-").FullName;
    try {
      var program = Path.Combine(directory, "twins" + (OperatingSystem.IsWindows() ? ".exe" : ""));
      var (built, _, errors) = Start("gcc", directory, "-std=c11", "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, Path.Combine(_twins, "twins.c"));
      Assert.That(built, Is.Zero, errors);
      var (ran, output, _) = Start(program, directory);
      Assert.That((ran, output), Is.EqualTo((0, File.ReadAllText(Path.Combine(_twins, "gcc.expected")).Replace("\r\n", "\n", StringComparison.Ordinal))));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static (int ExitCode, string Output, string Errors) Start(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = directory };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, output.Result.Replace("\r\n", "\n", StringComparison.Ordinal), errors.Result);
  }

  // ---------------------------------------------------------------- values

  private static IrType Type(string name) => name switch {
    "bool" => IrType.Bool,
    "i8" => IrType.I8,
    "u8" => IrType.U8,
    "i16" => IrType.I16,
    "u16" => IrType.U16,
    "i32" => IrType.I32,
    "u32" => IrType.U32,
    "i64" => IrType.I64,
    "u64" => IrType.U64,
    "f32" => IrType.F32,
    "f64" => IrType.F64,
    _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
  };

  /// <summary>The host value of a type with the given bits: a float from its encoding, an integer from its value.</summary>
  private static object Box(IrType type, long bits) => type.Kind switch {
    // The arms are of different types; without the cast the compiler would make them all doubles.
    IrTypeKind.I8 => (object)(sbyte)bits,
    IrTypeKind.U8 => (byte)bits,
    IrTypeKind.I16 => (short)bits,
    IrTypeKind.U16 => (ushort)bits,
    IrTypeKind.I32 => (int)bits,
    IrTypeKind.U32 => (uint)bits,
    IrTypeKind.I64 => bits,
    IrTypeKind.U64 => (ulong)bits,
    IrTypeKind.F32 => BitConverter.Int32BitsToSingle((int)bits),
    _ => BitConverter.Int64BitsToDouble(bits)
  };

  /// <summary>The bits of a host value as a signed number: the value of an integer, the encoding of a float.</summary>
  private static long Bits(object value) => value switch {
    float single => BitConverter.SingleToInt32Bits(single),
    double number => BitConverter.DoubleToInt64Bits(number),
    ulong unsigned => (long)unsigned,
    _ => Convert.ToInt64(value)
  };

}
