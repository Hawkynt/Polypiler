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
/// An Array another place may hold that reaches a list (#2571) - the parameter of an exported function that the callers from outside
/// hand an Array, filled and kept in a variable that grows - is copied into the list at the boundary instead of being refused, as
/// <c>mac/hmac.js</c>, <c>kdf/hkdf.js</c> and <c>block/threefish.js</c> keep a key: a list of the same elements, of wider numbers each
/// element converts to, or null where the Array is null. The module names the copy (js-array-copy). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayBoundaryCopyTests {

  private const string Source = """
    /** @param {int32[]} a @returns {number} */
    export function filled(a) { let s = [0]; s.push(2); if (a.length > 5) s = a.fill(0); return s.length; }
    /** @param {int32[]} a @param {int32} n @returns {number} */
    export function chosen(a, n) { let s = [0]; s.push(1); s = n > 0 ? a.fill(n) : null; return s === null ? -1 : s.length * 100 + s[0]; }
    /** @param {uint8[]} a @returns {number} */
    export function widened(a) { let s = [0.5]; if (a.length > 0) s = a.fill(3); s.push(0.25); let t = 0; for (const v of s) t += v; return t; }
    /** @param {uint8[]} a @returns {number} */
    export function wider(a) { let s = [70000]; if (a.length > 0) s = a; return s[0] + s.length * 1000000; }
    /** @param {uint8[]|null} a @returns {number} */
    export function nullable(a) { let s = [300]; s = a; return s === null ? -1 : s[0] + s.length * 1000; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("boundary.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path and boundaries of the length the copy is taken at: six elements (copied), five and none (the list stays).</summary>
  [TestCase(new[] { 1, 2, 3, 4, 5, 6 }, 6.0)]
  [TestCase(new[] { 1, 2, 3, 4, 5 }, 2.0)]
  [TestCase(new int[0], 2.0)]
  public void SameElements_AreTheCopiedList(int[] given, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "filled", [given.ToArray()])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("filled").Invoke(null, [given.ToArray()])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: a choice of the filled Array and null - the copy of the one, null for the other.</summary>
  [TestCase(new[] { 1, 2 }, 4, 204.0)]
  [TestCase(new[] { 1, 2 }, 0, -1.0)]
  [TestCase(new[] { 7 }, -3, -1.0)]
  public void NullOrTheArray_IsNullOrTheCopy(int[] given, int n, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "chosen", [given.ToArray(), n])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("chosen").Invoke(null, [given.ToArray(), n])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: bytes where a list of doubles grows are converted element by element; none and one element at the boundary.</summary>
  [TestCase(new byte[] { 1, 2 }, 6.25)]
  [TestCase(new byte[0], 0.75)]
  [TestCase(new byte[] { 255 }, 3.25)]
  public void NarrowerElements_AreConvertedIntoTheList(byte[] given, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "widened", [given.ToArray()])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("widened").Invoke(null, [given.ToArray()])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence class: bytes where an array of wider integers is expected (#2569) are copied into one, element by element; the
  /// largest byte, none (the array stays) and one element at the boundary.
  /// </summary>
  [TestCase(new byte[] { 255, 1 }, 2000255.0)]
  [TestCase(new byte[0], 1070000.0)]
  [TestCase(new byte[] { 0 }, 1000000.0)]
  public void NarrowerElements_AreConvertedIntoTheWiderArray(byte[] given, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "wider", [given.ToArray()])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("wider").Invoke(null, [given.ToArray()])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: a null Array where a wider array is expected stays null; one of two bytes is copied.</summary>
  [TestCase(null, -1.0)]
  [TestCase(new byte[] { 9, 200 }, 2009.0)]
  public void NullWhereAWiderArrayIsExpected_StaysNull(byte[]? given, double expected) {
    object[] arguments = [given?.ToArray()!];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "nullable", arguments)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("nullable").Invoke(null, arguments)), Is.EqualTo(expected));
  }

  /// <summary>The module names the copy, whose writes the Array it was taken of does not see.</summary>
  [Test]
  public void TheCopy_IsACaveat()
    => Assert.That(_imported.Caveats.Single(caveat => caveat.Id == JavaScriptFrontend.ArrayCopy).Description, Does.Contain("copies it into the list"));

  /// <summary>Error path: an Array of strings where a list of numbers grows stays refused, as its elements are no numbers to copy.</summary>
  [Test]
  public void ArrayOfAnotherKind_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("kind.mjs", """
      /** @param {string[]} a @returns {number} */
      export function f(a) { let s = [0]; s.push(2); if (a.length > 5) s = a.fill("x"); return s.length; }
      """).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);

}
