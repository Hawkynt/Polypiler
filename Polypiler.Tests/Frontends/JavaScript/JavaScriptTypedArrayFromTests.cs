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
/// <c>new Uint8Array(a)</c> of an Array, a list or another typed array (#2479): a new typed array of the source's elements,
/// each converted as a store into it converts it, <c>null</c> the length 0. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypedArrayFromTests {

  private const string Source = """
    function show(u) { let s = ""; for (let i = 0; i < u.length; i++) s += (i ? "," : "") + u[i]; return s; }
    export function fromArray() { const a = [1, 300, -1, 2.7, -2.7]; return show(new Uint8Array(a)); }
    export function fromList(n) { const a = []; for (let i = 0; i < n; i++) a.push(i * 100); return show(new Uint8Array(a)); }
    export function fromTyped() { const a = new Uint32Array([4294967295, 256, 7]); return show(new Int8Array(a)); }
    export function toWords() { const a = [1.5, -1, 65536]; return show(new Uint32Array(a)); }
    export function toFloats() { const a = new Uint8Array([1, 2, 255]); return show(new Float64Array(a)); }
    function pick(set) { return set ? [5, 6] : null; }
    export function fromNull(set) { const held = pick(set); return new Uint8Array(held).length; }
    export function copied() { const a = new Uint8Array([1, 2]); const b = new Uint8Array(a); b[0] = 9; return a[0] + "," + b[0]; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("from.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an Array with values past the range and fractions, a list grown by push
  /// (empty and longer), a typed array of another type, an integer source into a float array and a float source into a word
  /// array, a source that may be null - both ways - and the copy that leaves its source alone.
  /// </summary>
  [TestCase("fromArray", new object[0], "1,44,255,2,254")]
  [TestCase("fromList", new object[] { 4.0 }, "0,100,200,44")]
  [TestCase("fromList", new object[] { 0.0 }, "")]
  [TestCase("fromTyped", new object[0], "-1,0,7")]
  [TestCase("toWords", new object[0], "1,4294967295,65536")]
  [TestCase("toFloats", new object[0], "1,2,255")]
  [TestCase("copied", new object[0], "1,9")]
  public void Copy_IsWhatNodeGives(string function, object[] arguments, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, arguments), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, arguments), Is.EqualTo(expected));
  }

  /// <summary>Boundary: <c>null</c> is the length 0, an array its own length.</summary>
  [TestCase(1.0, 2)]
  [TestCase(0.0, 0)]
  public void NullSource_IsEmpty(double set, int length) {
    Assert.That(System.Convert.ToInt32(IrInterpreter.Call(_imported.Module!, "fromNull", [set])), Is.EqualTo(length));
    Assert.That(System.Convert.ToInt32(_compiled.Method("fromNull").Invoke(null, [set])), Is.EqualTo(length));
  }

}
