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
/// <c>===</c>, <c>!==</c>, <c>==</c> and <c>!=</c> on two Arrays compare which Array each one is (#2421), as
/// ECMA-262 §7.2.14 and §7.2.15 compare two Objects. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayIdentityTests {

  private static ImportResult Imported(string source) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

  private static void Check(ImportResult imported, string function, object[] given, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, function, given)), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  private static object[] Argument(ImportResult imported, string function, int value)
    => [imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.I32 ? value : (double)value];

  /// <summary>Happy path and boundaries: no swap, one swap and two swaps of two buffers, then whether the result is in the first one.</summary>
  [TestCase(0, 0.0)]
  [TestCase(1, 1.0)]
  [TestCase(2, 0.0)]
  public void SwappedBuffers_AreComparedByIdentity(int swaps, double expected) {
    var imported = Imported("""
      export function f(swaps) {
        const leaf = [1.5, 2.5];
        let src = leaf;
        let dst = [0, 0];
        for (let i = 0; i < swaps; i++) {
          for (let k = 0; k < 2; k++) dst[k] = src[k];
          const swap = src;
          src = dst;
          dst = swap;
        }
        return src !== leaf ? 1 : 0;
      }
      """);
    Check(imported, "f", Argument(imported, "f", swaps), expected);
  }

  /// <summary>Equivalence classes: an Array is itself under === and ==; Arrays of equal elements are two Arrays under !== and !=.</summary>
  [TestCase(1, 15.0)]
  [TestCase(4, 15.0)]
  public void SameAndEqualArrays_AreToldApart(int n, double expected) {
    var imported = Imported("""
      export function f(n) {
        const a = [n, 2];
        const b = [n, 2];
        const c = a;
        return (a === c ? 1 : 0) + (a == c ? 2 : 0) + (a !== b ? 4 : 0) + (a != b ? 8 : 0) + (a === b ? 16 : 0) + (a != c ? 32 : 0);
      }
      """);
    Check(imported, "f", Argument(imported, "f", n), expected);
  }

  /// <summary>Equivalence class: typed arrays compare by identity in the same way.</summary>
  [TestCase(3, 1.0)]
  [TestCase(8, 0.0)]
  public void TypedArrays_AreComparedByIdentity(int n, double expected) {
    var imported = Imported("""
      export function f(n) {
        const a = new Uint8Array(4);
        const b = new Uint8Array(4);
        const picked = n < 5 ? a : b;
        return picked === a ? 1 : 0;
      }
      """);
    Check(imported, "f", Argument(imported, "f", n), expected);
  }

  /// <summary>Error path: a view is no reference in the translation, so comparing it with its Array stays refused by name.</summary>
  [Test]
  public void ViewAgainstItsArray_IsRefused() {
    var imported = JavaScriptFrontend.Import("view.mjs", "export function f(n) { const a = new Uint8Array(n); return a.subarray(0) === a ? 1 : 0; }");
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("=== on"));
  }

}
