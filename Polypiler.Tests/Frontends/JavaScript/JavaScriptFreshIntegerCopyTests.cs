using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A new array or list of integers the stated element type may not hold (#2498): one nothing else holds is copied element by
/// element into the stated type, each element trapping where it does not fit, as a single integer outside a stated type does
/// (#2340) - the test vectors of the compression and stream algorithms, built in a function called where it is written. The
/// expected values are node's on the same source; where node stores an element the type does not hold, the copy widens to it
/// (#2569), and traps only where the type is a contract (<c>--jsdoc-contracts</c>).
/// </summary>
[TestFixture]
public sealed class JavaScriptFreshIntegerCopyTests {

  private const string Source = """
    /**
     * @param {uint8[]} data
     * @returns {number}
     */
    function total(data) { let s = 0; for (let i = 0; i < data.length; i++) s += data[i]; return s * 1000 + data.length; }
    /**
     * @param {uint8[]} data
     * @returns {number}
     */
    function grown(data) { data.push(7); return total(data.slice()); }
    /** @param {int32} n */
    export function ramp(n) { return total((function () { const b = new Array(n); for (let i = 0; i < n; i++) b[i] = i; return b; })()); }
    /** @param {int32} n */
    export function pushed(n) { return total((() => { const a = []; for (let i = 0; i < n; i++) a.push(i | 128); return a; })()); }
    /** @param {int32} n */
    export function listed(n) { return grown((() => { const a = []; for (let i = 0; i < n; i++) a.push(i); return a; })()); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("copied.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an array from <c>new Array(n)</c> and a list from <c>push</c> where an array
  /// of bytes is stated, and a list where the stated array grows into a list - none, one and every element up to 255.
  /// </summary>
  [TestCase("ramp", 0, 0.0)]
  [TestCase("ramp", 1, 1.0)]
  [TestCase("ramp", 256, 32640256.0)]
  [TestCase("pushed", 0, 0.0)]
  [TestCase("pushed", 1, 128001.0)]
  [TestCase("pushed", 256, 49024256.0)]
  [TestCase("listed", 0, 7001.0)]
  [TestCase("listed", 256, 32647257.0)]
  public void ANewArrayOfIntegers_IsCopiedIntoTheStatedType(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundary just outside: an element past 255 widens the copy, as the stated type is a hint (#2569) - node's sums of the
  /// elements up to 256 and 299, which a byte would not hold.
  /// </summary>
  [TestCase("ramp", 257, 32896257.0)]
  [TestCase("ramp", 300, 44850300.0)]
  [TestCase("pushed", 257, 49408257.0)]
  [TestCase("pushed", 300, 66866300.0)]
  [TestCase("listed", 257, 32903258.0)]
  [TestCase("listed", 300, 44857301.0)]
  public void AnElementPastTheStatedType_WidensTheCopy(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Error path: under <c>--jsdoc-contracts</c> the stated type is a contract, and an element past 255 traps where it is stored.</summary>
  [TestCase("ramp", 257)]
  [TestCase("pushed", 257)]
  [TestCase("listed", 257)]
  public void AnElementPastTheContract_Traps(string function, int argument) {
    var imported = JavaScriptFrontend.Import("copied.mjs", Source, contracts: true);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(() => IrInterpreter.Call(imported.Module!, function, [argument]), Throws.Exception);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(() => compiled.Method(function).Invoke(null, [argument]), Throws.InstanceOf<TargetInvocationException>());
  }

}
