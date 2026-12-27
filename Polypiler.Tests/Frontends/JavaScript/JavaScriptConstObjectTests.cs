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
/// A <c>const</c> of the module holding an object made with <c>new</c> that functions read, made when the module loads as a
/// <c>const</c> of a call is (the profiles of vest.js, #2736). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptConstObjectTests {

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("profiles.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string Values(object? value) => Convert.ToDouble(value).ToString(System.Globalization.CultureInfo.InvariantCulture);

  private static void Agrees(string source, string function, string node) {
    var module = Imported(source);
    Assert.That(Values(IrInterpreter.Call(module, function, [])), Is.EqualTo(node), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Values(compiled.Method(function).Invoke(null, [])), Is.EqualTo(node), "C#");
  }

  private const string Profiles = """
    class Profile { /** @param {number[]} rows */ constructor(rows) { /** @type {number[]} */ this.rows = rows; } }
    /** @type {number[]} */
    const ROWS = [1, 2, 3];
    /** @type {Profile} */
    const P4 = new Profile(ROWS);
    const P8 = new Profile([4, 5, 6, 7]);
    class Base { /** @param {Profile} profile */ constructor(profile) { /** @type {Profile} */ this.profile = profile; } }
    class A4 extends Base { constructor() { super(P4); } size() { return this.profile.rows.length; } }
    /** @returns {number} */ export function viaSuper() { return new A4().size(); }
    /** @returns {number} */ export function direct() { return P4.rows.length * 10 + P8.rows[3]; }
    /** @returns {number} */ export function same() { return new A4().profile === P4 ? 1 : 0; }
    """;

  /// <summary>Happy path and equivalence classes: a stated and an unstated const, read through super, directly and by identity; node gives 3, 37 and 1.</summary>
  [TestCase("viaSuper", "3")]
  [TestCase("direct", "37")]
  [TestCase("same", "1")]
  public void AConstObjectOfTheModule_IsMadeWhenTheModuleLoads(string function, string node) => Agrees(Profiles, function, node);

  /// <summary>
  /// Equivalence class: a let of the module holding an object made with new, which a function may assign again, is a variable of the
  /// module the module's initializer makes the object of when it loads (#2752); node gives 1.
  /// </summary>
  [Test]
  public void ALetObjectOfTheModule_IsMadeWhenTheModuleLoads() {
    var imported = JavaScriptFrontend.Import("profiles.mjs", "class P { constructor() { /** @type {number} */ this.n = 1; } }\nlet p = new P();\n/** @returns {number} */ export function f() { return p.n; }\n");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [])), Is.EqualTo(1.0));
  }
}
