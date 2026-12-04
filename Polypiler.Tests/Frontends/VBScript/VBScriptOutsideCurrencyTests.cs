using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A <c>Currency</c> that reaches a procedure from outside it (#1809): an element of an array, a
/// module variable, a result. In a module that can make one, what comes from outside may hold one, so
/// its operations take the helpers that know <c>Currency</c>; a module that makes none carries none of
/// them. The interpreter runs the translation; cscript, where it runs, is the oracle.
/// </summary>
[TestFixture]
public sealed class VBScriptOutsideCurrencyTests {

  /// <summary>Programs that pass a <c>Currency</c> from outside a procedure, and what cscript returns for them.</summary>
  private static readonly object[] _passed = [
    new object[] { "Function F()\n  For Each x In Array(CCur(2.5))\n    F = F & (x * 2) & TypeName(x * 2)\n  Next\nEnd Function\n", "5Currency" },
    new object[] { "Function F()\n  For Each x In Array(CCur(2.5), 3)\n    F = F & CStr(x) & (x < 3) & (x + 1) & \"|\"\n  Next\nEnd Function\n", "2.5True3.5|3False4|" },
    new object[] { "Dim g\nFunction F()\n  g = CCur(1.25)\n  F = H() & TypeName(H())\nEnd Function\nFunction H()\n  H = g + g\nEnd Function\n", "2.5Currency" },
    new object[] { "Function F()\n  Dim a\n  a = Array(CCur(-7.5), 2)\n  F = (a(0) - a(1)) & \"|\" & (a(0) / a(1)) & \"|\" & -a(0)\nEnd Function\n", "-9.5|-3.75|7.5" }
  ];

  [TestCaseSource(nameof(_passed))]
  public void ACurrencyFromOutside_IsWhatCScriptMakesOfIt(string source, string cscript)
    => Assert.That(Text(Call(Imported(source), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_passed))]
  [Category("EndToEnd")]
  public void ACurrencyFromOutside_IsWhatCScriptPrints(string source, string cscript) {
    var (exit, output) = CScript(source + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>Whether the module carries the helpers that know <c>Currency</c>: only where it can make one.</summary>
  [TestCase("Function F()\n  For Each x In Array(2.5, 1)\n    F = F & (x * 2)\n  Next\nEnd Function\n", false)]
  [TestCase("Function F()\n  For Each x In Array(CCur(2.5), 1)\n    F = F & (x * 2)\n  Next\nEnd Function\n", true)]
  public void TheCurrencyHelpers_AreCarriedOnlyWhereTheModuleMakesACurrency(string source, bool carried)
    => Assert.That(Imported(source).Functions.Any(function => function.Name == "PlyVarArithC"), Is.EqualTo(carried));

  private static IrModule Imported(string source) {
    var result = VBScriptFrontend.Import("t.vbs", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  private static object? Call(IrModule module, string function) {
    var result = IrInterpreter.Call(module, function, []);
    return result is IrVariant variant ? variant.Value : result;
  }

  private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-currency");

}
