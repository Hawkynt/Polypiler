using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// A <c>const</c> that names another constant (#2663), as <c>stream/darkcrypt-shannon.js</c> names its diffusion rounds
/// <c>const FOLD = N</c>: a constant of the same value, of a number, a truth value or a string, while a name of a table or of a
/// <c>let</c> stays what it was. What the interpreter computes and what C# compiles and runs; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptConstantAliasTests {

  private const string Aliases = """
    const N = 16;
    const FOLD = N;
    const ROUNDS = FOLD;
    const S = 'ab';
    const T = S;
    const B = true;
    const C = B;
    /** @returns {number} */
    export function f() { let s = 0; for (let i = 0; i < FOLD; i++) s += i; return s + ROUNDS * 1000; }
    /** @returns {number} */
    export function g() { return T.length; }
    /** @returns {number} */
    export function h() { return C ? 1 : 2; }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("aliases.mjs", Aliases, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>Happy path, boundary and equivalence classes: aliases of a number, of an alias, of a string and of a truth value.</summary>
  [TestCase("f", 16120.0)]
  [TestCase("g", 2.0)]
  [TestCase("h", 1.0)]
  public void AnAliasOfAConstant_ReadsItsValue(string function, double node) {
    var module = Imported();
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>Happy path: the alias is a constant of the module, no variable of it.</summary>
  [Test]
  public void AnAliasOfAConstant_IsAConstant() {
    var module = Imported();
    Assert.That(module.Constants.Select(constant => constant.Name), Is.SupersetOf(new[] { "FOLD", "ROUNDS" }));
    Assert.That(module.Globals, Is.Empty);
  }

  /// <summary>Error path: a name of a let is no constant, and stays refused.</summary>
  [TestCase("let L = 3;\nconst M = L;\n/** @returns {number} */\nexport function k() { L = 5; return M; }\n")]
  public void AnAliasOfALet_IsNoConstant(string source)
    => Assert.That(JavaScriptFrontend.Import("aliases.mjs", source, null).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'M' is not supported yet"));

  /// <summary>
  /// A name of a table the module writes is no constant either: it is the array, whose elements the two names share (#3810), so a
  /// write through one is read through the other (node gives 9).
  /// </summary>
  [Test]
  public void AnAliasOfATable_IsTheArray() {
    var result = JavaScriptFrontend.Import("aliases.mjs", "const A = [1, 2, 3];\nconst M = A;\n/** @returns {number} */\nexport function k() { M[0] = 9; return A[0]; }\n", null);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "k", [])), Is.EqualTo(9));
  }
}
