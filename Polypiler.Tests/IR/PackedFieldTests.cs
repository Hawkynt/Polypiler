using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
using Polypiler.Core.IR.Interpreter;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// Packed bit fields (#377, <c>docs/reference/packed-bit-fields.md</c>): packed records and their placements, the
/// verifier's rules PLY0162 and PLY0163, the packed loads and stores through a pointer to a unit, the C layout rule
/// against gcc, the msb0 order against python, the module format and every backend refusing them. Each test names
/// the row of the issue's test design it covers.
/// </summary>
[TestFixture]
public sealed class PackedFieldTests {

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrConst Int(long value) => new(IrType.I32, value);

  private static IrModule Module(IrType returns, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, params IrStmt[] body)
    => new("Packed", [new IrFunction("F", true, returns, parameters, locals, new IrBlock(body))]);

  private static IReadOnlyList<Diagnostic> Diagnostics(IrModule module) => IrVerifier.Verify(module);

  private static object? Run(IrModule module, params object[] arguments) {
    Assert.That(Diagnostics(module).Select(diagnostic => diagnostic.Message), Is.Empty);
    return IrInterpreter.Call(module, "F", arguments);
  }

  private static IrTrap Trapped(IrModule module, params object[] arguments) {
    Assert.That(Diagnostics(module).Select(diagnostic => diagnostic.Message), Is.Empty);
    return Assert.Throws<IrTrapException>(() => IrInterpreter.Call(module, "F", arguments))!.Trap;
  }

  /// <summary>A record of fields of the given types in units of a type, at the given placements.</summary>
  private static IrStructType Record(string name, IrType unit, IrBitOrder order, params (string Name, IrType Type, int Unit, int Offset, int Width)[] fields)
    => new(name, [.. fields.Select(field => new IrField(field.Name, field.Type, false))]) {
      Packing = new IrPacking(unit, order, [.. fields.Select(field => new IrBitPlacement(field.Unit, field.Offset, field.Width))])
    };

  /// <summary>The record Ctl of the scenarios: mode, 3 bits at offset 0, and level, 5 bits at offset 3, of one byte.</summary>
  private static IrStructType Ctl(IrBitOrder order) => Record("Ctl", IrType.U8, order, ("mode", IrType.U8, 0, 0, 3), ("level", IrType.U8, 0, 3, 5));

  /// <summary>A function that loads a field of a unit through a pointer, the field at the placement of a record's field.</summary>
  private static IrModule Loading(IrStructType record, string name) {
    var field = record.Fields.Single(candidate => candidate.Name == name);
    var placement = record.Packing!.Placements[record.Fields.ToList().IndexOf(field)];
    var (units, pointer) = (new IrLocal("units", IrType.Array(record.Packing.Unit)), new IrLocal("p", IrType.Pointer(record.Packing.Unit)));
    return Module(field.Type, [units], [pointer],
      new IrDeclare(pointer, Op(IrIntrinsicOp.Pin, pointer.Type, new IrLocalRef(units), Int(placement.Unit))),
      new IrReturn(Op(IrIntrinsicOp.PackedLoad, field.Type, new IrLocalRef(pointer), Int(record.Packing.LsbOffset(placement)), Int(placement.Width))));
  }

  /// <summary>A function that stores its parameter to a field of the first unit of an array and returns the unit.</summary>
  private static IrModule Storing(IrType unit, IrType value, int offset, int width, bool trap = false) {
    var (units, stored, pointer) = (new IrLocal("units", IrType.Array(unit)), new IrLocal("v", value), new IrLocal("p", IrType.Pointer(unit)));
    return Module(unit, [units, stored], [pointer],
      new IrDeclare(pointer, Op(IrIntrinsicOp.Pin, pointer.Type, new IrLocalRef(units))),
      new IrExprStmt(Op(trap ? IrIntrinsicOp.PackedStoreChecked : IrIntrinsicOp.PackedStore, IrType.Void, new IrLocalRef(pointer), new IrLocalRef(stored), Int(offset), Int(width))),
      new IrReturn(new IrArrayLoad(new IrLocalRef(units), Int(0))));
  }

  // ---------------------------------------------------------------- loads

  /// <summary>Test design 1 and the scenario "Fields are extracted by bit order".</summary>
  [TestCase(IrBitOrder.Lsb0, 5, 22)]
  [TestCase(IrBitOrder.Msb0, 5, 21)]
  public void Fields_AreExtractedByBitOrder(IrBitOrder order, int mode, int level) {
    var record = Ctl(order);
    Assert.That(Run(Loading(record, "mode"), new byte[] { 0xB5 }), Is.EqualTo((byte)mode));
    Assert.That(Run(Loading(record, "level"), new byte[] { 0xB5 }), Is.EqualTo((byte)level));
  }

