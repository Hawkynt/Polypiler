using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// <c>null</c> where a stated place takes it (#2654): a stated parameter whose default is <c>null</c> may be null, as
/// <c>AddEntropy(data, source = 0, pool = null)</c> of <c>random/fortuna.js</c>, and an Array only <c>null</c> has reached is the
/// Array of the field it is stored into and filled through, as the tables of <c>block/bassomatic.js</c>. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNullDefaultAndTableTests {

  private const string Pools = """
    class P {
      constructor() { this.n = 0; }
      /** @param {uint8[]} data @param {int32} [source=0] @param {int32} [pool=null] @returns {void} */
      Add(data, source = 0, pool = null) {
        const target = pool !== null ? pool : (this.n++ % 4);
        this.n += data.length + source + target * 10;
      }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const p = new P(); p.Add([1, 2]); p.Add([3], 2); p.Add([4], 1, k & 3); return p.n; }
    """;

  private const string Tables = """
    class B {
      constructor() { this.tlist = null; }
      /** @param {number} k */
      setup(k) {
        /** @type {uint8[][]} */
        const tables = new Array(3);
        for (let i = 0; i < 3; ++i) tables[i] = null;
        this.tlist = tables;
        for (let i = 0; i < 2; ++i) this.tlist[i] = this.make(i + k);
      }
      /** @param {number} v @returns {uint8[]} */
      make(v) { const t = new Array(2); t[0] = v & 255; t[1] = 7; return t; }
    }
    /** @param {number} k @returns {number} */
    export function h(k) { const b = new B(); b.setup(k); return (b.tlist[2] === null ? 999 : b.tlist[2][0]) * 100 + b.tlist[1][0] * 10 + b.tlist[0][1]; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("nulls.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, string function, double k) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, [k]));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [k])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path and boundary: the pool left out and passed; the default 0 keeps the stated type, the default null makes it optional.</summary>
  [TestCase(0.0, 39.0)]
  [TestCase(3.0, 69.0)]
  public void AStatedParameterWhoseDefaultIsNull_MayBeNull(double k, double node) {
    var module = Imported(Pools);
    var add = module.Functions.Single(function => function.Name.EndsWith("Add", System.StringComparison.Ordinal));
    Assert.That(add.Parameters.Select(parameter => parameter.Type.ToString()).TakeLast(2), Is.EqualTo(new[] { "i32", "i32?" }));
    Assert.That(Run(module, "f", k), Is.EqualTo(node));
  }

  /// <summary>Equivalence class and boundary: tables cleared to null and filled through the field, one of them read where it is still null.</summary>
  [TestCase(0.0, 99917.0)]
  [TestCase(3.0, 99947.0)]
  [TestCase(254.0, 102457.0)]
  public void TablesClearedToNull_TakeTheFieldsArrays(double k, double node)
    => Assert.That(Run(Imported(Tables), "h", k), Is.EqualTo(node));

  /// <summary>Error path: a list of numbers that holds null has no type of the IR and stays refused.</summary>
  [Test]
  public void AListOfNumbersThatHoldsNull_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("nulls.mjs", "/** @param {number} k @returns {number} */\nexport function g(k) { const d = []; d.push(null); d[0] = k & 255; return d[0]; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'null' is not supported yet"));
}
