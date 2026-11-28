using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VBScript.Lowering;
using Polypiler.Core.Frontends.VBScript.Parsing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// VBScript's values through the shared framework (#1592): a program of procedures is lowered as the
/// classic Visual Basic module it is, every value a <c>Variant</c> with VBA's operations that the
/// framework types or leaves dynamic, no value given a type nobody proved; a program the classic
/// lowering does not take keeps VBScript's own lowering. Every program computes in the interpreter
/// what VBScript's own lowering computed of it.
/// </summary>
[TestFixture]
public sealed class VBScriptClassicTests {

  private static IrModule Import(string source, string? contracts = null) {
    var result = VBScriptFrontend.Import("Classic.vbs", source, contracts is null ? null : new VBScriptImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>The module VBScript's own lowering makes of a program, which the classic route is compared against.</summary>
  private static IrModule Legacy(string source, string? contracts = null) {
    var diagnostics = new List<Diagnostic>();
    var program = VBScriptParser.Parse("Classic.vbs", VBScriptLexer.Tokenize("Classic.vbs", source, diagnostics), diagnostics);
    var module = VBScriptLowerer.Lower("Classic.vbs", program, new VBScriptImportOptions { Contracts = contracts }, diagnostics);
    Assert.That(diagnostics, Is.Empty, string.Join("\n", diagnostics));
    return module!;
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
    yield return new TestCaseData("Function F(n)\n  Dim i, s\n  s = 0\n  For i = 1 To 10 Step 2\n    s = s + i\n  Next\n  F = s\nEnd Function\n", "F", new object[] { 0 }).SetName("{m}(For)");
    yield return new TestCaseData("Function F(n)\n  Dim i\n  i = 0\n  Do While i < 5\n    i = i + 1\n    If i = 3 Then Exit Do\n  Loop\n  Do\n    i = i + 10\n  Loop Until i > 30\n  F = i\nEnd Function\n", "F", new object[] { 0 }).SetName("{m}(Do)");
    yield return new TestCaseData("Function F(c)\n  Select Case c\n    Case 1, 2\n      F = \"low\"\n    Case 3\n      F = \"three\"\n    Case Else\n      F = \"other\"\n  End Select\nEnd Function\n", "F", new object[] { 2 }).SetName("{m}(Select)");
    yield return new TestCaseData("Function F(c)\n  If c > 1 Then\n    F = 1\n  ElseIf c < 0 Then\n    F = -1\n  Else\n    F = 0\n  End If\nEnd Function\n", "F", new object[] { -4 }).SetName("{m}(If)");
    yield return new TestCaseData("Const K = 4\nConst M = -1.5\nDim g\nFunction F(n)\n  Dim a(3)\n  Const L = \"x\"\n  a(0) = K\n  g = 2\n  F = a(0) * g & L & M & True\nEnd Function\n", "F", new object[] { 0 }).SetName("{m}(ConstantsArraysGlobals)");
    yield return new TestCaseData("Sub Show(x)\n  Dim y\n  y = x\nEnd Sub\nFunction Twice(ByVal v)\n  Twice = v * 2\nEnd Function\nFunction F(n)\n  Call Show(n)\n  F = Twice(n) - Twice(1) + (7 \\ 2) - (7 Mod 3) + 2 ^ 2 / 4 + (5 And 3) + (5 Or 2) + (5 Xor 1) + (Not 0) + (-n)\n  If n <> 1 And n <= 9 Or n >= 100 Then Exit Function\n  F = 0\nEnd Function\n", "F", new object[] { 3 }).SetName("{m}(CallsAndOperators)");
  }

  [TestCaseSource(nameof(Programs))]
  public void AProgramOfProcedures_IsClassic_AndComputesAsVBScriptsOwnLowering(string source, string function, object[] arguments) {
    var module = Import(source);
    Assert.That(IsClassic(module), Is.True, "lowered as the classic module");
    Assert.That(Call(module, function, arguments), Is.EqualTo(Call(Legacy(source), function, arguments)));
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

  private static IEnumerable<TestCaseData> Others() {
    yield return new TestCaseData("Class C\n  Public V\nEnd Class\nFunction F()\n  F = 1\nEnd Function\n").SetName("{m}(Class)");
    yield return new TestCaseData("Function F()\n  Dim o\n  Set o = Nothing\n  F = 1\nEnd Function\n").SetName("{m}(Set)");
    yield return new TestCaseData("Function F()\n  Dim a, x, s\n  a = Array(1, 2)\n  s = 0\n  For Each x In a\n    s = s + x\n  Next\n  F = s\nEnd Function\n").SetName("{m}(ForEach)");
    yield return new TestCaseData("Function F()\n  On Error Resume Next\n  F = 1\nEnd Function\n").SetName("{m}(OnError)");
    yield return new TestCaseData("Function F()\n  F = 1\nEnd Function\nDim t\nt = F()\n").SetName("{m}(TopLevelCode)");
    yield return new TestCaseData("Const A = 1\nConst B = A\n").SetName("{m}(NoProcedure)");
    yield return new TestCaseData("Sub Bump(ByRef x)\n  x = x + 1\nEnd Sub\nFunction F(n)\n  Call Bump(n)\n  F = n\nEnd Function\n").SetName("{m}(AssignedByRef)");
    yield return new TestCaseData("Function F()\n  Dim a()\n  ReDim a(2)\n  ReDim Preserve a(4)\n  F = UBound(a)\nEnd Function\n").SetName("{m}(ReDim)");
    yield return new TestCaseData("Function F(n)\n  F = n\nEnd Function\n").SetName("{m}(ArrayContract)");
  }

  [Test]
  public void AComputedConstant_IsRefusedAsBefore() {
    var result = VBScriptFrontend.Import("Classic.vbs", "Const A = 2 + 3\nFunction F()\n  F = A\nEnd Function\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { VBScriptFrontend.UnsupportedConstructCode }));
  }

  [TestCaseSource(nameof(Others))]
  public void AProgramTheClassicLoweringDoesNotTake_KeepsVBScriptsOwn(string source) {
    var contracts = source == "Function F(n)\n  F = n\nEnd Function\n" ? "F.n: i32[]" : null;
    var module = Import(source, contracts);
    Assert.That(IsClassic(module), Is.False);
  }

}
