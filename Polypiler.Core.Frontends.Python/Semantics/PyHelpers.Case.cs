using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Semantics;

/// <summary>
/// <c>str.lower</c>, <c>upper</c> and <c>casefold</c> (#1835) as CPython 3.14's
/// <c>Objects/unicodeobject.c</c> computes them, over the case mappings of the Unicode Character
/// Database 16.0.0: each code point replaced by its full mapping, which may be several code points,
/// and a capital sigma lowered to the final form where a cased letter comes before it and none after
/// it, case-ignorable code points skipped either way (Unicode §3.13, the Final_Sigma condition). The
/// functions and their tables are <see cref="IrCaseMapping"/>'s, which the JavaScript frontend shares
/// (#2470). The target runtime's own case mapping is never used: its Unicode version and its special
/// casings differ from CPython's.
/// </summary>
public static partial class PyHelpers {

  private static readonly IrCaseMapping _casing = new(Prefix);

  /// <summary><c>str → str</c>: <c>s.lower()</c>.</summary>
  public const string StrLower = Prefix + "StrLower";

  /// <summary><c>str → str</c>: <c>s.upper()</c>.</summary>
  public const string StrUpper = Prefix + "StrUpper";

  /// <summary><c>str → str</c>: <c>s.casefold()</c>.</summary>
  public const string StrCasefold = Prefix + "StrCasefold";

  /// <summary>The code points <c>lower</c> changes, ascending.</summary>
  public static IrModuleConst LowerKeys => _casing.LowerKeys;

  /// <summary>What each of <see cref="LowerKeys"/> lowers to, in their order.</summary>
  public static IrModuleConst LowerValues => _casing.LowerValues;

  /// <summary>The code points <c>upper</c> changes, ascending.</summary>
  public static IrModuleConst UpperKeys => _casing.UpperKeys;

  /// <summary>What each of <see cref="UpperKeys"/> uppers to, in their order.</summary>
  public static IrModuleConst UpperValues => _casing.UpperValues;

  /// <summary>The code points <c>casefold</c> changes, ascending.</summary>
  public static IrModuleConst FoldKeys => _casing.FoldKeys;

  /// <summary>What each of <see cref="FoldKeys"/> folds to, in their order.</summary>
  public static IrModuleConst FoldValues => _casing.FoldValues;

  /// <summary>The code points of the property Cased: the low and the high end of each range, the ranges ascending.</summary>
  public static IrModuleConst CasedRanges => _casing.CasedRanges;

  /// <summary>The code points of the property Case_Ignorable, as <see cref="CasedRanges"/> holds Cased.</summary>
  public static IrModuleConst CaseIgnorableRanges => _casing.CaseIgnorableRanges;

  /// <summary>The tables the case helpers of a module read, for <see cref="Constants"/>.</summary>
  private static IEnumerable<IrModuleConst> CaseTables(ISet<string> names) => _casing.Constants(names);

  private static IEnumerable<IrFunction> BuildCasing() => _casing.Functions;

}
