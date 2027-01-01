using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The rows of the capability table for the string operations of the IR. Every search, comparison
/// and replacement is written with its ordinal member, never with one that compares by culture; a
/// code unit is a <c>ushort</c> in the generated class and is cast to <c>char</c> where a member
/// takes one; C#'s own <c>char</c> (<c>u16'Char</c>, ADR 0011) is read, made into a string and taken
/// apart as a <c>char</c>. What no framework has - the replacement of the first occurrence, ECMA-262's white
/// space, padding with a string, the code point of a lone surrogate - is a helper of the library
/// (<see cref="StringLibrary"/>) in every profile, copied into the class where it is used.
/// </summary>
internal static class CSharpStringRows {

  private const string Ordinal = "global::System.StringComparison.Ordinal";

  private static readonly IrTypeKind[] _text = [IrTypeKind.String];
  private static readonly IrTypeKind[] _unit = [IrTypeKind.U16];

  /// <summary>Every row of the string operations.</summary>
  public static IEnumerable<CSharpCapability> All => [
    Written("String.Length", IrIntrinsicOp.StrLength, _text, "{0}.Length"),
    Written("String.Chars[Int32] as a char", IrIntrinsicOp.StrCodeUnitAt, _text, "{0}[{1}]").When(intrinsic => IsChar(intrinsic.Type)),
    Written("String.Chars[Int32]", IrIntrinsicOp.StrCodeUnitAt, _text, "(ushort){0}[{1}]"),
    CSharpCapability.OfOperation("String.Concat(String, String)", CSharpProfile.Net20, IrIntrinsicOp.StrConcat, _text, new CSharpForm("string.Concat")),
    Written("Char.ToString(Char) of a char", IrIntrinsicOp.StrFromCodeUnit, _unit, "char.ToString({0})").When(intrinsic => IsChar(intrinsic.Arguments[0].Type)),
    Written("Char.ToString(Char)", IrIntrinsicOp.StrFromCodeUnit, _unit, "char.ToString((char){0})"),
    Written("String(Char[])", IrIntrinsicOp.StrFromCodeUnits, [IrTypeKind.Array], "new string({0})").When(intrinsic => intrinsic.Arguments.Count == 1 && IsChar(intrinsic.Arguments[0].Type.Element!)),
    Written("String(Char[], Int32, Int32)", IrIntrinsicOp.StrFromCodeUnits, [IrTypeKind.Array], "new string({0}, {1}, {2})").When(intrinsic => IsChar(intrinsic.Arguments[0].Type.Element!)),
    Helped("String(Char[]) from code units", IrIntrinsicOp.StrFromCodeUnits, [IrTypeKind.Array]).When(Arguments(1)),
    Helped("String(Char[], Int32, Int32) from code units", IrIntrinsicOp.StrFromCodeUnits, [IrTypeKind.Array]),
    Written("String.ToCharArray()", IrIntrinsicOp.StrToCodeUnits, _text, "{0}.ToCharArray()").When(intrinsic => IsChar(intrinsic.Type.Element!)),
    Helped("String.ToCharArray() as code units", IrIntrinsicOp.StrToCodeUnits, _text),
    Written("String(Char, Int32)", IrIntrinsicOp.StrRepeat, _unit, "new string((char){0}, {1})"),
    Helped("repetition of a string", IrIntrinsicOp.StrRepeat, _text),
    // Substring throws an ArgumentOutOfRangeException for a range outside the string, where the IR traps with an
    // index out of range: the helper checks first in every profile (#2600).
    Checked("String.Substring(Int32) after the range check of the IR", IrIntrinsicOp.StrSubstring, CSharpHelpers.SubstringFrom).When(Arguments(2)),
    Checked("String.Substring(Int32, Int32) after the range check of the IR", IrIntrinsicOp.StrSubstring, CSharpHelpers.Substring),
    CSharpCapability.OfOperation("String.Equals(String, String)", CSharpProfile.Net20, IrIntrinsicOp.StrEquals, _text, new CSharpForm("string.Equals")),
    Written("String.CompareOrdinal(String, String)", IrIntrinsicOp.StrCompareOrdinal, _text, "global::System.Math.Sign(string.CompareOrdinal({0}, {1}))"),
    Written("String.IndexOf(String, StringComparison)", IrIntrinsicOp.StrIndexOf, _text, $"{{0}}.IndexOf({{1}}, {Ordinal})").When(Arguments(2)),
    Written("String.IndexOf(String, Int32, StringComparison)", IrIntrinsicOp.StrIndexOf, _text, $"{{0}}.IndexOf({{1}}, {{2}}, {Ordinal})"),
    Written("String.IndexOf(Char)", IrIntrinsicOp.StrIndexOf, _unit, "{0}.IndexOf((char){1})").When(Arguments(2)),
    Written("String.IndexOf(Char, Int32)", IrIntrinsicOp.StrIndexOf, _unit, "{0}.IndexOf((char){1}, {2})"),
    // .NET Framework finds an empty needle at the last index, .NET 5 and later at the length; the helper has one answer.
    Helped("last index of a string", IrIntrinsicOp.StrLastIndexOf, _text).When(Arguments(2)),
    Helped("last index of a string at or before a position", IrIntrinsicOp.StrLastIndexOf, _text),
    Written("String.LastIndexOf(Char)", IrIntrinsicOp.StrLastIndexOf, _unit, "{0}.LastIndexOf((char){1})").When(Arguments(2)),
    Helped("last index of a code unit at or before a position", IrIntrinsicOp.StrLastIndexOf, _unit),
    Written("String.StartsWith(String, StringComparison)", IrIntrinsicOp.StrStartsWith, _text, $"{{0}}.StartsWith({{1}}, {Ordinal})"),
    Library("String.StartsWith(Char)", CSharpProfile.NetStandard21, IrIntrinsicOp.StrStartsWith, _unit, "{0}.StartsWith((char){1})"),
    Written("String.EndsWith(String, StringComparison)", IrIntrinsicOp.StrEndsWith, _text, $"{{0}}.EndsWith({{1}}, {Ordinal})"),
    Library("String.EndsWith(Char)", CSharpProfile.NetStandard21, IrIntrinsicOp.StrEndsWith, _unit, "{0}.EndsWith((char){1})"),
    // String.Contains(String) is ordinal in every framework.
    Written("String.Contains(String)", IrIntrinsicOp.StrContains, _text, "{0}.Contains({1})"),
    Row("String.Contains(Char)", CSharpProfile.NetStandard21, IrIntrinsicOp.StrContains, _unit, "{0}.Contains((char){1})", "({0}.IndexOf((char){1}) >= 0)"),
    // String.Replace(String, String) is ordinal in every framework and throws for an empty needle.
    Written("String.Replace(String, String)", IrIntrinsicOp.StrReplaceAll, _text, "{0}.Replace({1}, {2})"),
    Written("String.Replace(Char, Char)", IrIntrinsicOp.StrReplaceAll, _unit, "{0}.Replace((char){1}, (char){2})"),
    Helped("replacement of the first occurrence", IrIntrinsicOp.StrReplaceFirst, _text),
    Row("String.Split(Char, StringSplitOptions)", CSharpProfile.NetStandard21, IrIntrinsicOp.StrSplit, _unit, "{0}.Split((char){1})", "{0}.Split(new char[] { (char){1} })")
      .When(Unlimited),
    Helped("split of ECMA-262 at a code unit", IrIntrinsicOp.StrSplit, _unit),
    Helped("split of ECMA-262 at a string", IrIntrinsicOp.StrSplit, _text),
    Written("String.Join(String, String[])", IrIntrinsicOp.StrJoin, _text, "string.Join({0}, {1})"),
    // Before .NET Framework 4 Trim kept a list of its own; from 4 on it trims what char.IsWhiteSpace accepts.
    Trimmed("String.Trim()", IrIntrinsicOp.StrTrim, "{0}.Trim()"),
    Trimmed("String.TrimStart()", IrIntrinsicOp.StrTrimStart, "{0}.TrimStart()"),
    Trimmed("String.TrimEnd()", IrIntrinsicOp.StrTrimEnd, "{0}.TrimEnd()"),
    Ecma("trim of ECMA-262", IrIntrinsicOp.StrTrim),
    Ecma("trimStart of ECMA-262", IrIntrinsicOp.StrTrimStart),
    Ecma("trimEnd of ECMA-262", IrIntrinsicOp.StrTrimEnd),
    Helped("padStart of ECMA-262", IrIntrinsicOp.StrPadStart, _text),
    Helped("padEnd of ECMA-262", IrIntrinsicOp.StrPadEnd, _text),
    // Char.ConvertToUtf32 throws for a lone surrogate, where codePointAt returns the code unit.
    Helped("codePointAt of ECMA-262", IrIntrinsicOp.StrCodePointAt, _text),
    Written("Char.IsSurrogatePair(String, Int32)", IrIntrinsicOp.StrNextCodePoint, _text, "(char.IsSurrogatePair({0}, {1}) ? 2 : 1)")
  ];