  /// <summary>Test design 3 and the scenario "A signed field sign-extends": i4 and u4 at offset 4 over 0xF0.</summary>
  [Test]
  public void ASignedField_SignExtends() {
    var record = Record("D", IrType.U8, IrBitOrder.Lsb0, ("delta", IrType.I8, 0, 4, 4), ("raw", IrType.U8, 0, 4, 4));
    Assert.That(Run(Loading(record, "delta"), new byte[] { 0xF0 }), Is.EqualTo((sbyte)-1));
    Assert.That(Run(Loading(record, "raw"), new byte[] { 0xF0 }), Is.EqualTo((byte)15));
  }

  /// <summary>Test design 2: a field of every unit size, both orders, the full width of a 64-bit unit included.</summary>
  [TestCase("u16", IrBitOrder.Lsb0, 4, 8, 0xABCDL, 0xBCL)]
  [TestCase("u16", IrBitOrder.Msb0, 4, 8, 0xABCDL, 0xBCL)]
  [TestCase("u32", IrBitOrder.Lsb0, 28, 4, 0xF0000001L, 0xFL)]
  [TestCase("u32", IrBitOrder.Msb0, 0, 4, 0xF0000001L, 0xFL)]
  [TestCase("u64", IrBitOrder.Lsb0, 0, 64, -2L, -2L)]
  [TestCase("u64", IrBitOrder.Msb0, 1, 63, -1L, 0x7FFFFFFFFFFFFFFFL)]
  public void AFieldOfEveryUnit_IsRead(string unit, IrBitOrder order, int offset, int width, long value, long field) {
    var unitType = unit switch { "u16" => IrType.U16, "u32" => IrType.U32, _ => IrType.U64 };
    var record = Record("R", unitType, order, ("f", unitType, 0, offset, width));
    object units = unit switch { "u16" => new[] { (ushort)value }, "u32" => new[] { (uint)value }, _ => (object)new[] { (ulong)value } };
    Assert.That(Convert.ToUInt64(Run(Loading(record, "f"), units), CultureInfo.InvariantCulture), Is.EqualTo((ulong)field));
  }

  // ---------------------------------------------------------------- stores

  /// <summary>The scenario "A store changes only its own bits": level of 0xB5 set to 1 gives 0x0D.</summary>
  [Test]
  public void AStore_ChangesOnlyItsOwnBits()
    => Assert.That(Run(Storing(IrType.U8, IrType.U8, 3, 5, trap: true), new byte[] { 0xB5 }, (byte)1), Is.EqualTo((byte)0x0D));

  /// <summary>The scenario "A value that does not fit follows the fit rule": 9 into a 3-bit field.</summary>
  [Test]
  public void AValueThatDoesNotFit_FollowsTheFitRule() {
    Assert.That(Run(Storing(IrType.U8, IrType.U8, 0, 3), new byte[] { 0 }, (byte)9), Is.EqualTo((byte)0x01));
    Assert.That(Trapped(Storing(IrType.U8, IrType.U8, 0, 3, trap: true), new byte[] { 0 }, (byte)9), Is.EqualTo(IrTrap.IntegerOverflow));
  }

  /// <summary>Test design 7: an i4 at MAX, MAX+1, MIN and MIN-1; wrap keeps the low bits, trap refuses the two outside.</summary>
  [TestCase(7, 0x70, false)]
  [TestCase(8, 0x80, true)]
  [TestCase(-8, 0x80, false)]
  [TestCase(-9, 0x70, true)]
  public void ASignedStore_AtTheEdges(int value, int unit, bool traps) {
    Assert.That(Run(Storing(IrType.U8, IrType.I8, 4, 4), new byte[] { 0 }, (sbyte)value), Is.EqualTo((byte)unit));
    var checkedStore = Storing(IrType.U8, IrType.I8, 4, 4, trap: true);
    if (traps)
      Assert.That(Trapped(checkedStore, new byte[] { 0 }, (sbyte)value), Is.EqualTo(IrTrap.IntegerOverflow));
    else
      Assert.That(Run(checkedStore, new byte[] { 0 }, (sbyte)value), Is.EqualTo((byte)unit));
  }

