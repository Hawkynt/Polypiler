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
/// A <c>new Map()</c> or <c>new Set()</c> at the top level that functions read is a variable of the module, made when it loads
/// (#2787): asymmetric/mayo.js's <c>const PUBLIC_KEY_CACHE = new Map()</c>, which a function reads and fills, so what one call
/// stores the next finds. It is typed by its JSDoc <c>@type</c> or by what the file stores into it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptModuleCollectionTests {

  private const string Cache = """
    class Key { constructor(n) { /** @type {number} */ this.n = n; } }
    /** @type {Map<string, Key>} */
    const CACHE = new Map();
    const SEEN = new Set();
    /** @param {string} name @returns {Key} */
    function expand(name) {
      /** @type {Key} */
      const cached = CACHE.get(name);
      if (cached) return cached;
      const key = new Key(name.length);
      CACHE.set(name, key);
      SEEN.add(name);
      return key;
    }
    /** @returns {number} */
    export function run() { const a = expand("abcd"); const b = expand("abcd"); expand("xy"); return (a === b ? 100 : 0) + CACHE.size * 10 + SEEN.size + a.n * 1000; }
    """;

  private const string Counts = """
    const COUNTS = new Map();
    /** @returns {number} */
    export function run() {
      for (const w of ["a", "b", "a"]) COUNTS.set(w, (COUNTS.get(w) ?? 0) + 1);
      return COUNTS.get("a") * 10 + COUNTS.size;
    }
    """;

  /// <summary>
  /// Happy path and boundary: a cache JSDoc states gives back the object an earlier call stored, beside a Set no JSDoc states (node
  /// gives 4122); a Map no JSDoc states counts what the file stores into it (node gives 22). Each is a static field in C#.
  /// </summary>
  [TestCase(Cache, 4122.0, "static global::System.Collections.Generic.Dictionary<string, Key> CACHE = new")]
  [TestCase(Counts, 22.0, "static global::System.Collections.Generic.Dictionary<string, double> COUNTS = new")]
  public void ACollectionTheModuleMakes_IsOneVariableOfTheModule(string source, double node, string field) {
    var imported = JavaScriptFrontend.Import("collections.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(node));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain(field), text);
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>Error path: a Map of elements that are no pairs is refused by name.</summary>
  [Test]
  public void AMapOfNoPairs_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("snippet.js", "const C = new Map([1]); function f() { return C; }", ["f"]).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'new Map with elements other than as the value of a variable' is not supported yet"));

}
