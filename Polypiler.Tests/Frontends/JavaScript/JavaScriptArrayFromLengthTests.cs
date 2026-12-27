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
/// <c>Array.from({ length: n }, f)</c> (#2392): a new array of <c>n</c> elements, <c>f(undefined, i)</c> at
/// index <c>i</c>, as the test vectors of the Cipher corpus write byte sequences and patterns. The expected
/// values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayFromLengthTests {

  private const string Source = """
    function bytes(s) { const r = []; for (let i = 0; i < s.length; i++) r.push(s.charCodeAt(i) & 255); return r; }
    function sum(a) { let s = 0; for (const v of a) s += v; return s; }
    export function sequence() { const a = Array.from({ length: 256 }, (_, i) => i); return sum(a) * 1000 + a.length; }
    export function wider() { const a = Array.from({ length: 257 }, (_, i) => i); let s = 0; for (const v of a) s += v; return s * 1000 + a.length; }
    export function pattern(n) { let acc = bytes("ab"); if (n > 0) acc = Array.from({ length: 300 }, (_, i) => (i % 2 ? 0x59 : 0x5A)); acc.push(1); return acc.length * 1000 + acc[1]; }
    export function constant() { const a = Array.from({ length: 16 }, () => 0x64); return a.length * 1000 + a[15]; }
    export function counted(n) { const a = Array.from({ length: n | 0 }, function (_, i) { return i * 3; }); return a.length * 1000 + (a.length > 0 ? a[a.length - 1] : 0); }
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
  /// Happy path, boundaries and equivalence classes: the indices of 256 elements, which a byte holds, and
  /// of 257, which it does not; a pattern of literals into a list of bytes, taken or not; a callback of no
  /// parameters; a function expression over a length of a variable - none, negative, one and some.
  /// </summary>
  [TestCase("sequence", new object[0], 32640256.0)]
  [TestCase("wider", new object[0], 32896257.0)]
  [TestCase("pattern", new object[] { 0.0 }, 3098.0)]
  [TestCase("pattern", new object[] { 1.0 }, 301089.0)]
  [TestCase("constant", new object[0], 16100.0)]
  [TestCase("counted", new object[] { 0 }, 0.0)]
  [TestCase("counted", new object[] { -2 }, 0.0)]
  [TestCase("counted", new object[] { 1 }, 1000.0)]
  [TestCase("counted", new object[] { 5 }, 5012.0)]
  public void AnArrayOfALength_HoldsWhatTheCallbackReturns(string function, object[] arguments, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: a callback that reads the element, which is undefined; a length that is no integer; a
  /// callback of three parameters; a callback that is no function.
  /// </summary>
  [TestCase("export function f() { return Array.from({ length: 3 }, (x, i) => i + (x | 0)).length; }", "reads its first parameter")]
  [TestCase("export function f() { return Array.from({ length: 1.5 }, (_, i) => i).length; }", "not a 32-bit integer")]
  [TestCase("export function f() { return Array.from({ length: 3 }, (_, i, a) => i).length; }", "more than 2 parameters")]
  [TestCase("export function f() { return Array.from({ length: 3 }, 5).length; }", "no function of the file")]
  public void AnArrayOfALengthTheSubsetLacks_IsRefused(string source, string message)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains(message));

}
