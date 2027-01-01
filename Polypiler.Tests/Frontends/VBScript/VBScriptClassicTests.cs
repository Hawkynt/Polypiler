using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// VBScript's values through the shared framework (#1592): every program is lowered as the classic
/// Visual Basic module it is, every value a <c>Variant</c> with VBA's operations that the framework
/// types or leaves dynamic, no value given a type nobody proved. Every program computes in the
/// interpreter what cscript computes of it.
/// </summary>
[TestFixture]
public sealed class VBScriptClassicTests {

  private static IrModule Import(string source, string? contracts = null) {
    var result = VBScriptFrontend.Import("Classic.vbs", source, contracts is null ? null : new VBScriptImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static bool IsClassic(IrModule module) => module.Functions.Any(function => function.Name.StartsWith("PlyVar", System.StringComparison.Ordinal) || function.Parameters.Concat(function.Locals).Any(local => local.Type.IsVariant));

  private static object? Unboxed(object? value) => value is IrVariant variant ? variant.Value : value;

  private static object Boxed(IrType type, object argument) => !type.IsVariant ? argument : argument switch {
    int value => new IrVariant(IrVariantTag.I32, value),
    double value => new IrVariant(IrVariantTag.F64, value),
    bool value => new IrVariant(IrVariantTag.Bool, value),
    _ => new IrVariant(IrVariantTag.String, (string)argument)
  };

  private static object? Call(IrModule module, string function, object[] arguments) {
    var parameters = module.Functions.Single(candidate => candidate.Name == function).Parameters;
    return Unboxed(IrInterpreter.Call(module, function, [.. arguments.Select((argument, index) => Boxed(parameters[index].Type, argument))]));
  }

  private static IEnumerable<TestCaseData> Programs() {
    yield return new TestCaseData("Function F(n)\n  Dim i, s\n  s = 0\n  For i = 1 To 10 Step 2\n    s = s + i\n  Next\n  F = s\nEnd Function\n", "F", new object[] { 0 }).SetName("{m}(For)").Returns(25);
    yield return new TestCaseData("Function F(n)\n  Dim i\n  i = 0\n  Do While i < 5\n    i = i + 1\n    If i = 3 Then Exit Do\n  Loop\n  Do\n    i = i + 10\n  Loop Until i > 30\n  F = i\nEnd Function\n", "F", new object[] { 0 }).SetName("{m}(Do)").Returns(33);
    yield return new TestCaseData("Function F(c)\n  Select Case c\n    Case 1, 2\n      F = \"low\"\n    Case 3\n      F = \"three\"\n    Case Else\n      F = \"other\"\n  End Select\nEnd Function\n", "F", new object[] { 2 }).SetName("{m}(Select)").Returns("low");
    yield return new TestCaseData("Function F(c)\n  If c > 1 Then\n    F = 1\n  ElseIf c < 0 Then\n    F = -1\n  Else\n    F = 0\n  End If\nEnd Function\n", "F", new object[] { -4 }).SetName("{m}(If)").Returns(-1);
    yield return new TestCaseData("Const K = 4\nConst M = -1.5\nDim g\nFunction F(n)\n  Dim a(3)\n  Const L = \"x\"\n  a(0) = K\n  g = 2\n  F = a(0) * g & L & M & True\nEnd Function\n", "F", new object[] { 0 }).SetName("{m}(ConstantsArraysGlobals)").Returns("8x-1.5True");
    yield return new TestCaseData("Sub Show(x)\n  Dim y\n  y = x\nEnd Sub\nFunction Twice(ByVal v)\n  Twice = v * 2\nEnd Function\nFunction F(n)\n  Call Show(n)\n  F = Twice(n) - Twice(1) + (7 \\ 2) - (7 Mod 3) + 2 ^ 2 / 4 + (5 And 3) + (5 Or 2) + (5 Xor 1) + (Not 0) + (-n)\n  If n <> 1 And n <= 9 Or n >= 100 Then Exit Function\n  F = 0\nEnd Function\n", "F", new object[] { 3 }).SetName("{m}(CallsAndOperators)").Returns(15.0);
    yield return new TestCaseData("Function F(n)\n  Dim a(2), x, s\n  a(0) = 1\n  a(1) = n\n  a(2) = 3\n  s = 0\n  For Each x In a\n    s = s + x\n    If s > 100 Then Exit For\n  Next\n  F = s\nEnd Function\n", "F", new object[] { 5 }).SetName("{m}(ForEach)").Returns(9);
  }

  [TestCaseSource(nameof(Programs))]
  public object? AProgramOfProcedures_IsClassic_AndComputesAsCScriptDoes(string source, string function, object[] arguments) {
    var module = Import(source);
    Assert.That(IsClassic(module), Is.True, "lowered as the classic module");
    return Convert(Call(module, function, arguments));
  }

  /// <summary>A number as the test compares it: an integer of any width as an <see cref="int"/>.</summary>
  private static object? Convert(object? value) => value is short or byte or long ? System.Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) : value;

  [TestCase("Function F(n)\n  On Error Resume Next\n  F = 1 \\ n\n  F = F & \"|\" & Err.Number & \"|\" & Err.Description\n  Err.Clear\n  F = F & Err.Number & Err.Description\n  On Error GoTo 0\nEnd Function\n", "|11|Division by zero0")]
  [TestCase("Function F(n)\n  On Error Resume Next\n  Err.Raise 513, \"Test\", \"boom\"\n  F = CStr(Err.Number) & \":\" & Err.Description\nEnd Function\n", "513:boom")]
  [TestCase("Function F(n)\n  Dim s, i\n  s = Join(Split(Replace(UCase(Trim(\"  a,b \")), \"B\", \"c\"), \",\"), \";\")\n  i = InStr(1, s, \"C\", 1) + Round(2.5) + Round(1.25, 1)\n  F = s & LCase(LTrim(\" X\")) & RTrim(\"y \") & i\nEnd Function\n", "A;cxy6.2")]
  public void ErrorsAndStrings_AreClassic_AndComputeAsVBScriptDoes(string source, string expected) {
    var module = Import(source);
    Assert.That(IsClassic(module), Is.True, "lowered as the classic module");
    Assert.That(Call(module, "F", [0]), Is.EqualTo(expected));
  }

  [Test]
  public void AMixedValue_KeepsBothKinds() {
    const string source = "Function F(c)\n  If c Then\n    F = 1\n  Else\n    F = \"a\"\n  End If\nEnd Function\n";
    var module = Import(source);
    Assert.That(module.Functions.Single(function => function.Name == "F").ReturnType, Is.EqualTo(IrType.Variant), "no type nobody proved");
    Assert.That((Call(module, "F", [true]), Call(module, "F", [false])), Is.EqualTo(((object)(short)1, (object)"a")));
    Assert.That(CSharpEmitter.Check(CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate), CSharpProfile.Default), Is.Empty);
  }

