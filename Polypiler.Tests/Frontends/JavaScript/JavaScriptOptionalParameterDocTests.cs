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
/// JSDoc's optional parameter, <c>@param {T} [name]</c> and <c>@param {T} [name=default]</c> (#2525): the parameter <c>name</c>,
/// of the type stated for it, whose default the code gives. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptOptionalParameterDocTests {

  private const string Source = """
    /** @param {int32} n @param {int32[]} [f=null] */
    export function pick(n, f = null) { if (f && f.length === n) return f[0]; return n + 1; }
    export class P {
      /** @param {int32} [b] */
      constructor(b = 7) { this.b = b; }
      /** @param {boolean} [isInverse=false] @returns {int32} */
      m(isInverse = false) { return isInverse ? this.b : -this.b; }
    }
    /** @param {int32} n */
    export function run(n) { return pick(n) + new P(n).m() + new P().m(true); }
    /** @param {int32} n @param {int32[]} [ f = [1, 2] ] */
    export function spaced(n, f = [1, 2]) { return f.length + n; }
    /** @param {int32} n */
    export function some(n) { return spaced(n) + spaced(n, [n, n, n]) * 10; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("optional.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and boundaries: <c>[f=null]</c>, <c>[ f = [1, 2] ]</c> - white space and a bracket in the default - state the
  /// array they name, as a plain name does.
  /// </summary>
  [TestCase("pick", 1)]
  [TestCase("spaced", 1)]
  public void OptionalParameter_HasTheStatedType(string function, int parameter)
    => Assert.That(_imported.Module!.Functions.Single(each => each.Name == function).Parameters[parameter].Type.Element, Is.EqualTo(IrType.I32));

  /// <summary>
  /// Equivalence classes: a function, a constructor with <c>[b]</c> and a method with <c>[isInverse=false]</c>, each called with
  /// the parameter left out and given; the null default counts as false.
  /// </summary>
  [TestCase("run", 0, 8.0)]
  [TestCase("run", 5, 8.0)]
  [TestCase("run", -3, 8.0)]
  [TestCase("some", 0, 32.0)]
  [TestCase("some", -3, -1.0)]
  public void OptionalParameter_IsWhatNodeGives(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Error path: what a call passes against the type an optional parameter states is refused as for any stated parameter.</summary>
  [Test]
  public void ArgumentAgainstTheStatedType_IsRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {string} [s] */
      function h(s) { return s; }
      /** @param {int32} n */
      export function f(n) { return h(n); }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("int32 where string is expected"));
  }
}
