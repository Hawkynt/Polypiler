using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.Legalize;

/// <summary>
/// The string operations of the IR as the helpers of the library compute them (<see cref="HelperOperations"/>,
/// the family of <c>StringSplit</c>): which helper a node of an operation calls, with which further
/// arguments. A backend decides for each node whether its target's own library has a member for it;
/// where it has none, this is what the node becomes, the same for every backend.
/// </summary>
public static class StringLibrary {

  /// <summary>
  /// A node of a string operation as the call of its helper of the library; <see langword="null"/> for
  /// a node the library has no helper for: an operation every target writes itself, or a form of one
  /// that is (the last index of a code unit in the whole string, the split at a code unit without a limit).
  /// </summary>
  /// <param name="node">The node, an <see cref="IrIntrinsic"/> whose operands are legalized.</param>
  /// <param name="calls">Makes the calls.</param>
  /// <returns>An expression of the type of the node that evaluates its arguments once, in their order.</returns>
  public static IrExpr? Call(IrExpr node, LibraryCalls calls) {
    ArgumentNullException.ThrowIfNull(calls);
    if (node is not IrIntrinsic intrinsic || intrinsic.Arguments.Count == 0)
      return null;

    var arguments = intrinsic.Arguments;
    var unit = arguments.Count > 1 && arguments[1].Type.Representation == IrType.U16;
    IrExpr Helper(string name, params System.Collections.Generic.IReadOnlyList<IrExpr> values) => calls.Call(name, intrinsic.Type, values);
    IrExpr Flag(bool value) => new IrConst(IrType.Bool, value ? 1 : 0);
    return (intrinsic.Op, arguments.Count) switch {
      // An array of C#'s char (u16'Char, ADR 0011) is the form a target has itself, and the one the helpers are written with.
      (IrIntrinsicOp.StrFromCodeUnits, 1) when arguments[0].Type.Element == IrType.U16 => Helper("StringOfAllCodeUnits", arguments),
      (IrIntrinsicOp.StrFromCodeUnits, 3) when arguments[0].Type.Element == IrType.U16 => Helper("StringOfCodeUnits", arguments),
      (IrIntrinsicOp.StrToCodeUnits, 1) when intrinsic.Type.Element == IrType.U16 => Helper("StringToCodeUnits", arguments),
      (IrIntrinsicOp.StrRepeat, 2) when !arguments[0].Type.IsInteger => Helper("StringRepeat", arguments),
      (IrIntrinsicOp.StrLastIndexOf, 2) when !unit => Helper("StringLastIndexOfAll", arguments),
      (IrIntrinsicOp.StrLastIndexOf, 3) => Helper(unit ? "StringLastIndexOfUnit" : "StringLastIndexOf", arguments),
      (IrIntrinsicOp.StrStartsWith, 2) when unit => Helper("StringStartsWithUnit", arguments),
      (IrIntrinsicOp.StrEndsWith, 2) when unit => Helper("StringEndsWithUnit", arguments),
      (IrIntrinsicOp.StrReplaceFirst, 3) => Helper("StringReplaceFirst", arguments),
      (IrIntrinsicOp.StrSplit, 3) => Helper("StringSplit", arguments[0],
        unit ? new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [arguments[1]]) : arguments[1], arguments[2]),
      (IrIntrinsicOp.StrTrim or IrIntrinsicOp.StrTrimStart or IrIntrinsicOp.StrTrimEnd, 2) when StringOperations.SetOf(intrinsic) is { } set
        => Helper(set == WhitespaceSet.Ecma ? "StringTrimEcma" : "StringTrimDotNet", arguments[0],
          Flag(intrinsic.Op != IrIntrinsicOp.StrTrimEnd), Flag(intrinsic.Op != IrIntrinsicOp.StrTrimStart)),
      (IrIntrinsicOp.StrPadStart or IrIntrinsicOp.StrPadEnd, 3) => Helper("StringPad", [.. arguments, Flag(intrinsic.Op == IrIntrinsicOp.StrPadStart)]),
      (IrIntrinsicOp.StrCodePointAt, 2) => Helper("StringCodePointAt", arguments),
      _ => null
    };
  }

}
