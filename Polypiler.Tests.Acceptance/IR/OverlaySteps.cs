using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The bindings of <c>tests/features/ir/ir-overlay.feature</c> (#375). The issue's text form is the old text IR;
/// each step builds the tree the repository has for it (<c>docs/reference/overlays.md</c>): <c>BitCast</c> and
/// <c>BitCastValidated</c>, an overlay union of the stated byte order, the view's <c>Reinterpret</c> for
/// <c>ReinterpretSlice</c>, <c>PointerReinterpret</c> for <c>Reinterpret.ptr</c> and a pointer cast for the
/// <c>OverlayView</c> of the aliasing rule.
/// </summary>
[Binding, Scope(Feature = "Overlays and bit casts")]
public sealed partial class OverlaySteps {

  private IrModule? _module;
  private object[] _arguments = [];
  private object? _result;
  private IrTrapException? _trap;
  private IReadOnlyList<Diagnostic> _diagnostics = [];
  private (string Name, string Word, IrType WordType, string Member, IrType Element, int Count, long Stored)? _union;

  private static IrModule Function(IrType returns, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, params IrStmt[] body)
    => new("Overlays", [new IrFunction("F", true, returns, parameters, locals, new IrBlock(body))]);

  private static IrType Type(string name) => name switch {
    "bcd8" => IrType.U8.As(IrLogicalType.Bcd),
    "u8" => IrType.U8,
    "u16" => IrType.U16,
    "u32" => IrType.U32,
    "u64" => IrType.U64,
    "i32" => IrType.I32,
    "f32" => IrType.F32,
    "f64" => IrType.F64,
    _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
  };

  /// <summary>The constant of a type the scenario spells: hexadecimal bits, or a decimal float.</summary>
  private static IrConst Constant(IrType type, string text) {
    if (text.StartsWith("0x", StringComparison.Ordinal))
      return new IrConst(type, (long)ulong.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    var number = double.Parse(text, CultureInfo.InvariantCulture);
    return new IrConst(type, type.Kind == IrTypeKind.F32 ? BitConverter.SingleToInt32Bits((float)number) : BitConverter.DoubleToInt64Bits(number));
  }

  private void Interpret() {
    Assert.That(IrVerifier.Verify(this._module!).Select(diagnostic => diagnostic.Message), Is.Empty);
    try {
      this._result = IrInterpreter.Call(this._module!, "F", this._arguments);
    } catch (IrTrapException trap) {
      this._trap = trap;
    }
  }

  [GeneratedRegex(@"^BitCast\.(\w+) \((\w+) (\S+)\)$")]
  private static partial Regex BitCastText();

  [When("^\"(.*)\" is interpreted$")]
  public void Interpreted(string text) {
    if (BitCastText().Match(text) is { Success: true } cast) {
      var (to, from) = (Type(cast.Groups[1].Value), Type(cast.Groups[2].Value));
      this._module = Function(to, [], [], new IrReturn(new IrIntrinsic(IrIntrinsicOp.BitCast, to, [Constant(from, cast.Groups[3].Value)])));
    } else if (text.StartsWith("ReinterpretSlice.slice<u32>", StringComparison.Ordinal)) {
      var bytes = new IrLocal("bytes", IrType.Array(IrType.U8));
      var view = new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [new IrLocalRef(bytes)]);
      var words = new IrIntrinsic(IrIntrinsicOp.Reinterpret, IrType.Span(IrType.U32), [view]);
      this._module = Function(IrType.I32, [bytes], [], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [words])));
    } else {
      Assert.That(text, Does.StartWith("Reinterpret.ptr<u32>"));
      var (region, offset) = (new IrLocal("region", IrType.Array(IrType.U8)), new IrLocal("offset", IrType.I32));
      var (p, words) = (new IrLocal("p", IrType.Pointer(IrType.U8)), new IrLocal("w", IrType.Pointer(IrType.U32)));
      this._module = Function(IrType.U32, [region, offset], [p, words],
        new IrDeclare(p, new IrIntrinsic(IrIntrinsicOp.Pin, p.Type, [new IrLocalRef(region), new IrLocalRef(offset)])),
        new IrDeclare(words, new IrIntrinsic(IrIntrinsicOp.PointerReinterpret, words.Type, [new IrLocalRef(p)])),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.PointerLoad, IrType.U32, [new IrLocalRef(words)])));
    }

    this.Interpret();
  }

  [Then("^the result is (\\S+)$")]
  public void Result(string expected) {
    Assert.That(this._trap, Is.Null);
    if (expected.StartsWith("0x", StringComparison.Ordinal))
      Assert.That(Convert.ToUInt64(this._result, CultureInfo.InvariantCulture), Is.EqualTo(ulong.Parse(expected[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
    else
      Assert.That(Convert.ToDouble(this._result, CultureInfo.InvariantCulture), Is.EqualTo(double.Parse(expected, CultureInfo.InvariantCulture)));
  }

  [Given("^\"type (\\w+) = union \\{ (\\w+): (\\w+), (\\w+): array<(\\w+), (\\d+)> \\}\" and a stored \\w+ 0x([0-9A-Fa-f]+)$")]
  public void UnionDeclared(string name, string word, string wordType, string member, string element, int count, string stored)
    => this._union = (name, word, Type(wordType), member, Type(element), count, long.Parse(stored, NumberStyles.HexNumber, CultureInfo.InvariantCulture));

  [When("^the member (\\w+) is read on a (little|big)-endian profile$")]
  public void MemberRead(string member, string order) {
    var (name, field, word, declared, element, count, stored) = this._union!.Value;
    Assert.That(member, Is.EqualTo(declared));
    var union = new IrStructType(name, [new IrField(field, word, false), new IrField(member, IrType.Array(element), false)]) {
      Overlay = new IrOverlay(order == "little" ? IrByteOrder.Little : IrByteOrder.Big, 0, [0, count])
    };
    var u = new IrLocal("u", IrType.Struct(union));
    this._module = Function(IrType.Array(element), [], [u],
      new IrDeclare(u, new IrStructDefault(u.Type)),
      new IrFieldStore(new IrLocalRef(u), union.Fields[0], new IrConst(word, stored)),
      new IrReturn(new IrFieldLoad(new IrLocalRef(u), union.Fields[1]))) with { Types = [union] };
    this.Interpret();
  }

  [Then("^the bytes are ((?:[0-9A-Fa-f]{2} ?)+)$")]
  public void BytesAre(string bytes)
    => Assert.That(this._result, Is.EqualTo(bytes.Split(' ').Select(text => byte.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray()));

  [Given("^a slice of (\\d+) bytes aligned to (\\d+)$")]
  public void Slice(int bytes, int alignment) {
    Assert.That(alignment, Is.EqualTo(4), "a .NET array of bytes starts at an address the IR takes as aligned to every element");
    this._arguments = [new byte[bytes]];
  }

  [Then("^the result has (\\d+) elements$")]
  public void Elements(int count) => Assert.That(this._result, Is.EqualTo(count));

  [Given("^a ptr<u8> at byte offset (\\d+) of a (\\d+)-byte region aligned to (\\d+)$")]
  public void PointerAt(int offset, int size, int alignment) {
    Assert.That(alignment, Is.EqualTo(4));
    this._arguments = [new byte[size], offset];
  }

  [Then("^the outcome is the trap (\\w+)$")]
  public void Trap(string trap) => Assert.That(this._trap?.Trap.ToString(), Is.EqualTo(trap));

  /// <summary>A function that bit casts its parameter.</summary>
  private static IrModule Casting(IrType from, IrType to, IrIntrinsicOp op) {
    var value = new IrLocal("v", from);
    return Function(to, [value], [], new IrReturn(new IrIntrinsic(op, to, [new IrLocalRef(value)])));
  }

  [Given("^the IR \"%x = BitCast\\.(\\w+) %d\" with d of type (\\w+)$")]
  public void WidthCast(string to, string from) => this._module = Casting(Type(from), Type(to), IrIntrinsicOp.BitCast);

  [Given("^\"%b = BitCast\\.(\\w+) %u\" with u of type (\\w+)$")]
  public void PatternCast(string to, string from) => this._module = Casting(Type(from), Type(to), IrIntrinsicOp.BitCast);

  [When("^the module is verified$")]
  public void Verified() => this._diagnostics = IrVerifier.Verify(this._module!);

  [Then("^verification fails with (PLY\\d{4})$")]
  public void Fails(string code) => Assert.That(this._diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

  [Then("^\"BitCast\\.(\\w+)\\[validate trap (\\w+)\\] %u\" with u = 0x([0-9A-Fa-f]+) gives the trap \\2$")]
  public void Validated(string to, string trap, string value) {
    this._module = Casting(IrType.U8, Type(to), IrIntrinsicOp.BitCastValidated);
    this._arguments = [byte.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)];
    this.Interpret();
    this.Trap(trap);
  }

  [Given("^a module with aliasing\\(strict-c\\) and a load of (\\w+) through an OverlayView of a region last stored as (\\w+)$")]
  public void StrictAliasing(string read, string stored) {
    var (readType, storedType) = (Type(read), Type(stored));
    var region = new IrLocal("region", IrType.Array(storedType));
    var pointer = new IrLocal("p", IrType.Pointer(storedType));
    this._module = Function(readType, [region], [pointer],
      new IrDeclare(pointer, new IrIntrinsic(IrIntrinsicOp.Pin, pointer.Type, [new IrLocalRef(region)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [new IrLocalRef(pointer), new IrConst(storedType, 1)])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.PointerLoad, readType, [new IrIntrinsic(IrIntrinsicOp.PointerCast, IrType.Pointer(readType), [new IrLocalRef(pointer)])]))) with { Aliasing = IrAliasing.StrictC };
  }

}
