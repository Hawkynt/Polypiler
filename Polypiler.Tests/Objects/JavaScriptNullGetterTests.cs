using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// A getter that states no result and returns nothing but <c>null</c>, next to a setter that states its value (#2526): the seed
/// of a generator that cannot be read back. The getter returns the type the setter takes, of which null is a value. The expected
/// values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptNullGetterTests {

  private const string Source = """
    class Key { constructor() { this.k = 1; } }
    export class R {
      constructor() { this._s = 0; }
      /** @param {uint8[]} b */
      set state(b) { this._s = b.length; }
      get state() { if (this._s > 3) return null; return null; }
      /** @param {string} t */
      set name(t) { this._s = t.length; }
      get name() { return null; }
      /** @param {Key|null} k */
      set key(k) { this._s = k === null ? -1 : k.k; }
      get key() { return null; }
      /** @returns {int32} */
      size() { return this._s; }
    }
    /** @param {int32} n */
    export function f(n) {
      const r = new R(); r.state = [n & 255, 1, 2]; const a = r.size(); r.name = "ab"; const b = r.size(); r.key = new Key(); const c = r.size(); r.key = null;
      return (r.state === null ? 1000 : 0) + (r.name === null ? 2000 : 0) + (r.key === null ? 4000 : 0) + a * 100 + b * 10 + c + r.size();
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("getters.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path and equivalence classes: an array, a string and a class the setter states, two returns of null in one getter.</summary>
  [TestCase("R.get_state", "u8[]")]
  [TestCase("R.get_name", "str")]
  [TestCase("R.get_key", "Key")]
  public void Getter_ReturnsWhatItsSetterTakes(string getter, string type)
    => Assert.That(_imported.Module!.Functions.Single(function => function.Name == getter).ReturnType.ToString(), Does.Contain(type));

  /// <summary>Happy path: every getter reads null, and the setters do what they do.</summary>
  [TestCase(1, 7320.0)]
  [TestCase(300, 7320.0)]
  public void Reads_AreNull(int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "f", [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method("f").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: a setter of a type that cannot hold null, no setter at all and a setter that states nothing leave the getter
  /// as it was, refused for its null.
  /// </summary>
  [TestCase("/** @param {int32} v */ set p(v) { this._s = v; } get p() { return null; }", "'null' is not supported yet")]
  [TestCase("get p() { return null; }", "'null' is not supported yet")]
  [TestCase("set p(v) { this._s = v.length; } get p() { return null; }", "'null' is not supported yet")]
  public void AnyOtherGetter_IsAsBefore(string members, string expected) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      export class Q { constructor() { this._s = 0; } {{members}} }
      /** @param {int32} n */
      export function g(n) { const q = new Q(); q.p = [n]; return q.p === null ? 1 : 0; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains(expected));
  }

  /// <summary>Boundary: a getter that returns a number besides null keeps its own type, whatever the setter takes.</summary>
  [Test]
  public void GetterOfMoreThanNull_KeepsItsOwnType() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      export class Q {
        constructor() { this._s = 0; }
        /** @param {uint8[]} v */
        set p(v) { this._s = v.length; }
        get p() { if (this._s > 0) return null; return this._s; }
      }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "Q.get_p").ReturnType.IsArray, Is.False);
  }
}
