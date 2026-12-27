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
/// The JSDoc <c>@type</c> of a variable of the module (#2674), as <c>stream/morus.js</c> states its tables of words: an integer
/// or an array of integers starts as that place, as a local does (#1416), so a table of int32-sized literals is a table of
/// words that a stated table of tables joins with another. What the interpreter computes and what C# compiles and runs; the
/// expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedGlobalTests {

  private const string Tables = """
    /** @type {uint32[]} */
    const C0 = [0x02010100, 0x0d080503];
    /** @type {uint32[]} */
    const C1 = [0x55183ddb, 0xf12fc26d];
    /** @type {uint32[][]} */
    const ALL = Object.freeze([C0, C1]);
    /** @type {uint8} */
    let count = 0;
    let plain = [1, 2];
    /** @type {string} */
    let label = 'ab';
    /** @type {uint8} */
    let wide = 1, other = 2;
    /** @param {number} i @param {number} j @returns {number} */
    export function f(i, j) { count = (count + 1) & 0xFF; wide += 300; other++; return ALL[i][j] + count + plain.length + label.length - wide + 301 - other + 3; }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("tables.mjs", Tables, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>Happy path and boundaries: a table of int32-sized literals and one with a literal above 2^31, joined.</summary>
  [TestCase(0.0, 0.0, 33620229.0)]
  [TestCase(1.0, 1.0, 4046439026.0)]
  public void StatedTablesOfWords_AreJoined(double i, double j, double node) {
    var module = Imported();
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [i, j])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [i, j])), Is.EqualTo(node));
  }

  /// <summary>Equivalence classes: a stated array, a stated integer, a variable no JSDoc states, a stated string, which the values decide, and one of two declared together, which the statement does not name.</summary>
  [TestCase("C0", "u32[]")]
  [TestCase("count", "u8")]
  [TestCase("plain", "i32[]")]
  [TestCase("label", "str")]
  [TestCase("wide", "f64")]
  public void AVariableOfTheModule_HasTheStatedType(string name, string type)
    => Assert.That(Imported().Globals.Single(global => global.Name == name).Type.ToString(), Is.EqualTo(type));
}
