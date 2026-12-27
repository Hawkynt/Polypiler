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
/// A local JSDoc states as a typedef is an object of the typedef's class, and so is the object literal of its keys it is given
/// (#2747; block/3des.js and crypto/desedewrap.js store their <c>TripleDESSubKeys</c> so into a field of the typedef or null).
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypedefLocalTests {

  private const string Typedef = """
    /**
     * @typedef {Object} Keys
     * @property {uint8[]} k1 - one
     * @property {uint8[]} k2 - two
     */

    """;

  private const string Source = Typedef + """
    export class T {
      constructor() { /** @type {Keys|null} */ this._k = null; }
      /** @param {uint8[]} key @returns {int32} */
      stored(key) {
        if (key.length === 4) {
          /** @type {Keys} */
          const keys = { k1: key.slice(0, 2), k2: key.slice(2, 4) };
          this._k = keys;
        } else {
          /** @type {Keys} */
          const keys = { k1: key.slice(0, 1), k2: key.slice(1) };
          this._k = keys;
        }
        return this._k.k1.length * 100 + this._k.k2[0];
      }
      /** @param {uint8[]} key @returns {int32} */
      direct(key) { this._k = { k1: key.slice(0, 2), k2: key.slice(2) }; return this._k.k2.length; }
    }
    /** @param {uint8[]} key @returns {int32} */
    export function local(key) { /** @type {Keys} */ const keys = { k1: key, k2: key.slice(1) }; return keys.k1.length + keys.k2.length; }
    /** @returns {int32} */
    export function run() { const t = new T(); return t.stored([1, 2, 3, 4]) + t.stored([5, 6, 7]) * 1000 + t.direct([1, 2, 3]) * 1000000 + local([9, 8, 7]) * 100000000; }
    """;

  /// <summary>
  /// Happy path, boundaries and equivalence class: a stated local stored into the field in either branch, a literal stored into the
  /// field directly and a local read for its keys only; node gives 501106203, and 3 for <c>local([1, 2])</c>.
  /// </summary>
  [Test]
  public void AStatedLocal_IsAnObjectOfTheTypedef() {
    var imported = JavaScriptFrontend.Import("keys.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions.Single(function => function.Name == "local").Locals.Single(local => local.Name == "keys").Type.ClassType?.Name, Is.EqualTo("Keys"));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [])), Is.EqualTo(501106203), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method("run").Invoke(null, [])), Is.EqualTo(501106203), "C#");
    Assert.That(Convert.ToInt32(compiled.Method("local").Invoke(null, [new byte[] { 1, 2 }])), Is.EqualTo(3), "C#");
  }

  /// <summary>Error path: a literal with a key the typedef lacks stays a record of its own, which the field refuses to hold beside the typedef.</summary>
  [Test]
  public void ALiteralWithAKeyTheTypedefLacks_StaysRefused() {
    var imported = JavaScriptFrontend.Import("keys.mjs", Typedef + """
      export class T {
        constructor() { /** @type {Keys|null} */ this._k = null; }
        /** @param {uint8[]} key @returns {int32} */
        set(key) { /** @type {Keys} */ const keys = { k1: key, k2: key, k3: key }; this._k = keys; return this._k.k1.length; }
      }
      """);
    Assert.That(imported.Diagnostics.First(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Message, Is.EqualTo("'_k' holds both Keys and { k1, k2, k3 }"));
  }

}
