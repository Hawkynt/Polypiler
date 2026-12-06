using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Semantics;

/// <summary>
/// <c>str.lower</c>, <c>upper</c> and <c>casefold</c> (#1835) as CPython 3.14's
/// <c>Objects/unicodeobject.c</c> computes them, over the case mappings of the Unicode Character
/// Database 16.0.0 that <see cref="Syntax.PyUnicode"/> reads: each code point replaced by its full
/// mapping, which may be several code points, and a capital sigma lowered to the final form where a
/// cased letter comes before it and none after it, case-ignorable code points skipped either way
/// (Unicode §3.13, the Final_Sigma condition). The target runtime's own case mapping is never used:
/// its Unicode version and its special casings differ from CPython's.
/// </summary>
public static partial class PyHelpers {

  /// <summary><c>str → str</c>: <c>s.lower()</c>.</summary>
  public const string StrLower = "PlyPyStrLower";

  /// <summary><c>str → str</c>: <c>s.upper()</c>.</summary>
  public const string StrUpper = "PlyPyStrUpper";

  /// <summary><c>str → str</c>: <c>s.casefold()</c>.</summary>
  public const string StrCasefold = "PlyPyStrCasefold";

  private const string LowerIndex = "PlyPyLowerIndex";
  private const string UpperIndex = "PlyPyUpperIndex";
  private const string FoldIndex = "PlyPyFoldIndex";
  private const string Cased = "PlyPyCased";
  private const string CaseIgnorable = "PlyPyCaseIgnorable";
  private const string CasedAfter = "PlyPyCasedAfter";

  private const int CapitalSigma = 0x3A3;

  /// <summary>The code points <c>lower</c> changes, ascending.</summary>
  public static IrModuleConst LowerKeys { get; } = Keys("PlyPyLowerKeys", Syntax.PyUnicode.LowerMappings);

  /// <summary>What each of <see cref="LowerKeys"/> lowers to, in their order.</summary>
  public static IrModuleConst LowerValues { get; } = Values("PlyPyLowerValues", Syntax.PyUnicode.LowerMappings);

  /// <summary>The code points <c>upper</c> changes, ascending.</summary>
  public static IrModuleConst UpperKeys { get; } = Keys("PlyPyUpperKeys", Syntax.PyUnicode.UpperMappings);

  /// <summary>What each of <see cref="UpperKeys"/> uppers to, in their order.</summary>
  public static IrModuleConst UpperValues { get; } = Values("PlyPyUpperValues", Syntax.PyUnicode.UpperMappings);

  /// <summary>The code points <c>casefold</c> changes, ascending.</summary>
  public static IrModuleConst FoldKeys { get; } = Keys("PlyPyFoldKeys", Syntax.PyUnicode.FoldMappings);

  /// <summary>What each of <see cref="FoldKeys"/> folds to, in their order.</summary>
  public static IrModuleConst FoldValues { get; } = Values("PlyPyFoldValues", Syntax.PyUnicode.FoldMappings);

  /// <summary>The code points of the property Cased: the low and the high end of each range, the ranges ascending.</summary>
  public static IrModuleConst CasedRanges { get; } = Ranges("PlyPyCasedRanges", Syntax.PyUnicode.Cased);

  /// <summary>The code points of the property Case_Ignorable, as <see cref="CasedRanges"/> holds Cased.</summary>
  public static IrModuleConst CaseIgnorableRanges { get; } = Ranges("PlyPyCaseIgnorableRanges", Syntax.PyUnicode.CaseIgnorable);

  private static IrModuleConst Keys(string name, IReadOnlyList<(int Point, string Mapping)> mappings)
    => new(name, IrType.Array(IrType.I32), [.. mappings.Select(mapping => (long)mapping.Point)]);

  private static IrModuleConst Values(string name, IReadOnlyList<(int Point, string Mapping)> mappings)
    => IrModuleConst.OfStrings(name, IrType.Array(IrType.String), [.. mappings.Select(mapping => mapping.Mapping)]);

  private static IrModuleConst Ranges(string name, IReadOnlyList<(int Low, int High)> ranges)
    => new(name, IrType.Array(IrType.I32), [.. ranges.SelectMany(range => new long[] { range.Low, range.High })]);

  /// <summary>The tables the case helpers of a module read, for <see cref="Constants"/>.</summary>
  private static IEnumerable<IrModuleConst> CaseTables(ISet<string> names)
    => new (string Helper, IrModuleConst[] Tables)[] {
      (LowerIndex, [LowerKeys, LowerValues]), (UpperIndex, [UpperKeys, UpperValues]), (FoldIndex, [FoldKeys, FoldValues]),
      (Cased, [CasedRanges]), (CaseIgnorable, [CaseIgnorableRanges])
    }.Where(entry => names.Contains(entry.Helper)).SelectMany(entry => entry.Tables);

  private static IEnumerable<IrFunction> BuildCasing() => [
    BuildIndex(LowerIndex, LowerKeys), BuildIndex(UpperIndex, UpperKeys), BuildIndex(FoldIndex, FoldKeys),
    BuildInRanges(Cased, CasedRanges), BuildInRanges(CaseIgnorable, CaseIgnorableRanges), BuildCasedAfter(),
    BuildCaseMap(StrLower, LowerIndex, LowerValues, true), BuildCaseMap(StrUpper, UpperIndex, UpperValues, false), BuildCaseMap(StrCasefold, FoldIndex, FoldValues, false)
  ];