  [Test]
  public void ATypedFunction_StaysTyped() {
    const string source = "Private Function Sq(x)\n  Sq = CLng(x) * CLng(x)\nEnd Function\nFunction F()\n  F = Sq(CLng(3)) + Sq(CLng(4))\nEnd Function\n";
    var module = Import(source);
    var sq = module.Functions.Single(function => function.Name.StartsWith("Sq", System.StringComparison.Ordinal));
    Assert.That(sq.Parameters.Single().Type, Is.EqualTo(IrType.I32), "the clone its calls make has a Long parameter");
    Assert.That(Call(module, "F", []), Is.EqualTo(25));
  }

  [Test]
  public void AContract_TypesAParameterAndAResult() {
    const string source = "'@param n: i32\n'@return: i32\nFunction F(n)\n  F = n + 1\nEnd Function\n";
    var module = Import(source);
    var f = module.Functions.Single(function => function.Name == "F");
    Assert.That((f.Parameters.Single().Type, f.ReturnType), Is.EqualTo((IrType.I32, IrType.I32)));
    Assert.That(Call(module, "F", [4]), Is.EqualTo(5));
    Assert.That(Import("Function F(n)\n  F = n\nEnd Function\n", "F.n: f64").Functions.Single().Parameters.Single().Type, Is.EqualTo(IrType.F64));
  }

