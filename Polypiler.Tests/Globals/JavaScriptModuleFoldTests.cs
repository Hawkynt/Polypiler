using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// Module constants a call of a function of the file computes when the module loads (#2754): <c>const TCB0 = buildTcb(false)</c>
/// builds a table from the tables declared before it. Where the call reads nothing but constants declared before it and changes
/// none, the interpreter computes its value and the variable is a constant of it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptModuleFoldTests {

  private const string Source = """
    const S = [1, 2];
    function b(k) { return S.map(x => x + k); }
    const T = b(3);
    function twice() { return T.map(x => x * 2); }
    const T2 = twice();
    function none() { return S.filter(x => x > 9); }
    const E = none();
    function halves() { return S.map(x => Math.floor(x / 2)); }
    const H = halves();
    export function f(i) { return T[i]; }
    export function g(i) { return T2[i]; }
    export function empty() { return E.length; }
    export function half(i) { return H[i]; }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("folds.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static string[] Errors(string source)
    => [.. JavaScriptFrontend.Import("folds.mjs", source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message)];

  /// <summary>
  /// Happy path, boundaries and equivalence classes in the interpreter and in C#: a table built from an earlier constant, a chain of
  /// two computed tables, an empty one, and one a library function computes the elements of.
  /// </summary>
  [TestCase("f", 0.0, 4.0)]
  [TestCase("f", 1.0, 5.0)]
  [TestCase("g", 0.0, 8.0)]
  [TestCase("g", 1.0, 10.0)]
  [TestCase("empty", 0.0, 0.0)]
  [TestCase("half", 0.0, 0.0)]
  [TestCase("half", 1.0, 1.0)]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes(string function, double argument, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    object[] arguments = module.Functions.Single(candidate => candidate.Name == function).Parameters.Count == 0 ? [] : [argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
  }

  private const string Kinds = """
    const S = [1, 2];
    function listed() { const r = []; for (const x of S) { { r.push(x * 4); } } return r; }
    const LI = listed();
    function rows() { const r = []; for (const x of S) r.push([x, x + 1]); return r; }
    const RO = rows();
    function total() { let t = 0; for (const x of S) t += x / 4; return t; }
    const TO = total();
    function named() { return "s" + S.length; }
    const NA = named();
    function has() { return S.includes(2); }
    const HA = has();
    function big() { return BigInt(S.length) << 60n; }
    const BG = big();
    function word() { return BigInt.asUintN(64, BigInt(S[0]) - 2n); }
    const WO = word();
    export function f(i) { return LI[i] + RO[i][1] * 10; }
    export function g() { return TO; }
    export function h() { return NA; }
    export function k() { return HA; }
    export function m() { return BG; }
    export function w() { return WO; }
    """;

  /// <summary>
  /// Equivalence classes of the values: a list, a list of arrays, a double, a string, a truth value and a 64-bit integer fold; a
  /// BigInt of any magnitude, which has no constant, is computed when the module loads. The interpreter and C# give node's values.
  /// </summary>
  [TestCase("f", 0.0, "24")]
  [TestCase("f", 1.0, "38")]
  [TestCase("g", 0.0, "0.75")]
  [TestCase("h", 0.0, "s2")]
  [TestCase("k", 0.0, "True")]
  [TestCase("m", 0.0, "2305843009213693952")]
  [TestCase("w", 0.0, "18446744073709551615")]
  public void FoldedValuesOfEveryKind_AreNodes(string function, double argument, string expected) {
    var module = Imported(Kinds);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    object[] arguments = module.Functions.Single(candidate => candidate.Name == function).Parameters.Count == 0 ? [] : [argument];
    Assert.That(Convert.ToString(IrInterpreter.Call(module, function, arguments), CultureInfo.InvariantCulture), Is.EqualTo(expected));
    Assert.That(Convert.ToString(compiled.Method(function).Invoke(null, arguments), CultureInfo.InvariantCulture), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: every value but the BigInt of any magnitude is a constant.</summary>
  [TestCase("LI", true)]
  [TestCase("RO", true)]
  [TestCase("TO", true)]
  [TestCase("NA", true)]
  [TestCase("HA", true)]
  [TestCase("WO", true)]
  [TestCase("BG", false)]
  public void AFoldedValue_IsStatic(string name, bool folded)
    => Assert.That(Imported(Kinds).Globals.Single(global => global.Name == name).Initializer is { } initializer && !IrTree.Nodes(initializer).Any(node => node is IrCall), Is.EqualTo(folded));

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void PythonPerlAndRust_WriteTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(module, RustProfile.Default), Is.Empty);
  }

  /// <summary>Equivalence class: the computed tables are constants, which the module's initializer does not assign.</summary>
  [TestCase("T")]
  [TestCase("T2")]
  [TestCase("E")]
  public void TheComputedTable_IsAConstant(string name)
    => Assert.That(Imported().Globals.Single(global => global.Name == name).Initializer, Is.InstanceOf<IrIntrinsic>().With.Property(nameof(IrIntrinsic.Op)).EqualTo(IrIntrinsicOp.ArrayOf));

  /// <summary>
  /// Error paths: a call that reads a constant declared after it (a ReferenceError in JavaScript), one that writes a variable of the
  /// module, and one that returns a table of the module, which the constant would copy, do not fold and stay refused by name.
  /// </summary>
  [TestCase("const S = [1, 2];\nfunction late() { return Z.map(x => x); }\nconst Y = late();\nconst Z = [1];\nexport function f() { return Y.length; }", "late")]
  [TestCase("const S = [1, 2];\nlet count = 0;\nfunction bump() { count++; return S.map(x => x + count); }\nconst B = bump();\nexport function f() { return B[0] + count; }", "bump")]
  [TestCase("const S = [1, 2];\nfunction same() { return S; }\nconst A = same();\nexport function f() { A[0] = 9; return S[0]; }", "same")]
  public void ACallThatDoesNotFold_StaysRefusedByName(string source, string function)
    => Assert.That(Errors(source), Has.Some.Contains($"an initializer that calls {function}, which reads or writes a variable of the module"));

  /// <summary>Boundary: a call that does not end within the budget of steps does not fold; the module makes the call when it loads, as JavaScript does.</summary>
  [Test, Category("Slow")]
  public void ACallPastTheBudget_IsComputedWhenTheModuleLoads() {
    var module = Imported("const S = [1, 2];\nfunction spin() { let n = 0; while (S.length > 0) n++; return [n]; }\nconst L = spin();\nexport function f() { return L[0]; }");
    Assert.That(module.Globals.Single(global => global.Name == "L").Initializer, Is.InstanceOf<IrCall>());
  }

}
