using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.JavaScript;

internal static partial class JavaScriptLibrary {

  /// <summary>
  /// The string operations (<see cref="StringLibrary.Checked"/>, #1358). ECMAScript's own methods never
  /// trap: <c>charCodeAt</c> gives a NaN and <c>substring</c> clamps where the IR traps, so the code unit
  /// at an index, a range and the first index from a position are the helpers that check and then call
  /// the method. What a level has - the searches from the start and the end, <c>startsWith</c>,
  /// <c>padStart</c>, <c>trimStart</c> and the others from their level on, the comparison of two
  /// operands read once, a replacement of constants - the writer writes itself; what it lacks, and the
  /// algorithms ECMAScript has no method for, are the helpers of the library.
  /// </summary>
  private static IEnumerable<(IrIntrinsicOp, Row)> StringRows => [
    (IrIntrinsicOp.StrCodeUnitAt, Strings),
    (IrIntrinsicOp.StrFromCodeUnits, Strings),
    (IrIntrinsicOp.StrToCodeUnits, Strings),
    (IrIntrinsicOp.StrRepeat, Strings),
    (IrIntrinsicOp.StrSubstring, Strings),
    (IrIntrinsicOp.StrCodePointAt, Strings),
    (IrIntrinsicOp.StrNextCodePoint, Strings),
    (IrIntrinsicOp.StrCompareOrdinal, new Row((node, _) => !(Once(node.Arguments[0]) && Once(node.Arguments[1])), StringLibrary.Checked)),
    (IrIntrinsicOp.StrIndexOf, new Row((node, _) => node.Arguments.Count == 3 && node.Arguments[2] is not IrConst { Value: 0 }, StringLibrary.Checked)),
    (IrIntrinsicOp.StrLastIndexOf, new Row((node, _) => node.Arguments.Count == 3 && !IsLength(node.Arguments[2], node.Arguments[0]), StringLibrary.Checked)),
    (IrIntrinsicOp.StrStartsWith, new Row((_, context) => !context.Native(".startsWith"), StringLibrary.Checked)),
    (IrIntrinsicOp.StrEndsWith, new Row((_, context) => !context.Native(".endsWith"), StringLibrary.Checked)),
    (IrIntrinsicOp.StrReplaceAll, new Row((node, _) => node.Arguments[1].Type.IsString && node.Arguments[1] is not IrStrConst { Value.Length: > 0 }, StringLibrary.Checked)),
    (IrIntrinsicOp.StrReplaceFirst, new Row((node, _) => !(node.Arguments[1] is IrStrConst && node.Arguments[2] is IrStrConst), StringLibrary.Checked)),
    (IrIntrinsicOp.StrTrim, Trim("trim")),
    (IrIntrinsicOp.StrTrimStart, Trim("trimStart")),
    (IrIntrinsicOp.StrTrimEnd, Trim("trimEnd")),
    (IrIntrinsicOp.StrPadStart, new Row((_, context) => !context.Native(".padStart"), StringLibrary.Checked)),
    (IrIntrinsicOp.StrPadEnd, new Row((_, context) => !context.Native(".padEnd"), StringLibrary.Checked))
  ];

  private static Row Strings => new((_, _) => true, StringLibrary.Checked);

  /// <summary>A trim: ECMA-262's white space with the method of the level, any other trim with the helper of its set.</summary>
  private static Row Trim(string method)
    => new((node, context) => !(StringOperations.SetOf(node) == WhitespaceSet.Ecma && context.Native("." + method)), StringLibrary.Checked);

  /// <summary>Whether an operand can be read twice without being evaluated twice: a variable or a constant.</summary>
  private static bool Once(IrExpr value) => value is IrLocalRef or IrStrConst or IrConstRef;

  /// <summary>Whether a position is the length of the string searched, read from the same variable or constant: the search from the end.</summary>
  private static bool IsLength(IrExpr position, IrExpr text)
    => position is IrIntrinsic { Op: IrIntrinsicOp.StrLength } length && (length.Arguments[0], text) switch {
      (IrLocalRef left, IrLocalRef right) => ReferenceEquals(left.Local, right.Local),
      (IrStrConst left, IrStrConst right) => left.Value == right.Value,
      _ => false
    };

}