  /// <summary>Programs the classic lowering once refused and VBScript's own lowering took (#1592): each, and what <c>F</c> returns in cscript.</summary>
  private static IEnumerable<TestCaseData> Others() {
    yield return new TestCaseData("Class C\n  Public V\nEnd Class\nFunction F()\n  F = 1\nEnd Function\n").SetName("{m}(Class)").Returns(1);
    yield return new TestCaseData("Function F()\n  Dim o\n  Set o = Nothing\n  F = TypeName(o)\nEnd Function\n").SetName("{m}(Set)").Returns("Nothing");
    yield return new TestCaseData("Function F()\n  Dim x, s\n  s = 0\n  For Each x In Array(1, 2)\n    s = s + x\n  Next\n  F = s\nEnd Function\n").SetName("{m}(ForEachOverAnExpression)").Returns(3);
    yield return new TestCaseData("Function F()\n  Dim a(2), x, s\n  a(0) = 1 : a(1) = 2 : a(2) = 3\n  For Each x In a\n    a(2) = 9\n    s = s & x\n  Next\n  F = s\nEnd Function\n").SetName("{m}(ForEachThatAssignsAnElement)").Returns("129");
    yield return new TestCaseData("Function F()\n  Dim a, x, s\n  a = Array(1, 2, 3)\n  For Each x In a\n    a = Array(7)\n    s = s & x\n  Next\n  F = s\nEnd Function\n").SetName("{m}(ForEachThatReplacesItsArray)").Returns("123");
    yield return new TestCaseData("Function F()\n  Dim a(), x, s\n  ReDim a(1)\n  For Each x In a\n    If x Then\n    ElseIf s = \"\" Then\n      ReDim a(2)\n    End If\n    s = s & \"x\"\n  Next\n  F = s\nEnd Function\n").SetName("{m}(ForEachThatResizesItsArray)").Returns("xx");
    yield return new TestCaseData("Sub G()\nEnd Sub\nFunction F()\n  Dim a(1), x, i\n  For Each x In a\n    Call G()\n    i = i + 1\n  Next\n  F = i\nEnd Function\n").SetName("{m}(ForEachThatCallsAProcedure)").Returns(2);
    yield return new TestCaseData("Function F()\n  Dim a, x\n  a = Array(1, 2, 3)\n  For Each x In a\n    x = 0\n  Next\n  F = Join(a, \",\")\nEnd Function\n").SetName("{m}(ForEachThatAssignsItsItem)").Returns("1,2,3");
    yield return new TestCaseData("Function F()\n  Dim a()\n  ReDim a(2)\n  ReDim Preserve a(4)\n  F = UBound(a)\nEnd Function\n").SetName("{m}(ReDim)").Returns(4);
  }

  [TestCaseSource(nameof(Others))]
  public object? AProgramVBScriptsOwnLoweringTook_ComputesAsCScriptDoes(string source) {
    var module = Import(source);
    var f = module.Functions.Single(function => function.Name == "F");
    return Convert(Call(module, "F", [.. f.Parameters.Select(_ => (object)0)]));
  }

  /// <summary>The statements outside every procedure are the script's body, <c>Main</c>, which runs them in order.</summary>
  [Test]
  public void TopLevelCode_IsTheSubMain() {
    var module = Import("Function F()\n  F = 1\nEnd Function\nFunction G()\n  G = t\nEnd Function\nDim t\nt = F() + 1\nt = t * 3\n");
    Assert.That(module.Functions.Select(function => function.Name), Does.Contain("Main"));
    var instance = IrInterpreter.Instantiate(module);
    instance.Call("Main");
    Assert.That(Convert(Unboxed(instance.Call("G"))), Is.EqualTo(6));
  }

  /// <summary>A program of its own <c>Main</c> has the body as <c>_TopLevel</c>.</summary>
  [Test]
  public void TopLevelCode_BesideAMain_IsTheSubTopLevel() {
    var module = Import("Sub Main()\nEnd Sub\nDim t\nt = 1\n");
    Assert.That(module.Functions.Select(function => function.Name), Is.SupersetOf(new[] { "Main", "_TopLevel" }));
  }

  /// <summary>A program of constants alone is the table of the module's constants.</summary>
  [Test]
  public void AProgramOfConstants_IsTheTableOfTheModulesConstants() {
    var module = Import("Const A = 1\nConst B = \"b\"\nConst C = 1.5\nConst D = True\n");
    Assert.That(module.Constants.Select(constant => constant.Name), Is.EqualTo(new[] { "A", "B", "C", "D" }));
    Assert.That(module.Constants[1].Strings, Is.EqualTo(new[] { "b" }));
    Assert.That(Import("Const A = 1\nFunction F()\n  F = A\nEnd Function\n").Constants, Is.Empty, "the constants of a program of procedures are their values");
  }

  /// <summary>A contract of a type no classic type is, an array or a sequence, is a diagnostic.</summary>
  [TestCase("F.n: i32[]")]
  [TestCase("F.n: u16")]
  public void AContractWithoutAClassicType_IsADiagnostic(string contracts) {
    var result = VBScriptFrontend.Import("Classic.vbs", "Function F(n)\n  F = n\nEnd Function\n", new VBScriptImportOptions { Contracts = contracts });
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { VBScriptFrontend.UnsupportedConstructCode }));
  }

  /// <summary>A loop that counts or iterates with an array is an error of the lowering, as cscript's is one at run time.</summary>
  [TestCase("Function F()\n  Dim a(1), x, i\n  For Each x In a\n    For a = 1 To 2\n    Next\n  Next\n  F = 1\nEnd Function\n")]
  public void ALoopThatCountsWithAnArray_IsADiagnostic(string source) {
    var result = VBScriptFrontend.Import("Classic.vbs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics, Is.Not.Empty);
  }

  [Test]
  public void AComputedConstant_IsASyntaxErrorAsInCScript() {
    var result = VBScriptFrontend.Import("Classic.vbs", "Const A = 2 + 3\nFunction F()\n  F = A\nEnd Function\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { VBScriptFrontend.SyntaxErrorCode }));
  }

}
