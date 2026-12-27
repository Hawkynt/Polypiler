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
/// An Array of arrays whose elements reach a list holds lists (#2511): the tweaks of XTS, fresh Arrays pushed into an Array and
/// cleared one by one by the helper that a list clears as well. The variable of a <c>for…of</c> over it and an element read of it
/// make the variable, the field and the result of the function or the method that holds it an Array of lists. The expected values
/// are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptNestedListTests {

  private const string Source = """
    function clear(arr) { for (let i = 0; i < arr.length; ++i) arr[i] = 0; }
    function total(arr) { let s = 0; for (const x of arr) s += x; return s; }
    function made(n) { const out = []; for (let i = 0; i < n; ++i) out.push([...[i + 1, i + 2]]); return out; }
    class Keeper {
      constructor() { this.buffer = []; this.held = []; }
      /** @param {int32} n */
      fill(n) { for (let i = 0; i < n; ++i) { this.buffer.push(i + 1); this.held.push([...[i + 3, i + 4]]); } }
      /** @param {int32} n */
      parts(n) { const out = []; for (let i = 0; i < n; ++i) out.push([...[i + 5]]); return out; }
      /** @returns {number} */
      run() {
        const ps = this.parts(2);
        let s = 0;
        for (const p of ps) s += total(p);
        for (const p of ps) clear(p);
        for (const p of ps) s += total(p);
        for (let i = 0; i < this.held.length; ++i) clear(this.held[i]);
        clear(this.buffer);
        return s * 100 + total(this.buffer) + this.held.length;
      }
    }
    /** @param {int32} n */
    export function method(n) { const k = new Keeper(); k.fill(n); return k.run(); }
    /** @param {int32} n */
    export function variable(n) {
      const list = [9]; list.push(n);
      const ts = [];
      for (let i = 0; i < n; ++i) ts.push([...[i, 7]]);
      let s = 0;
      for (const t of ts) { s += total(t); clear(t); s += total(t); }
      clear(list);
      return s + total(list) + ts.length * 1000;
    }
    /** @param {int32} n */
    export function returned(n) {
      const list = [4]; list.push(5);
      const ts = made(n);
      let s = 0;
      for (let i = 0; i < ts.length; ++i) { s += total(ts[i]); clear(ts[i]); }
      clear(list);
      return s + total(list) + ts.length * 1000;
    }
    /** @param {int32} n */
    export function wider(n) {
      const list = [9]; list.push(n * 0.5);
      const ts = [];
      for (let i = 0; i < n; ++i) ts.push([...[i, 7]]);
      let s = 0;
      for (const t of ts) { s += total(t); clear(t); }
      clear(list);
      return s + total(list) + ts.length * 1000;
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("nested.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: no array, one and three, held by a field and returned by a method, held by a
  /// variable, returned by a function and read by index, and lists of wider numbers than the Arrays of arrays hold.
  /// </summary>
  [TestCase("method", 0, 1100)]
  [TestCase("method", 1, 1101)]
  [TestCase("method", 3, 1103)]
  [TestCase("variable", 0, 0)]
  [TestCase("variable", 1, 1007)]
  [TestCase("variable", 3, 3024)]
  [TestCase("returned", 0, 0)]
  [TestCase("returned", 1, 1003)]
  [TestCase("returned", 3, 3015)]
  [TestCase("wider", 0, 0)]
  [TestCase("wider", 1, 1007)]
  [TestCase("wider", 3, 3024)]
  public void ArraysOfArrays_HoldTheListsTheyReach(string function, int argument, int expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo((double)expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo((double)expected));
  }

  /// <summary>
  /// The rows keep the Arrays they are, as the field that holds them says: the helper that clears them and a list has a copy for
  /// each (#2611) rather than making every row a list.
  /// </summary>
  [Test]
  public void TheField_IsAListOfArrays() {
    var keeper = _imported.Module!.Types.OfType<IrClassType>().Single(type => type.Name == "Keeper");
    var element = keeper.Fields.Single(field => field.Name == "buffer").Type.Element!;
    Assert.That(keeper.Fields.Single(field => field.Name == "held").Type, Is.EqualTo(IrType.List(IrType.Array(element))));
    Assert.That(_imported.Module!.Functions.Where(function => function.Name.StartsWith("clear", System.StringComparison.Ordinal)).Select(function => function.Parameters[0].Type).Distinct().Count(), Is.GreaterThan(1));
  }

  /// <summary>Error path: typed arrays an Array holds that meet a list at a helper the module exports, which has no copies, stay refused.</summary>
  [Test]
  public void TypedArraysMeetingAList_AreRefused()
    => Assert.That(JavaScriptFrontend.Import("t.mjs", """
      export function clear(arr) { for (let i = 0; i < arr.length; ++i) arr[i] = 0; }
      /** @param {int32} n */
      export function typed(n) {
        const list = [9]; list.push(n);
        const ts = [];
        for (let i = 0; i < n; ++i) ts.push(new Uint8Array(2));
        for (const t of ts) clear(t);
        clear(list);
        return ts.length;
      }
      """).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("uint8[] another place may hold where a list is expected"));

}
