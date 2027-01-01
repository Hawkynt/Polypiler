using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The bindings of <c>tests/features/ir/ir-packed.feature</c> (#377). The issue's text form is the old text IR;
/// each step builds the tree the repository has for it (<c>docs/reference/packed-bit-fields.md</c>): a packed
/// record whose placements give <c>PackedLoad</c>, <c>PackedStore</c> and <c>PackedStoreChecked</c> on a pointer to
/// its unit, and for a device register the foreign functions whose models trace Device.Read and Device.Write.
/// </summary>
[Binding, Scope(Feature = "Packed bit fields")]
public sealed class PackedFieldSteps {

  private IrStructType? _record;
  private string? _device;
  private byte _unit;
  private IrModule? _module;
  private object? _result;
  private IrTrapException? _trap;
  private IReadOnlyList<EffectEvent> _trace = [];
  private IReadOnlyList<Diagnostic> _diagnostics = [];
  private readonly Dictionary<string, object?> _loaded = [];

  private static IrConst Int(long value) => new(IrType.I32, value);

  private static IrModule Function(IrType returns, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, params IrStmt[] body)
    => new("Packed", [new IrFunction("F", true, returns, parameters, locals, new IrBlock(body))]);

  private static IrStructType Ctl(IrBitOrder order) => new("Ctl", [new IrField("mode", IrType.U8, false), new IrField("level", IrType.U8, false)]) {
    Packing = new IrPacking(IrType.U8, order, [new IrBitPlacement(0, 0, 3), new IrBitPlacement(0, 3, 5)])
  };

  private static byte Hex(string text) => byte.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

  /// <summary>The integer type that holds a field the scenario spells as <c>i4</c> or <c>u6</c>: the narrowest of its signedness.</summary>
  private static IrType Holding(string signedness, int bits) => (signedness, bits) switch {
    ("i", <= 8) => IrType.I8,
    ("i", <= 16) => IrType.I16,
    ("i", <= 32) => IrType.I32,
    ("i", _) => IrType.I64,
    (_, <= 8) => IrType.U8,
    (_, <= 16) => IrType.U16,
    (_, <= 32) => IrType.U32,
    _ => IrType.U64
  };

  private (IrField Field, IrBitPlacement Placement) Field(string name) {
    var index = this._record!.Fields.ToList().FindIndex(field => field.Name == name);
    return (this._record.Fields[index], this._record.Packing!.Placements[index]);
  }

  private void Interpret(params object[] arguments) {
    Assert.That(IrVerifier.Verify(this._module!).Select(diagnostic => diagnostic.Message), Is.Empty);
    try {
      this._result = IrInterpreter.Call(this._module!, "F", arguments);
    } catch (IrTrapException trap) {
      this._trap = trap;
    }
  }

  [Given("^the record Ctl with order (lsb0|msb0) over the unit value 0x([0-9A-Fa-f]{2})$")]
  public void Record(string order, string unit) => (this._record, this._unit) = (Ctl(order == "lsb0" ? IrBitOrder.Lsb0 : IrBitOrder.Msb0), Hex(unit));

  /// <summary>Loads a field of the unit through a pointer, at the field's placement.</summary>
  private object? Load(string name) {
    var (field, placement) = this.Field(name);
    var (units, pointer) = (new IrLocal("units", IrType.Array(IrType.U8)), new IrLocal("p", IrType.Pointer(IrType.U8)));
    this._module = Function(field.Type, [units], [pointer],
      new IrDeclare(pointer, new IrIntrinsic(IrIntrinsicOp.Pin, pointer.Type, [new IrLocalRef(units)])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.PackedLoad, field.Type, [new IrLocalRef(pointer), Int(this._record!.Packing!.LsbOffset(placement)), Int(placement.Width)])));
    this.Interpret(new[] { this._unit });
    return this._result;
  }

  [When("^the fields mode \\(3 bits at offset 0\\) and level \\(5 bits at offset 3\\) are loaded$")]
  public void Loaded() {
    foreach (var name in new[] { "mode", "level" })
      this._loaded[name] = this.Load(name);
  }

  [Then("^mode is (\\d+) and level is (\\d+)$")]
  public void ModeAndLevel(int mode, int level) => Assert.That((this._loaded["mode"], this._loaded["level"]), Is.EqualTo(((byte)mode, (byte)level)));

  [When("^\"PackedStore %p, (\\w+), (\\d+) \\[fit=(wrap|trap Overflow)\\]\" is interpreted over the unit value 0x([0-9A-Fa-f]{2})$")]
  public void StoreOver(string name, int value, string fit, string unit) {
    this._unit = Hex(unit);
    this.Store(name, value, fit);
  }

  [When("^\"PackedStore %p, (\\w+), (\\d+) \\[fit=(wrap|trap Overflow)\\]\" is interpreted$")]
  public void Store(string name, int value, string fit) {

    var (field, placement) = this.Field(name);
    var offset = this._record!.Packing!.LsbOffset(placement);
    if (this._device is { } device) {
      this.StoreOnDevice(device, offset, placement.Width, value);
      return;
    }

    var (units, pointer) = (new IrLocal("units", IrType.Array(IrType.U8)), new IrLocal("p", IrType.Pointer(IrType.U8)));
    var op = fit == "wrap" ? IrIntrinsicOp.PackedStore : IrIntrinsicOp.PackedStoreChecked;
    this._module = Function(IrType.U8, [units], [pointer],
      new IrDeclare(pointer, new IrIntrinsic(IrIntrinsicOp.Pin, pointer.Type, [new IrLocalRef(units)])),
      new IrExprStmt(new IrIntrinsic(op, IrType.Void, [new IrLocalRef(pointer), new IrConst(field.Type, value), Int(offset), Int(placement.Width)])),
      new IrReturn(new IrArrayLoad(new IrLocalRef(units), Int(0))));
    this.Interpret(new[] { this._unit });
  }

  [Then("^(?:the outcome is )?the unit value (?:is )?0x([0-9A-Fa-f]{2})$")]
  public void UnitValue(string unit) {
    Assert.That(this._trap, Is.Null);
    Assert.That(this._result, Is.EqualTo(Hex(unit)));
  }

  [Then("^the outcome is the trap (\\w+)$")]
  public void Trap(string trap) => Assert.That(this._trap?.Trap, Is.EqualTo(trap == "Overflow" ? IrTrap.IntegerOverflow : Enum.Parse<IrTrap>(trap)));

  [Given("^a field \"(\\w+): ([iu])(\\d+) @bits\\(unit=(\\d+), offset=(\\d+)\\)\" over the unit value 0x([0-9A-Fa-f]{2}) with order (lsb0|msb0)$")]
  public void AField(string name, string signedness, int bits, int unit, int offset, string value, string order) {
    this._record = new IrStructType("R", [new IrField(name, Holding(signedness, bits), false)]) {
      Packing = new IrPacking(IrType.U8, order == "lsb0" ? IrBitOrder.Lsb0 : IrBitOrder.Msb0, [new IrBitPlacement(unit, offset, bits)])
    };
    this._unit = Hex(value);
  }

  [When("^\"PackedLoad\\.[iu]\\d+ %p, (\\w+)\" is interpreted$")]
  public void PackedLoad(string name) => this.Load(name);

  [Then("^the result is (-?\\d+)$")]
  public void Result(long expected) => Assert.That(Convert.ToInt64(this._result, CultureInfo.InvariantCulture), Is.EqualTo(expected));

  [Given("^the 3-bit field mode$")]
  public void ModeField() => this._record = Ctl(IrBitOrder.Lsb0);

  [Given("^the record Ctl placed on a Device:(\\w+) region$")]
  public void OnDevice(string device) => (this._record, this._device) = (Ctl(IrBitOrder.Lsb0), device);

  /// <summary>
  /// A device of the repository is reached through foreign functions; the packed store on its register is the
  /// read of the register, <see cref="IrIntrinsicOp.InsertBits"/> on it and the write of the whole register.
  /// </summary>
  private void StoreOnDevice(string device, int offset, int width, int value) {
    var unit = new IrLocal("unit", IrType.U8);
    var at = new IrConst(IrType.U16, 53265);
    this._module = new IrModule("Device", [new IrFunction("F", true, IrType.Void, [], [unit], new IrBlock([
      new IrDeclare(unit, new IrForeignCall("peek", IrType.U8, [at])),
      new IrExprStmt(new IrForeignCall("poke", IrType.Void, [at, new IrIntrinsic(IrIntrinsicOp.InsertBits, IrType.U8, [new IrLocalRef(unit), new IrConst(IrType.U8, value), Int(offset), Int(width)])]))
    ]))]) {
      ForeignFunctions = [
        new IrForeignFunction("peek", false, device, IrType.U8, [new IrForeignParameter("address", IrType.U16, IrMarshal.Blittable)]),
        new IrForeignFunction("poke", false, device, IrType.Void, [new IrForeignParameter("address", IrType.U16, IrMarshal.Blittable), new IrForeignParameter("value", IrType.U8, IrMarshal.Blittable)])
      ]
    };
    var model = new ExternalModel()
      .On("peek", call => { call.Emit(new EffectEvent(device, "Device.Read", string.Join(' ', call.Arguments))); return IrValue.Of(IrType.U8, 0xB5); })
      .Emitting("poke", "Device.Write", device);
    var result = IrInterpreter.Run(this._module, "F", [], new InterpreterOptions(Externals: model));
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Returned), string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
    this._trace = result.Trace;
  }

  [Then("^the trace is one Device\\.Read followed by one Device\\.Write on that register$")]
  public void ReadThenWrite() {
    Assert.That(this._trace.Select(effect => (effect.Kind, effect.Channel)), Is.EqualTo(new[] { ("Device.Read", this._device), ("Device.Write", this._device) }));
    Assert.That(this._trace[1].Payload, Does.StartWith(this._trace[0].Payload), "the same register");
  }

  [Given("^\"(\\w+): ([iu])(\\d+) @bits\\(unit=(\\d+), offset=(\\d+)\\)\" in a record with units u(8|16|32|64)$")]
  public void Declared(string name, string signedness, int bits, int unit, int offset, int units) {
    var unitType = units switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.U64 };
    this._record = new IrStructType("R", [new IrField(name, Holding(signedness, bits), false)]) {
      Packing = new IrPacking(unitType, IrBitOrder.Lsb0, [new IrBitPlacement(unit, offset, bits)])
    };
    this._module = new IrModule("Packed", []) { Types = [this._record] };
  }

  [When("^the module is verified$")]
  public void Verified() => this._diagnostics = IrVerifier.Verify(this._module!);

  [Then("^verification fails with (PLY\\d{4})$")]
  public void Fails(string code) => Assert.That(this._diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

}
