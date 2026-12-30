using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>Erase</c> as cscript runs it (#1775): a fixed array keeps its bounds and gets <c>Empty</c> elements
/// back; a dynamic array is released, so its bounds and elements are runtime error 9 until a
/// <c>ReDim</c> or an assignment gives it elements again; a <c>Variant</c> that holds no array is error
/// 13. The interpreter runs the translation; cscript, where it runs, is the oracle.
/// </summary>
[TestFixture]
public sealed class VBScriptEraseTests {

  /// <summary>Programs that erase an array, and what cscript returns for them.</summary>
  private static readonly object[] _erased = [
    new object[] { "Function F()\n  Dim a(2)\n  a(0) = 5\n  Erase a\n  F = \"[\" & a(0) & \"]\" & UBound(a) & IsEmpty(a(0))\nEnd Function\n", "[]2True" },
    new object[] { "Dim g(2)\nFunction F()\n  g(1) = 3\n  Erase g\n  F = UBound(g) & IsEmpty(g(1))\nEnd Function\n", "2True" },
    new object[] { "Function F()\n  Dim b(), n\n  ReDim b(2)\n  Erase b\n  On Error Resume Next\n  n = UBound(b)\n  F = Err.Number\nEnd Function\n", "9" },
    new object[] { "Function F()\n  Dim b(), n\n  ReDim b(2)\n  Erase b\n  On Error Resume Next\n  n = LBound(b)\n  F = Err.Number\nEnd Function\n", "9" },
    new object[] { "Function F()\n  Dim b(), n\n  ReDim b(2)\n  b(0) = 4\n  Erase b\n  On Error Resume Next\n  n = b(0)\n  F = Err.Number\nEnd Function\n", "9" },
    new object[] { "Function F()\n  Dim b()\n  ReDim b(2)\n  Erase b\n  On Error Resume Next\n  b(0) = 1\n  F = Err.Number\nEnd Function\n", "9" },
    new object[] { "Function F()\n  Dim b()\n  ReDim b(2)\n  Erase b\n  ReDim b(1)\n  F = UBound(b)\nEnd Function\n", "1" },
    new object[] { "Function F()\n  Dim b()\n  ReDim b(2)\n  b(1) = 7\n  Erase b\n  ReDim Preserve b(1)\n  F = UBound(b) & IsEmpty(b(1))\nEnd Function\n", "1True" },
    new object[] { "Function F()\n  Dim y, n\n  ReDim y(2)\n  Erase y\n  F = IsArray(y) & VarType(y)\n  On Error Resume Next\n  n = UBound(y)\n  F = F & \"|\" & Err.Number\nEnd Function\n", "True8204|9" },
    new object[] { "Function F()\n  Dim y\n  ReDim y(2)\n  Erase y\n  ReDim y(0)\n  y(0) = 3\n  F = UBound(y) & y(0)\nEnd Function\n", "03" },
    new object[] { "Function F()\n  Dim x\n  x = 1\n  On Error Resume Next\n  Erase x\n  F = Err.Number & \"|\" & x\nEnd Function\n", "13|1" },
    new object[] { "Function F()\n  Dim e\n  On Error Resume Next\n  Erase e\n  F = Err.Number\nEnd Function\n", "13" },
    new object[] { "Function F()\n  Dim b(), n\n  ReDim b(1)\n  n = UBound(b)\n  Erase b\n  On Error Resume Next\n  n = n & UBound(b)\n  F = n & \"|\" & Err.Number\nEnd Function\n", "1|9" },
    new object[] { "Function F()\n  Dim y\n  ReDim y(1)\n  Erase y\n  y = Array(1, 2, 3)\n  F = UBound(y)\nEnd Function\n", "2" },
    new object[] { "Function F()\n  Dim y\n  ReDim y(1)\n  Erase y\n  Set y = Nothing\n  F = \"\" & IsObject(y)\nEnd Function\n", "True" }
  ];

  [TestCaseSource(nameof(_erased))]
  public void AnErase_IsWhatCScriptMakesOfIt(string source, string cscript)
    => Assert.That(Text(Call(Imported(source), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_erased))]
  [Category("EndToEnd")]
  public void AnErase_IsWhatCScriptPrints(string source, string cscript) {
    var (exit, output) = CScript(source + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  [Test]
  public void TheGrammar_ReadsOneName() {
    var module = Imported("Function F()\n  Dim a(1) : a(1) = 2 : Erase a : F = IsEmpty(a(1))\nEnd Function\n");
    Assert.That(Call(module, "F"), Is.EqualTo(true));
  }

  /// <summary>What the frontend refuses: more than one array, which cscript stops at with error 450, and a released array of the module.</summary>
  [TestCase("Function F()\n  Dim a(1), b(1)\n  Erase a, b\nEnd Function\n", "Erase of more than one array")]
  [TestCase("Dim y()\nFunction F()\n  ReDim y(2)\n  Erase y\nEnd Function\n", "Erase of the module-level dynamic array 'y'")]
  public void AnEraseOutsideTheSubset_IsRefused(string source, string construct) {
    var result = VBScriptFrontend.Import("t.vbs", source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(construct));
  }

  [Test]
  [Category("EndToEnd")]
  public void EraseOfTwoArrays_IsCScriptsRuntimeError450() {
    var (_, output) = CScript("Dim a(1), b(1)\nErase a, b\n");
    Assert.That(output, Does.Match(@"\(2, \d+\) Microsoft VBScript runtime error: Wrong number of arguments or invalid property assignment"));
  }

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

  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-erase");

}
