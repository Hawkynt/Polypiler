using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// <c>rows[r].push(x)</c>, <c>this.rows[r].splice(i, 1)</c> and the other changes of length of an array an element of a variable
/// or a field holds (#2532): the arrays it holds are lists. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptElementGrowTests {

  private const string Source = """
    export class M {
      /** @param {int32} rows */
      constructor(rows) {
        /** @type {uint32[][]} */
        this.v = new Array(rows);
        for (let r = 0; r < rows; ++r) { /** @type {uint32[]} */ const values = []; this.v[r] = values; }
      }
      /** @param {int32} row @param {uint32} x */
      add(row, x) { this.v[row].push(x); }
      /** @param {int32} row @param {int32} at */
      drop(row, at) { this.v[row].splice(at, 1); }
      /** @param {int32} row @returns {int32} */
      size(row) { return this.v[row].length; }
    }
    /** @param {int32} n */
    export function field(n) { const m = new M(3); m.add(1, n); m.add(1, 7); m.add(1, 9); m.drop(1, 1); return m.size(1) * 100 + m.v[1][1] + m.size(0) * 1000; }
    /** @param {int32} n */
    export function local(n) {
      const rows = [[1, 2], [3]];
      rows[1].push(n); rows[0].pop(); rows[1].unshift(5);
      return rows[0].length * 1000 + rows[1].length * 100 + rows[1][0] * 10 + rows[1][2] + (rows[1].indexOf(n) >= 0 ? 10000 : 0);
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("rows.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: push and splice through a field, with a row left empty; push, pop down to one
  /// element, unshift and indexOf through a local.
  /// </summary>
  [TestCase("field", 0, 209.0)]
  [TestCase("field", -3, 209.0)]
  [TestCase("local", 0, 11350.0)]
  [TestCase("local", 4, 11354.0)]
  [TestCase("local", -3, 11347.0)]
  public void ElementGrow_IsWhatNodeGives(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: the field holds lists, and so does the local.</summary>
  [Test]
  public void Holders_HoldLists() {
    Assert.That(_imported.Module!.Functions.Single(function => function.Name == "local").Locals.Single(local => local.Name == "rows").Type.Element!.Kind, Is.EqualTo(IrTypeKind.List));
    Assert.That(_imported.Module!.Types.OfType<IrClassType>().Single(type => type.Name == "M").Fields.Single(field => field.Name == "v").Type.Element!.Kind, Is.EqualTo(IrTypeKind.List));
  }

  /// <summary>Error path: a typed array an element holds has no length to change, and stays refused.</summary>
  [Test]
  public void TypedArrayElement_IsRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {int32} n */
      export function f(n) { const rows = [new Uint8Array(2)]; rows[0].push(n); return rows[0].length; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }
}