  /// <summary>Whether a type is C#'s <c>char</c> (ADR 0011), which C# writes without a cast from <c>ushort</c>.</summary>
  private static bool IsChar(IrType type) => type.Logical == IrLogicalType.Char;

  /// <summary>Whether a node has the given number of arguments, which tells the short form of an operation from the long one.</summary>
  private static System.Func<IrIntrinsic, bool> Arguments(int count) => intrinsic => intrinsic.Arguments.Count == count;

  /// <summary>Whether a split has no limit: a negative constant.</summary>
  private static bool Unlimited(IrIntrinsic intrinsic) => intrinsic.Arguments[2] is IrConst { Value: < 0 };

  /// <summary>A row that C# writes with a member every profile has.</summary>
  private static CSharpCapability Written(string name, IrIntrinsicOp op, IrTypeKind[] operands, string template)
    => CSharpCapability.OfOperation(name, CSharpProfile.Net20, op, operands, new CSharpForm(null, Template: template));

  /// <summary>A row written by a helper of the backend in every profile: the check of the IR, then the member.</summary>
  private static CSharpCapability Checked(string name, IrIntrinsicOp op, CSharpHelper helper)
    => CSharpCapability.OfOperation(name, null, op, _text, null, new CSharpForm(null), helper);

  /// <summary>A row with a member from a profile on and a replacement before it.</summary>
  private static CSharpCapability Row(string name, CSharpProfile since, IrIntrinsicOp op, IrTypeKind[] operands, string native, string replacement)
    => CSharpCapability.OfOperation(name, since, op, operands, new CSharpForm(null, Template: native), new CSharpForm(null, Template: replacement));

