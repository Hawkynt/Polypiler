using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// The copies of a function that writes its array parameter (#2611) are grouped again once they are made (#2647): the first import
/// sees a list of bytes and a list of words as one kind, joined through the one function, and the import with copies tells them
/// apart, as <c>OpCodes.ClearArray</c> under <c>modes/eax.js</c> and <c>block/rijndael.js</c> clears both. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRegroupedCopyTests {

  private const string Three = """
    function clear(a) { for (let i = 0; i < a.length; ++i) a[i] = 0; }
    /** @param {number} n @returns {number} */
    export function f(n) {
      const w = []; w.push((n * 65536) >>> 0); w.push(0x89ABCDEF);
      const b = []; b.push(n & 0xFF); b.push(7);
      const t = new Uint8Array(2); t[0] = n & 0xFF; t[1] = 200;
      let s = w[0] + w[1] + b[0] + b[1] + t[1];
      clear(w); clear(b); clear(t);
      return s + w[0] + b[1] + t[0] + w.length;
    }
    """;

  private const string One = """
    function clear(a) { for (let i = 0; i < a.length; ++i) a[i] = 0; }
    /** @param {number} n @returns {number} */
    export function g(n) {
      const w = []; w.push((n * 65536) >>> 0); w.push(0x89ABCDEF);
      const v = []; v.push(n >>> 0);
      let s = w[0] + w[1] + v[0];
      clear(w); clear(v); clear(w);
      return s + w[1] + v[0];
    }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("copies.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, string function, double n) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, [n]));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [n])), Is.EqualTo(expected));
    return expected;
  }

  private static string[] Clears(IrModule module)
    => [.. module.Functions.Where(function => function.Name.StartsWith("clear", System.StringComparison.Ordinal)).Select(function => function.Parameters[0].Type.ToString()).Order()];

  /// <summary>Happy path and equivalence classes: a list of words, a list of bytes and a typed array get a copy each.</summary>
  [TestCase(0.0, 2309738176.0)]
  [TestCase(5.0, 2310065861.0)]
  [TestCase(255.0, 2326450111.0)]
  public void ListsOfBytesAndOfWords_GetCopiesOfTheirOwn(double n, double node) {
    var module = Imported(Three);
    Assert.That(Clears(module), Is.EqualTo(new[] { "list<u32>", "list<u8>", "u8[]" }));
    Assert.That(Run(module, "f", n), Is.EqualTo(node));
  }

  /// <summary>Boundary: lists of one kind, one of them cleared twice, need no copy.</summary>
  [TestCase(0.0, 2309737967.0)]
  [TestCase(255.0, 2326449902.0)]
  public void ListsOfOneKind_ShareTheFunction(double n, double node) {
    var module = Imported(One);
    Assert.That(Clears(module), Is.EqualTo(new[] { "list<u32>" }));
    Assert.That(Run(module, "g", n), Is.EqualTo(node));
  }
}