  /// <summary>Fits: the bounds of an unsigned and a signed field, a 64-bit field and a u64 above the largest i64.</summary>
  [Test]
  public void Fits_TheBoundsOfAField() {
    Assert.That((IrPackedFields.Fits(IrType.U8, 7, 3), IrPackedFields.Fits(IrType.U8, 8, 3), IrPackedFields.Fits(IrType.U32, -1, 3)), Is.EqualTo((true, false, false)));
    Assert.That((IrPackedFields.Fits(IrType.U64, -1, 63), IrPackedFields.Fits(IrType.U64, long.MaxValue, 63), IrPackedFields.Fits(IrType.I64, long.MinValue, 64)), Is.EqualTo((false, true, true)));
  }

  /// <summary>A null pointer traps before anything is read; a unit outside the region traps as a pointer load does.</summary>
  [Test]
  public void AStoreThroughNull_Traps() {
    Assert.That(Trapped(Storing(IrType.U8, IrType.U8, 0, 3), Array.Empty<byte>(), (byte)1), Is.EqualTo(IrTrap.NullReference));
    Assert.That(Trapped(Loading(Record("R", IrType.U8, IrBitOrder.Lsb0, ("f", IrType.U8, 1, 0, 3)), "f"), new byte[] { 1 }), Is.EqualTo(IrTrap.IndexOutOfRange));
  }

  /// <summary>Test design 4: the value-level operations on a unit give what the memory-level ones give, and are pure.</summary>
  [TestCase(0xB5, 3, 5, 1)]
  [TestCase(0x00, 0, 3, 9)]
  [TestCase(0xFF, 7, 1, 0)]
  public void TheValueLevelOperations_AgreeWithTheMemoryLevelOnes(int unit, int offset, int width, int value) {
    var (u, v) = (new IrLocal("u", IrType.U8), new IrLocal("v", IrType.U8));
    var set = Op(IrIntrinsicOp.InsertBits, IrType.U8, new IrLocalRef(u), new IrLocalRef(v), Int(offset), Int(width));
    var get = Op(IrIntrinsicOp.ExtractBits, IrType.U8, new IrLocalRef(u), Int(offset), Int(width));
    Assert.That(Run(Module(IrType.U8, [u, v], [], new IrReturn(set)), (byte)unit, (byte)value), Is.EqualTo(Run(Storing(IrType.U8, IrType.U8, offset, width), new[] { (byte)unit }, (byte)value)));
    Assert.That(Run(Module(IrType.U8, [u], [], new IrReturn(get)), (byte)unit), Is.EqualTo(Run(Loading(Record("R", IrType.U8, IrBitOrder.Lsb0, ("f", IrType.U8, 0, offset, width)), "f"), new[] { (byte)unit })));
    Assert.That((IrPurity.IsSideEffectFree(set), IrPurity.IsSideEffectFree(get)), Is.EqualTo((true, true)));
  }

  /// <summary>
  /// The scenario "A store to a device register reads and writes the whole register". A device of the repository
  /// is reached through foreign functions whose models trace Device.Read and Device.Write; the packed store on its
  /// register is the read, <see cref="IrIntrinsicOp.InsertBits"/> and the write.
  /// </summary>
  [Test]
  public void AStoreToADeviceRegister_ReadsAndWritesTheWholeRegister() {
    var module = DeviceStore(53265, 0, 3, 2);
    var model = new ExternalModel()
      .On("peek", call => { call.Emit(new EffectEvent("vic2", "Device.Read", string.Join(' ', call.Arguments))); return IrValue.Of(IrType.U8, 0xB5); })
      .Emitting("poke", "Device.Write", "vic2");
    var result = IrInterpreter.Run(module, "F", [], new InterpreterOptions(Externals: model));
    Assert.That(result.Trace.Select(effect => effect.ToString()), Is.EqualTo(new[] { "Device.Read:vic2 53265", "Device.Write:vic2 53265 178" }));
  }

  /// <summary>A function that stores a value to a field of the register a device has at an address.</summary>
  internal static IrModule DeviceStore(int address, int offset, int width, int value) {
    var unit = new IrLocal("unit", IrType.U8);
    var at = new IrConst(IrType.U16, address);
    return new IrModule("Device", [new IrFunction("F", true, IrType.Void, [], [unit], new IrBlock([
      new IrDeclare(unit, new IrForeignCall("peek", IrType.U8, [at])),
      new IrExprStmt(new IrForeignCall("poke", IrType.Void, [at, Op(IrIntrinsicOp.InsertBits, IrType.U8, new IrLocalRef(unit), new IrConst(IrType.U8, value), Int(offset), Int(width))]))
    ]))]) {
      ForeignFunctions = [
        new IrForeignFunction("peek", false, "vic2", IrType.U8, [new IrForeignParameter("address", IrType.U16, IrMarshal.Blittable)]),
        new IrForeignFunction("poke", false, "vic2", IrType.Void, [new IrForeignParameter("address", IrType.U16, IrMarshal.Blittable), new IrForeignParameter("value", IrType.U8, IrMarshal.Blittable)])
      ]
    };
  }