  /// <summary><c>i32 → i32</c>: where a code point stands among the keys of a table, a binary search; -1 where it is not one.</summary>
  private static IrFunction BuildIndex(string name, IrModuleConst keys) {
    var c = Local("c", _i32);
    var (low, high, middle) = (Local("low", _i32), Local("high", _i32), Local("middle", _i32));
    IrExpr Key() => new IrArrayLoad(new IrConstRef(keys), Ref(middle));
    return Function(name, _i32, [c],
      Declare(low, Int32(0)),
      Declare(high, new IrArrayLength(new IrConstRef(keys))),
      While(Less(Ref(low), Ref(high)),
        Declare(middle, Binary(IrBinaryOp.Divide, Plus(Ref(low), Ref(high)), Int32(2))),
        IfElse(Less(Ref(c), Key()), [Assign(high, Ref(middle))], [
          IfElse(Less(Key(), Ref(c)), [Assign(low, Plus(Ref(middle), Int32(1)))], [Return(Ref(middle))])
        ])),
      Return(Int32(-1)));
  }

  /// <summary><c>i32 → bool</c>: whether a code point lies in one of the ranges of a table, a binary search.</summary>
  private static IrFunction BuildInRanges(string name, IrModuleConst ranges) {
    var c = Local("c", _i32);
    var (low, high, middle) = (Local("low", _i32), Local("high", _i32), Local("middle", _i32));
    IrExpr Bound(int end) => new IrArrayLoad(new IrConstRef(ranges), Plus(Binary(IrBinaryOp.Multiply, Ref(middle), Int32(2)), Int32(end)));
    return Function(name, _bool, [c],
      Declare(low, Int32(0)),
      Declare(high, Binary(IrBinaryOp.Divide, new IrArrayLength(new IrConstRef(ranges)), Int32(2))),
      While(Less(Ref(low), Ref(high)),
        Declare(middle, Binary(IrBinaryOp.Divide, Plus(Ref(low), Ref(high)), Int32(2))),
        IfElse(Less(Ref(c), Bound(0)), [Assign(high, Ref(middle))], [
          IfElse(Less(Bound(1), Ref(c)), [Assign(low, Plus(Ref(middle), Int32(1)))], [Return(Bool(true))])
        ])),
      Return(Bool(false)));
  }

  /// <summary><c>(str, i32) → bool</c>: whether the first code point from a position on that is not case-ignorable is cased; <see langword="false"/> at the end.</summary>
  private static IrFunction BuildCasedAfter() {
    var (s, i, c) = (Local("s", _str), Local("i", _i32), Local("c", _i32));
    return Function(CasedAfter, _bool, [s, i],
      While(Less(Ref(i), Length(Ref(s))),
        Declare(c, Intrinsic(IrIntrinsicOp.StrCodePointAt, _i32, Ref(s), Ref(i))),
        new IrIf(Not(Call(CaseIgnorable, _bool, Ref(c))), new IrBlock([Return(Call(Cased, _bool, Ref(c)))]), null),
        Assign(i, Plus(Ref(i), Intrinsic(IrIntrinsicOp.StrNextCodePoint, _i32, Ref(s), Ref(i))))),
      Return(Bool(false)));
  }

  /// <summary>
  /// <c>str → str</c>: every code point replaced by its mapping in a table, or kept where the table
  /// has none; with <paramref name="sigma"/>, a capital sigma lowered by the final sigma rule, the
  /// cased letter before it tracked as the walk goes.
  /// </summary>
  private static IrFunction BuildCaseMap(string name, string index, IrModuleConst values, bool sigma) {
    var (s, r) = (Local("s", _str), Local("r", _str));
    var (i, w, c, at) = (Local("i", _i32), Local("w", _i32), Local("c", _i32), Local("at", _i32));
    var cased = Local("cased", _bool);
    IrStmt mapped = Append(r, Choose(Less(Ref(at), Int32(0)), Substring(Ref(s), Ref(i), Ref(w)), new IrArrayLoad(new IrConstRef(values), Ref(at))));
    IrStmt[] step = sigma
      ? [
        Declare(at, Call(index, _i32, Ref(c))),
        IfElse(Equal(Ref(c), Int32(CapitalSigma)),
          [Append(r, Choose(All2(Ref(cased), Not(Call(CasedAfter, _bool, Ref(s), Plus(Ref(i), Ref(w))))), Text("ς"), Text("σ")))],
          [mapped]),
        new IrIf(Not(Call(CaseIgnorable, _bool, Ref(c))), new IrBlock([Assign(cased, Call(Cased, _bool, Ref(c)))]), null)
      ]
      : [Declare(at, Call(index, _i32, Ref(c))), mapped];
    return Function(name, _str, [s], [
      Declare(r, Text("")),
      Declare(i, Int32(0)),
      .. sigma ? new[] { Declare(cased, Bool(false)) } : [],
      While(Less(Ref(i), Length(Ref(s))), [
        Declare(c, Intrinsic(IrIntrinsicOp.StrCodePointAt, _i32, Ref(s), Ref(i))),
        Declare(w, Intrinsic(IrIntrinsicOp.StrNextCodePoint, _i32, Ref(s), Ref(i))),
        .. step,
        Assign(i, Plus(Ref(i), Ref(w)))]),
      Return(Ref(r))]);
  }

}
