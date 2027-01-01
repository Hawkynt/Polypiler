using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Tables of tuples read at constant positions (#2847), as <c>asymmetric/faest.js</c> lists <c>[name, offset]</c> pairs: each row is
/// an object of a class made for the table, each position a field. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptTupleTableTests {

  private const string Source = """
    /** @param {int32} k @returns {string} */
    export function tuples(k) {
      const fields = [
        ['the first', k + 17],
        ['the second', k * 2],
        [`the third`, 3]
      ];
      let s = '';
      for (const f of fields) s += f[0] + '=' + (f[1] + 1) + ';';
      return s + fields.length + ':' + fields[1][1] + fields[2][0];
    }
    /** @param {int32} k @returns {string} */
    export function one(k) {
      const rows = [[`row ${k}`, k]];
      return rows[0][0] + '/' + rows[0][1] + '/' + rows.length;
    }
    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertResult(string function, int argument, string expected) {
    // The parameter is the Number the reads of the rows compute with.
    var given = Module.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.F64 ? (object)(double)argument : argument;
    Assert.That(IrInterpreter.Call(Module, function, [given]), Is.EqualTo(expected), "interpreted");
    Assert.That(_compiled.Value.Method(function).Invoke(null, [given]), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path and equivalence classes: rows read through for…of, at table[i][k] and the length, a template as the string.</summary>
  [TestCase(0, "the first=18;the second=1;the third=4;3:0the third")]
  [TestCase(5, "the first=23;the second=11;the third=4;3:10the third")]
  [TestCase(-3, "the first=15;the second=-5;the third=4;3:-6the third")]
  public void ATableOfTuples_ReadsAsNodeDoes(int k, string node) {
    AssertResult("tuples", k, node);
    Assert.That(Module.Types.OfType<IrClassType>().Select(type => type.Name), Does.Contain("FieldsRow"));
  }

  /// <summary>Boundary: a table of one row, read at its last position.</summary>
  [TestCase(4, "row 4/4/1")]
  [TestCase(-1, "row -1/-1/1")]
  public void ATableOfOneRow_ReadsAsNodeDoes(int k, string node) => AssertResult("one", k, node);

  /// <summary>
  /// Boundary and equivalence classes: a position that is no constant, one at the length, a store into a row and a table that is no const
  /// stay Arrays, whose rows of elements of two kinds hold variants (#4185), and read what node reads for k of 0, 1 and 2.
  /// </summary>
  [TestCase("const t = [['a', k]]; return t[0][k];", "a|1|undefined")]
  [TestCase("const t = [['a', k]]; return t[0][2];", "undefined|undefined|undefined")]
  [TestCase("const t = [['a', k]]; t[0][1] = 2; return t[0][0];", "a|a|a")]
  [TestCase("let t = [['a', k]]; return t[0][0];", "a|a|a")]
  [TestCase("const t = [['a', k]]; for (const r of t) { r[1] = 3; } return t[0][0];", "a|a|a")]
  public void ATableReadOtherwise_StaysAnArray(string body, string node) {
    var result = JavaScriptFrontend.Import("e.mjs", $"/** @param {{int32}} k @returns {{string}} */ export function e(k) {{ {body} }}");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Types.OfType<IrClassType>().Select(type => type.Name), Does.Not.Contain("TRow"));
    Assert.That(string.Join("|", new[] { 0, 1, 2 }.Select(k => Shown(IrInterpreter.Call(result.Module!, "e", [k])))), Is.EqualTo(node));
  }

  /// <summary>A value as String shows it, a variant by what it holds.</summary>
  private static string Shown(object? value) => value switch {
    IrVariant { Tag: IrVariantTag.Undefined } or null => "undefined",
    IrVariant held => Convert.ToString(held.Value, CultureInfo.InvariantCulture)!,
    _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
  };

  /// <summary>Error path: a row handed on to String is an Array of elements of two kinds, refused as before.</summary>
  [Test]
  public void ATableRowHandedOn_IsRefused() {
    var result = JavaScriptFrontend.Import("e.mjs", "/** @param {int32} k @returns {string} */ export function e(k) { const t = [['a', k]]; return String(t[0]); }");
    Assert.That(result.Module, Is.Null);
  }

  /// <summary>Equivalence class: a table whose positions all hold strings is no table of tuples, and stays an Array of strings.</summary>
  [Test]
  public void ATableOfStringsOnly_StaysAnArray() {
    var result = JavaScriptFrontend.Import("e.mjs", "/** @returns {string} */ export function e() { const t = [['a', 'b'], ['c', 'd']]; return t[1][0]; }");
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Types.OfType<IrClassType>(), Is.Empty);
    Assert.That(IrInterpreter.Call(result.Module, "e", []), Is.EqualTo("c"));
  }
}
