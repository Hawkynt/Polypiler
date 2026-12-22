using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Shapes of the Cipher corpus that stopped with an internal compiler error or ill-typed IR (#2413): each
/// translates now, or is refused by name. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptInternalErrorTests {

  private static ImportResult Imported(string source) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

  private static object[] Argument(ImportResult imported, string function, int value)
    => [imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.I32 ? value : (double)value];

  /// <summary>Happy path and boundaries: an Array that grows by push joined, empty, with one and with several strings, with and without a separator.</summary>
  [TestCase(0, "|")]
  [TestCase(1, "A|A")]
  [TestCase(3, "A-B-C|A,B,C")]
  public void JoinOfAList_IsTheJoinedText(int argument, string expected) {
    var imported = Imported("export function f(n) { const parts = []; for (let i = 0; i < n; i++) parts.push(String.fromCharCode(65 + i)); return parts.join('-') + '|' + parts.join(); }");
    var given = Argument(imported, "f", argument);
    Assert.That(IrInterpreter.Call(imported.Module!, "f", given), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method("f").Invoke(null, given), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: Math.floor and Math.min of constants in the initializer of a variable of the module a function reads.</summary>
  [TestCase(1, 278.0)]
  [TestCase(-300, -23.0)]
  public void NumericOperationInAGlobalInitializer_IsStatic(int argument, double expected) {
    var imported = Imported("const C = 0x169;\nconst H = Math.floor(C / 2);\nconst W = Math.min(C, 7) + Math.floor(C / 4);\nexport function g(n) { return H + W + n; }");
    var given = Argument(imported, "g", argument);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "g", given)), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("g").Invoke(null, given)), Is.EqualTo(expected));
  }

  private const string Circled = """
    /** @param {uint8[]} row @returns {uint8[]} */
    function circ(row) { return [row[0], row[1]]; }
    const ROW = [1, 2, 300];
    const A = circ(ROW);
    const AT = circ(A);
    export function f(n) { return AT[0] + A[1] + n; }
    """;

  /// <summary>
  /// Error path: an initializer that reads a variable of the module whose own initializer is refused - a contract
  /// (<c>--jsdoc-contracts</c>) the literal does not keep - is refused by name, not a crash.
  /// </summary>
  [Test]
  public void ReadOfARefusedGlobal_IsRefusedByName() {
    var imported = JavaScriptFrontend.Import("refused.mjs", Circled, contracts: true);
    var messages = imported.Diagnostics.Select(diagnostic => diagnostic.Message).ToList();
    Assert.That(messages, Has.Some.Contains("'the variable A of the module, whose initializer is refused' is not supported yet"));
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Code), Has.None.EqualTo("PLY0001"));
  }

  /// <summary>Happy path of #2569: where the stated <c>uint8[]</c> is a hint, the same initializers import and compute node's 3 + n.</summary>
  [Test]
  public void ReadOfAHintedGlobal_Imports() {
    var imported = JavaScriptFrontend.Import("refused.mjs", Circled);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [4.0])), Is.EqualTo(7.0));
  }

}