  /// <summary>A packed store through a volatile unit is one volatile read and one volatile write, an effect of its own.</summary>
  [Test]
  public void AStoreThroughAVolatileUnit_IsAnEffect() {
    var pointer = new IrLocalRef(new IrLocal("p", IrType.Pointer(IrType.U8).Volatile()));
    var load = Op(IrIntrinsicOp.PackedLoad, IrType.U8, pointer, Int(0), Int(3));
    Assert.That(IrPurity.IsSideEffectFreeNode(load), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedLoad, IrType.U8, [pointer.Type, IrType.I32, IrType.I32]), Is.True);
  }

  // ---------------------------------------------------------------- records

  /// <summary>A packed record's fields read and write the bits of their units, the default all 0.</summary>
  [TestCase(IrBitOrder.Lsb0, 5, 1)]
  [TestCase(IrBitOrder.Msb0, 5, 1)]
  public void ARecordField_ReadsAndWritesItsBits(IrBitOrder order, int mode, int level) {
    var record = Ctl(order);
    var type = IrType.Struct(record);
    var r = new IrLocal("r", type);
    IrModule Read(IrField field) => Module(IrType.U8, [], [r],
      new IrDeclare(r, new IrStructDefault(type)),
      new IrFieldStore(new IrLocalRef(r), record.Fields[1], new IrConst(IrType.U8, 1)),
      new IrFieldStore(new IrLocalRef(r), record.Fields[0], new IrConst(IrType.U8, 13)),
      new IrReturn(new IrFieldLoad(new IrLocalRef(r), field))) with { Types = [record] };
    Assert.That((Run(Read(record.Fields[0])), Run(Read(record.Fields[1]))), Is.EqualTo(((byte)mode, (byte)level)));
  }

  /// <summary>Making a packed record from its fields is ill-typed: it is made by its default alone.</summary>
  [Test]
  public void MakingARecordFromItsFields_IsIllTyped() {
    var record = Ctl(IrBitOrder.Lsb0);
    var module = Module(IrType.Struct(record), [], [], new IrReturn(new IrStructNew(IrType.Struct(record), [new IrConst(IrType.U8, 1), new IrConst(IrType.U8, 2)]))) with { Types = [record] };
    Assert.That(Diagnostics(module).Select(diagnostic => diagnostic.Message), Has.Some.Contains("the packed record Ctl is made by its default and written field by field"));
  }

  private static IReadOnlyList<(string Code, string Message)> Declared(IrStructType record)
    => [.. Diagnostics(new IrModule("M", []) { Types = [record] }).Select(diagnostic => (diagnostic.Code, diagnostic.Message))];

  /// <summary>Test design 5: widths 1, the unit's size, 0 and one more than the unit's size, in a u8 unit.</summary>
  [TestCase(1, null)]
  [TestCase(8, null)]
  [TestCase(0, "bit field width 0 is outside 1..8")]
  [TestCase(9, "bit field width 9 is outside 1..8")]
  public void TheWidth_LiesWithinOneAndTheUnit(int width, string? message) {
    var problems = Declared(Record("W", IrType.U8, IrBitOrder.Lsb0, ("f", IrType.U8, 0, 0, width)));
    Assert.That(problems, message is null ? Is.Empty : Is.EqualTo(new[] { ("PLY0163", message) }));
  }

  /// <summary>Test design 6 and the scenario "A field that leaves its unit is rejected".</summary>
  [TestCase(3, 5, null)]
  [TestCase(4, 5, "bit field 'x' (5 bits at offset 4) does not fit its 8-bit unit")]
  [TestCase(4, 6, "bit field 'x' (6 bits at offset 4) does not fit its 8-bit unit")]
  [TestCase(-1, 2, "bit field 'x' (2 bits at offset -1) does not fit its 8-bit unit")]
  public void AFieldThatLeavesItsUnit_IsPly0162(int offset, int width, string? message) {
    var problems = Declared(Record("X", IrType.U8, IrBitOrder.Lsb0, ("x", IrType.U8, 0, offset, width)));
    Assert.That(problems, message is null ? Is.Empty : Is.EqualTo(new[] { ("PLY0162", message) }));
  }

  /// <summary>Test design 8 and 9: overlapping fields, and a u12 that would span two u8 units.</summary>
  [Test]
  public void OverlapsAndSpans_ArePly0162() {
    Assert.That(Declared(Record("O", IrType.U8, IrBitOrder.Lsb0, ("a", IrType.U8, 0, 0, 4), ("b", IrType.U8, 0, 2, 4), ("c", IrType.U8, 1, 2, 4))),
      Is.EqualTo(new[] { ("PLY0162", "bit fields 'a' and 'b' overlap") }));
    Assert.That(Declared(Record("S", IrType.U8, IrBitOrder.Lsb0, ("wide", IrType.U16, 0, 0, 12))),
      Is.EqualTo(new[] { ("PLY0162", "bit field 'wide' (12 bits at offset 0) does not fit its 8-bit unit") }));
  }

  /// <summary>A record whose placements do not match its fields, whose unit is no unit, or whose field is no integer is ill-typed.</summary>
  [Test]
  public void AMalformedRecord_IsIllTyped() {
    var counts = new IrStructType("C", [new IrField("a", IrType.U8, false)]) { Packing = new IrPacking(IrType.U8, IrBitOrder.Lsb0, []) };
    var unit = Record("U", IrType.I32, IrBitOrder.Lsb0, ("a", IrType.U8, 0, 0, 3));
    var negative = Record("N", IrType.U8, IrBitOrder.Lsb0, ("a", IrType.U8, -1, 0, 3));
    var text = Record("T", IrType.U8, IrBitOrder.Lsb0, ("a", IrType.Bool, 0, 0, 1));
    Assert.That(Declared(counts).Select(problem => problem.Message), Is.EqualTo(new[] { "ill-typed IR in 'C': the packed record states 0 placements in units of u8 for 1 fields" }));
    Assert.That(Declared(unit).Select(problem => problem.Code), Is.EqualTo(new[] { "PLY0100" }));
    Assert.That(Declared(negative).Select(problem => problem.Code), Is.EqualTo(new[] { "PLY0100" }));
    Assert.That(Declared(text).Select(problem => problem.Message), Is.EqualTo(new[] { "ill-typed IR in 'T': the bit field 'a' has the type bool, not an integer" }));
  }

  /// <summary>A packed load or store names a constant field of its unit: PLY0163, PLY0162 and PLY0100 for a variable placement.</summary>
  [Test]
  public void APackedAccess_NamesAConstantFieldOfItsUnit() {
    Assert.That(Diagnostics(Storing(IrType.U8, IrType.U8, 0, 9)).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0163" }));
    Assert.That(Diagnostics(Storing(IrType.U16, IrType.U16, 10, 7)).Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "bit field 'PackedStore' (7 bits at offset 10) does not fit its 16-bit unit" }));
    var (pointer, offset) = (new IrLocal("p", IrType.Pointer(IrType.U8)), new IrLocal("o", IrType.I32));
    var variable = Module(IrType.U8, [pointer, offset], [], new IrReturn(Op(IrIntrinsicOp.PackedLoad, IrType.U8, new IrLocalRef(pointer), new IrLocalRef(offset), Int(3))));
    Assert.That(Diagnostics(variable).Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "ill-typed IR in 'F': the offset and the width of 'PackedLoad' are constants" }));
  }

  /// <summary>The typing of the packed loads and stores.</summary>
  [Test]
  public void TheTyping_OfThePackedOperations() {
    var unit = IrType.Pointer(IrType.U16);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedLoad, IrType.I8, [unit, IrType.I32, IrType.I32]), Is.True);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedLoad, IrType.F32, [unit, IrType.I32, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedLoad, IrType.U8, [IrType.Pointer(IrType.I16), IrType.I32, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedLoad, IrType.U8, [unit, IrType.I64, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedStore, IrType.Void, [unit, IrType.I64, IrType.I32, IrType.I32]), Is.True);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedStoreChecked, IrType.Void, [unit, IrType.Bool, IrType.I32, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.PackedStore, IrType.U8, [unit, IrType.U8, IrType.I32, IrType.I32]), Is.False);
  }

  /// <summary>The packing's helpers: the units, the lsb0 offset of an msb0 placement, equality.</summary>
  [Test]
  public void ThePacking_StatesItsUnitsAndOffsets() {
    var packing = new IrPacking(IrType.U16, IrBitOrder.Msb0, [new IrBitPlacement(0, 0, 4), new IrBitPlacement(2, 4, 8)]);
    Assert.That((packing.Units, packing.LsbOffset(packing.Placements[0]), packing.LsbOffset(packing.Placements[1])), Is.EqualTo((3, 12, 4)));
    Assert.That(packing, Is.EqualTo(new IrPacking(IrType.U16, IrBitOrder.Msb0, [new IrBitPlacement(0, 0, 4), new IrBitPlacement(2, 4, 8)])));
    Assert.That(packing, Is.Not.EqualTo(packing with { Order = IrBitOrder.Lsb0 }));
    Assert.That(packing.GetHashCode(), Is.EqualTo(new IrPacking(IrType.U16, IrBitOrder.Msb0, [new IrBitPlacement(0, 0, 4), new IrBitPlacement(2, 4, 8)]).GetHashCode()));
    Assert.That(packing.Equals(null), Is.False);
    Assert.That(new IrPacking(IrType.U8, IrBitOrder.Lsb0, []).Units, Is.Zero);
  }

  // ---------------------------------------------------------------- the C layout rule and the oracles

  /// <summary>Test design 10: the C rule - a field that does not fit starts the next unit, a width of 0 closes it.</summary>
  [Test]
  public void TheCLayout_StartsANewUnitWhenAFieldDoesNotFit() {
    Assert.That(IrPackedFields.LayOutC(IrType.U8, [3, 5, 4, 6, 1]), Is.EqualTo(new[] {
      new IrBitPlacement(0, 0, 3), new IrBitPlacement(0, 3, 5), new IrBitPlacement(1, 0, 4), new IrBitPlacement(2, 0, 6), new IrBitPlacement(2, 6, 1)
    }));
    Assert.That(IrPackedFields.LayOutC(IrType.U16, [0, 5, 0, 0, 3]), Is.EqualTo(new[] { new IrBitPlacement(0, 0, 5), new IrBitPlacement(1, 0, 3) }));
    Assert.That(() => IrPackedFields.LayOutC(IrType.U8, [9]), Throws.ArgumentException);
    Assert.That(() => IrPackedFields.LayOutC(IrType.U8, [-1]), Throws.ArgumentException);
    Assert.That(() => IrPackedFields.LayOutC(null!, []), Throws.ArgumentNullException);
    Assert.That(() => IrPackedFields.LayOutC(IrType.U8, null!), Throws.ArgumentNullException);
  }

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "ir", "packed");

  /// <summary>The structs of <c>bits.c</c>: the unit type and the widths of the fields, a width of 0 for an unnamed one.</summary>
  private static readonly (string Name, IrType Unit, string[] Fields, int[] Widths)[] _structs = [
    ("S8", IrType.U8, ["a", "b", "c", "d", "e"], [3, 5, 4, 6, 1]),
    ("S16", IrType.U16, ["a", "b", "c", "d"], [5, 11, 7, 0, 9]),
    ("S32", IrType.U32, ["a", "b", "c", "d"], [1, 31, 17, 16]),
    ("S64", IrType.U64, ["a", "b", "c"], [40, 30, 24])
  ];

  /// <summary>The lines <c>bits.c</c> prints, computed with the C layout rule and the interpreter.</summary>
  private static string InterpretedBitsLines() {
    var lines = new List<string>();
    foreach (var (name, unit, names, widths) in _structs) {
      var placements = IrPackedFields.LayOutC(unit, widths);
      var record = new IrStructType(name, [.. names.Select(field => new IrField(field, unit, false))]) { Packing = new IrPacking(unit, IrBitOrder.Lsb0, placements) };
      lines.Add($"{name} {record.Packing.Units * unit.Size}");
      foreach (var field in record.Fields)
        lines.Add($"{name}.{field.Name}{string.Concat(AllOnes(record, field).Select(octet => $" {octet:X2}"))}");
    }

    foreach (var stored in new[] { 7, 8, -8, -9 }) {
      var unit = (byte)Run(Storing(IrType.U8, IrType.I8, 4, 4), new byte[] { 0 }, (sbyte)stored)!;
      var read = Run(Loading(Record("Signed8", IrType.U8, IrBitOrder.Lsb0, ("hi", IrType.I8, 0, 4, 4)), "hi"), new[] { unit });
      lines.Add($"Signed8.hi {stored} {unit:X2} {read}");
    }

    var signed = Record("Signed8", IrType.U8, IrBitOrder.Lsb0, ("lo", IrType.I8, 0, 0, 4), ("hi", IrType.I8, 0, 4, 4));
    lines.Add($"Signed8 F0 {Run(Loading(signed, "lo"), new byte[] { 0xF0 })} {Run(Loading(signed, "hi"), new byte[] { 0xF0 })}");
    return string.Concat(lines.Select(line => line + "\n"));
  }

  /// <summary>The bytes of a packed record whose one field holds all ones, its units little-endian one after another.</summary>
  private static byte[] AllOnes(IrStructType record, IrField field) {
    var type = IrType.Struct(record);
    var r = new IrLocal("r", type);
    var units = record.Packing!.Units;
    var bytes = new List<byte>();
    for (var index = 0; index < units; ++index) {
      var module = Module(record.Packing.Unit, [], [r],
        new IrDeclare(r, new IrStructDefault(type)),
        new IrFieldStore(new IrLocalRef(r), field, new IrConst(field.Type, field.Type.Bits == 64 ? -1 : (1L << field.Type.Bits) - 1)),
        new IrReturn(UnitOf(record, r, index))) with { Types = [record] };
      var unit = Convert.ToUInt64(Run(module), CultureInfo.InvariantCulture);
      for (var octet = 0; octet < record.Packing.Unit.Size; ++octet)
        bytes.Add((byte)(unit >> (8 * octet)));
    }

    return [.. bytes];
  }

  /// <summary>Unit <paramref name="index"/> of a record put together from its fields with <see cref="IrIntrinsicOp.InsertBits"/>, as a reader without the units would.</summary>
  private static IrExpr UnitOf(IrStructType record, IrLocal r, int index) {
    var packing = record.Packing!;
    IrExpr unit = new IrConst(packing.Unit, 0);
    for (var position = 0; position < record.Fields.Count; ++position) {
      var placement = packing.Placements[position];
      if (placement.Unit == index)
        unit = Op(IrIntrinsicOp.InsertBits, packing.Unit, unit, new IrFieldLoad(new IrLocalRef(r), record.Fields[position]), Int(packing.LsbOffset(placement)), Int(placement.Width));
    }

    return unit;
  }

  /// <summary>The measurement "placements and values vs gcc": the C rule and the interpreter print what gcc's build of <c>bits.c</c> printed.</summary>
  [Test]
  public void TheCLayoutAndTheInterpreter_AgreeWithGcc()
    => Assert.That(InterpretedBitsLines(), Is.EqualTo(File.ReadAllText(Path.Combine(_fixtures, "gcc.expected")).Replace("\r\n", "\n", StringComparison.Ordinal)));

  /// <summary>The lines of <c>msb0.py</c>: SplitMix64 with the seed 162, the field read through the lsb0 offset of the msb0 placement.</summary>
  private static IEnumerable<string> Msb0Lines() {
    var state = 162UL;
    for (var index = 0; index < 10_000; ++index) {
      var a = SplitMix64(ref state);
      var b = SplitMix64(ref state);
      var unit = new[] { IrType.U8, IrType.U16, IrType.U32, IrType.U64 }[(int)(a & 3)];
      var value = unit.Bits == 64 ? b : b & ((1UL << unit.Bits) - 1);
      var width = (int)((a >> 8) % (ulong)unit.Bits) + 1;
      var offset = (int)((a >> 16) % (ulong)(unit.Bits - width + 1));
      var packing = new IrPacking(unit, IrBitOrder.Msb0, [new IrBitPlacement(0, offset, width)]);
      var field = (ulong)IntegerOperations.ExtractBits(unit, (long)value, packing.LsbOffset(packing.Placements[0]), width);
      field = unit.Bits == 64 ? field : field & ((1UL << unit.Bits) - 1);
      yield return $"{unit.Bits} {value} {offset} {width} {field}\n";
    }
  }

  private static ulong SplitMix64(ref ulong state) {
    var z = state += 0x9E3779B97F4A7C15UL;
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
    return z ^ (z >> 31);
  }

  /// <summary>The measurement "msb0 values vs python": 10 000 random units and placements hash to what python printed.</summary>
  [Test]
  public void TheMsb0Order_AgreesWithPython() {
    var hash = 0xCBF29CE484222325UL;
    foreach (var character in Msb0Lines().SelectMany(line => line))
      hash = (hash ^ character) * 0x100000001B3UL;

    Assert.That($"10000 {hash:X16}\n", Is.EqualTo(File.ReadAllText(Path.Combine(_fixtures, "python.expected")).Replace("\r\n", "\n", StringComparison.Ordinal)));
  }

  /// <summary>The recorded output of <c>bits.c</c> is what gcc's build prints today.</summary>
  [Test]
  [Category("ExternalInterop")]
  public void TheGccTwin_PrintsWhatIsRecorded() {
    var directory = Directory.CreateTempSubdirectory("ply-packed-").FullName;
    try {
      var program = Path.Combine(directory, "bits" + (OperatingSystem.IsWindows() ? ".exe" : ""));
      var (built, _, errors) = Start("gcc", directory, "-std=c11", "-O2", "-Wall", "-Wextra", "-Werror", "-Wno-overflow", "-o", program, Path.Combine(_fixtures, "bits.c"));
      Assert.That(built, Is.Zero, errors);
      Assert.That(Start(program, directory), Is.EqualTo((0, File.ReadAllText(Path.Combine(_fixtures, "gcc.expected")).Replace("\r\n", "\n", StringComparison.Ordinal), "")));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>The recorded output of <c>msb0.py</c> is what python prints today, and every line agrees with the interpreter's.</summary>
  [Test]
  [Category("ExternalInterop")]
  public void ThePythonOracle_PrintsWhatIsRecorded() {
    var script = Path.Combine(_fixtures, "msb0.py");
    Assert.That(Start(PythonOracle.Interpreter, _fixtures, "-I", "-B", script).Output, Is.EqualTo(File.ReadAllText(Path.Combine(_fixtures, "python.expected")).Replace("\r\n", "\n", StringComparison.Ordinal)));
    Assert.That(Start(PythonOracle.Interpreter, _fixtures, "-I", "-B", script, "--lines").Output, Is.EqualTo(string.Concat(Msb0Lines())));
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

  // ---------------------------------------------------------------- module format and backends

  /// <summary>A packed record survives the module format, and a module without one writes no table.</summary>
  [Test]
  public void TheModuleFormat_RoundTripsAPackedRecord() {
    var record = Ctl(IrBitOrder.Msb0);
    var r = new IrLocal("r", IrType.Struct(record));
    var module = Module(IrType.U8, [], [r], new IrDeclare(r, new IrStructDefault(r.Type)), new IrReturn(new IrFieldLoad(new IrLocalRef(r), record.Fields[1]))) with { Types = [record] };
    var written = IrModuleFormat.Write(module);
    var read = IrModuleFormat.Read(written);
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(written));
    Assert.That(read.Types.OfType<IrStructType>().Single().Packing, Is.EqualTo(record.Packing));
    var plain = Storing(IrType.U8, IrType.U8, 0, 3);
    Assert.That(IrModuleFormat.Write(IrModuleFormat.Read(IrModuleFormat.Write(plain))), Is.EqualTo(IrModuleFormat.Write(plain)));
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

  /// <summary>Every backend refuses packed records and packed loads and stores until it has a target form.</summary>
  [TestCaseSource(nameof(Backends))]
  public void EveryBackend_RefusesThemUntilItHasATargetForm(string backend, Func<IrModule, IReadOnlyList<Diagnostic>> check) {
    Assert.That(check(Storing(IrType.U8, IrType.U8, 0, 3)).Select(diagnostic => diagnostic.Message), Has.Some.Contains("packed bit field"), backend);
    var record = Ctl(IrBitOrder.Lsb0);
    var local = new IrLocal("r", IrType.Struct(record));
    Assert.That(check(Module(IrType.Void, [], [local], new IrDeclare(local, new IrStructDefault(local.Type))) with { Types = [record] }).Select(diagnostic => diagnostic.Message), Has.Some.Contains("packed bit field"), backend);
  }

  /// <summary>What a backend refuses: the functions that use #377, then the records a module declares.</summary>
  [Test]
  public void Of_NamesTheFunctionsThenTheRecords() {
    var record = Ctl(IrBitOrder.Lsb0);
    var parameter = new IrLocal("r", IrType.Struct(record));
    var module = new IrModule("M", [
      new IrFunction("Plain", true, IrType.Void, [], [], new IrBlock([])),
      new IrFunction("Takes", true, IrType.Void, [parameter], [], new IrBlock([])),
      new IrFunction("Gives", true, IrType.Struct(record), [], [], new IrBlock([new IrReturn(new IrStructDefault(IrType.Struct(record)))])),
      .. Storing(IrType.U8, IrType.U8, 0, 3).Functions
    ]) { Types = [record] };
    Assert.That(IrPackedFields.Of(module), Is.EqualTo(new[] { "Takes", "Gives", "F", "Ctl" }));
    Assert.That((IrPackedFields.IsUnit(IrType.U64), IrPackedFields.IsUnit(IrType.I8), IrPackedFields.IsUnit(IrType.U8.As(IrLogicalType.Char))), Is.EqualTo((true, false, false)));
  }

}
