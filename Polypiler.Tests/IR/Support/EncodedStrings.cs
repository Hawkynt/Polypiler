using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Strings;

namespace Polypiler.Tests.IR;

/// <summary>
/// Building and running the encoded strings of #379 by hand: a constant of a .NET text or of code units,
/// the nodes of each operation with their constant arguments, and a module of one function that returns
/// a node, verified before it runs. Shared by the unit tests and the steps of <c>ir-string.feature</c>.
/// </summary>
internal static class EncodedStrings {

  /// <summary>The type <c>string&lt;enc&gt;</c>.</summary>
  public static IrType Type(TextEncoding encoding, bool validated = true) => IrType.EncodedString(encoding, validated);

  /// <summary>The constant of a .NET text, scalar by scalar.</summary>
  public static IrIntrinsic Text(TextEncoding encoding, string text) => StringOpcodes.Literal(Type(encoding), IrText.Of(encoding, text).Units);

  /// <summary>The constant of code units, of a validated type or not.</summary>
  public static IrIntrinsic Units(TextEncoding encoding, bool validated, params ushort[] units) => StringOpcodes.Literal(Type(encoding, validated), units);

  /// <summary>A constant integer of a type.</summary>
  public static IrConst Number(long value, IrType? type = null) => new(type ?? IrType.I64, value);

  /// <summary><c>StrLen</c>.</summary>
  public static IrIntrinsic Length(IrExpr text, IndexUnit unit, IrType? type = null)
    => new(IrIntrinsicOp.StrLen, type ?? IrType.U64, [text, StringOpcodes.Unit(unit)]);

  /// <summary><c>StrAt</c>.</summary>
  public static IrIntrinsic At(IrExpr text, long index, IndexUnit unit)
    => new(IrIntrinsicOp.StrAt, StringOpcodes.ElementType(text.Type, unit), [text, Number(index), StringOpcodes.Unit(unit)]);

  /// <summary><c>StrSlice</c>.</summary>
  public static IrIntrinsic Slice(IrExpr text, long start, long length, IndexUnit unit, SliceBoundary boundary)
    => new(IrIntrinsicOp.StrSlice, StringOpcodes.SliceType(text.Type, unit, boundary), [text, Number(start), Number(length), StringOpcodes.Unit(unit), StringOpcodes.Boundary(boundary)]);

  /// <summary><c>StrConcat</c> of encoded strings of one encoding.</summary>
  public static IrIntrinsic Concat(params IrExpr[] parts)
    => new(IrIntrinsicOp.StrConcat, Type(parts[0].Type.Encoding!.Value, parts.All(part => part.Type.Validated)), parts);

  /// <summary><c>StrEq</c>.</summary>
  public static IrIntrinsic Equal(IrExpr left, IrExpr right) => new(IrIntrinsicOp.StrEq, IrType.Bool, [left, right]);

  /// <summary><c>StrCmp</c>.</summary>
  public static IrIntrinsic Compare(IrExpr left, IrExpr right) => new(IrIntrinsicOp.StrCmp, IrType.I32, [left, right]);

  /// <summary>A new array of code units of an encoding.</summary>
  public static IrIntrinsic Array(TextEncoding encoding, params ushort[] units) {
    var unit = TextEncodings.CodeUnit(encoding);
    return new(IrIntrinsicOp.ArrayOf, IrType.Array(unit), [.. units.Select(value => (IrExpr)new IrConst(unit, value))]);
  }

  /// <summary><c>StrFromUnits</c> of an array of the code units.</summary>
  public static IrIntrinsic FromUnits(TextEncoding encoding, UnitsPolicy policy, params ushort[] units)
    => new(IrIntrinsicOp.StrFromUnits, Type(encoding, policy != UnitsPolicy.Unvalidated), [Array(encoding, units), StringOpcodes.Policy(policy)]);

  /// <summary><c>StrUnits</c>.</summary>
  public static IrIntrinsic UnitsOf(IrExpr text) => new(IrIntrinsicOp.StrUnits, IrType.Array(TextEncodings.CodeUnit(text.Type.Encoding!.Value)), [text]);

  /// <summary><c>StrFromScalar</c>.</summary>
  public static IrIntrinsic FromScalar(TextEncoding encoding, long scalar) => new(IrIntrinsicOp.StrFromScalar, Type(encoding), [Number(scalar, IrType.U32)]);

  /// <summary>A module with one public function F that returns the expression.</summary>
  public static IrModule Returning(IrExpr value)
    => new("M", [new IrFunction("F", true, value.Type, [], [], new IrBlock([new IrReturn(value)]))]);

  /// <summary>What the verifier says of a module that returns the expression.</summary>
  public static IReadOnlyList<Diagnostic> Verify(IrExpr value) => IrVerifier.Verify(Returning(value));

  /// <summary>The value of a well-typed expression.</summary>
  public static object? Run(IrExpr value) {
    var module = Returning(value);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return IrInterpreter.Call(module, "F", []);
  }

  /// <summary>The trap a well-typed expression raises.</summary>
  public static IrTrap Trap(IrExpr value) {
    var module = Returning(value);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return Assert.Throws<IrTrapException>(() => IrInterpreter.Call(module, "F", []))!.Trap;
  }

  /// <summary>The value of an expression, or the trap it raises as <c>trap &lt;name&gt;</c>.</summary>
  public static object? Outcome(IrExpr value) {
    var module = Returning(value);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    try {
      return IrInterpreter.Call(module, "F", []);
    } catch (IrTrapException trap) {
      return "trap " + trap.Trap;
    }
  }

  /// <summary>Code units in upper-case hexadecimal without separators, <c>-</c> for none, as the twins write them.</summary>
  public static string Hex(IEnumerable<ushort> units, int digits = 2) {
    var text = string.Concat(units.Select(unit => unit.ToString("X" + digits, System.Globalization.CultureInfo.InvariantCulture)));
    return text.Length == 0 ? "-" : text;
  }

  /// <summary>The code units hexadecimal text writes, two digits each, as the twins write them.</summary>
  public static ushort[] FromHex(string hex)
    => hex == "-" ? [] : [.. Enumerable.Range(0, hex.Length / 2).Select(index => Convert.ToUInt16(hex.Substring(index * 2, 2), 16))];

}