  /// <summary>A row with a member from a profile on and the helper of the library (<see cref="StringLibrary"/>) before it.</summary>
  private static CSharpCapability Library(string name, CSharpProfile since, IrIntrinsicOp op, IrTypeKind[] operands, string native)
    => CSharpCapability.OfOperation(name, since, op, operands, new CSharpForm(null, Template: native)).WithLibrary(StringLibrary.Call);

  /// <summary>A row that no framework has: in every profile the helper of the library (<see cref="StringLibrary"/>).</summary>
  private static CSharpCapability Helped(string name, IrIntrinsicOp op, IrTypeKind[] operands)
    => CSharpCapability.OfOperation(name, null, op, operands, null).WithLibrary(StringLibrary.Call);

  /// <summary>A trim of .NET's white space: the member from .NET Framework 4 on, the helper of the library with the table before.</summary>
  private static CSharpCapability Trimmed(string name, IrIntrinsicOp op, string native)
    => Library(name, CSharpProfile.Net46, op, _text, native).When(intrinsic => StringOperations.SetOf(intrinsic) == WhitespaceSet.DotNet);

  /// <summary>A trim of ECMA-262's white space, which is a helper of the library in every profile.</summary>
  private static CSharpCapability Ecma(string name, IrIntrinsicOp op)
    => Helped(name, op, _text).When(intrinsic => StringOperations.SetOf(intrinsic) == WhitespaceSet.Ecma);

}
