using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Sequences;

/// <summary>
/// <c>Array(…)</c> called as a function (#2638) - <c>Array(256).fill(0x61)</c> of <c>compression/brieflz.js</c> - is
/// <c>new Array(…)</c>, as ECMA-262 §23.1.1.1 makes it; a file that declares an <c>Array</c> of its own calls that one.
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayCallTests {

  private const string Called = """
    /** @param {number} n @returns {number} */
    export function f(n) { const a = Array(4).fill(n); const b = Array(3); b[0] = 1; b[1] = 2; b[2] = n; const e = Array(0); const o = Array(1).fill(9); return a[0] + a[3] + b[2] + b.length * 10 + e.length * 100 + o[0] * 1000 + o.length; }
    """;

  private const string Own = """
    function Array(n) { return n * 2; }
    /** @param {number} n @returns {number} */
    export function f(n) { return Array(n); }
    """;

  private const string Parameter = """
    /** @param {function(number):number} Array @param {number} n @returns {number} */
    function g(Array, n) { return Array(n); }
    /** @param {number} n @returns {number} */
    export function f(n) { return g((x) => x * 4, n); }
    """;

  private const string Class = """
    class Array { constructor() { this.v = 6; } }
    /** @param {number} n @returns {number} */
    export function f(n) { return new Array().v + n; }
    """;

  private const string Variable = """
    const Array = function (n) { return n * 3; };
    /** @param {number} n @returns {number} */
    export function f(n) { return Array(n); }
    """;

  private static double Run(string source, double n) {
    var imported = JavaScriptFrontend.Import("called.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [n]));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path and boundaries: Array(4).fill(n), Array(3) stored by index, Array(0) and Array(1).fill(9).</summary>
  [TestCase(0.0, 9031.0)]
  [TestCase(5.0, 9046.0)]
  public void ArrayCalledAsAFunction_IsANewArray(double n, double node)
    => Assert.That(Run(Called, n), Is.EqualTo(node));

  /// <summary>Equivalence class: a function the file names Array is called as it is.</summary>
  [Test]
  public void AnArrayTheFileDeclares_IsCalled()
    => Assert.That(Run(Own, 5.0), Is.EqualTo(10.0));

  /// <summary>Equivalence classes: a parameter named Array is called, and new Array() of a class the file names Array makes one of it.</summary>
  [Test]
  public void AParameterOrAClassNamedArray_IsTheFilesOwn() {
    Assert.That(Run(Parameter, 5.0), Is.EqualTo(20.0));
    Assert.That(Run(Class, 5.0), Is.EqualTo(11.0));
  }

  /// <summary>Equivalence class: a call of a variable the file names Array stays a call, refused as calls of a function value are.</summary>
  [Test]
  public void AVariableNamedArray_StaysACall()
    => Assert.That(JavaScriptFrontend.Import("called.mjs", Variable, null).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a call of Array"));

  /// <summary>Error path: an optional call Array?.(2) stays the optional chain it is, refused by name.</summary>
  [Test]
  public void AnOptionalCallOfArray_StaysAChain()
    => Assert.That(JavaScriptFrontend.Import("called.mjs", "/** @returns {number} */ export function f() { const a = Array?.(2); return a.length; }", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("an optional chain other than a?.b"));

  /// <summary>Error path: Array(n, 7) is refused as new Array(n, 7) is.</summary>
  [Test]
  public void ArrayCalledWithTwoArguments_IsRefusedAsTheConstruction()
    => Assert.That(JavaScriptFrontend.Import("called.mjs", "/** @param {number} n @returns {number} */ export function f(n) { const c = Array(n, 7); return c.length; }", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("new Array with anything but one length"));
}
