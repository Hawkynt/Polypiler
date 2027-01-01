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
/// A string method whose translation reads an operand twice, of an operand with an effect (#2477): the operand evaluated
/// once into a local, the receiver before the arguments, each effect once and in JavaScript's order. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStringEffectTests {

  private const string Source = """
    let log = "";
    function g() { log += "g"; return "abcdef"; }
    function k(n) { log += n; return n; }
    export function charAt() { log = ""; let i = 0; const s = "xyz"; const r = s.charAt(i++) + s.charAt(i++) + s.charCodeAt(i++); return r + log + i; }
    export function receiver() { log = ""; return g().charAt(k(2)) + g().charCodeAt(k(9)) + log; }
    export function at() { log = ""; return g().at(k(-1)) + log; }
    export function substring() { log = ""; return g().substring(k(4), k(1)) + g().substring(k(3)) + log; }
    export function slice() { log = ""; return g().slice(k(-3), k(-1)) + g().slice(k(2)) + log; }
    export function substr() { log = ""; return g().substr(k(-4), k(2)) + g().substr(k(1)) + log; }
    export function indexOf() { log = ""; return g().indexOf("c", k(1)) + "," + g().lastIndexOf("c", 5) + log; }
    export function replace() { log = ""; return g().replace(k("cd"), "[$&]") + log; }
    export function order() { log = ""; let s = "abc"; const r = s.charAt((s = "xyz", 1)); return r + s; }
    export function wide() { let i = -1; return "abc".charAt(i >>> 0) + "abc".charCodeAt(i >>> 0) + "abc".charAt(1 >>> 0) + "abc".at(1 >>> 0) + "abc".codePointAt(2 >>> 0); }
    export function length() { log = ""; return g().padStart(k(8), "-") + log; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("effects.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: a step as the index, a call as the receiver and as the positions, one and two
  /// positions, a negative position, a needle read again by <c>$&amp;</c>, an argument that assigns the receiver's variable,
  /// a length read of a receiver with an effect; an index of 2^31 or more, which is a <c>u32</c>. The log of the calls shows each ran once, in order.
  /// </summary>
  [TestCase("charAt", "xy1223")]
  [TestCase("receiver", "cNaNg2g9")]
  [TestCase("at", "fg-1")]
  [TestCase("substring", "bcddefg41g3")]
  [TestCase("slice", "decdefg-3-1g2")]
  [TestCase("substr", "cdbcdefg-42g1")]
  [TestCase("indexOf", "2,2g1g")]
  [TestCase("replace", "ab[cd]efgcd")]
  [TestCase("order", "bxyz")]
  [TestCase("length", "--abcdefg8")]
  [TestCase("wide", "NaNbb99")]
  // The compiled class keeps the log in a static field, which cases running side by side would share.
  [NonParallelizable]
  public void Effects_RunOnceInOrder(string function, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, []), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, []), Is.EqualTo(expected));
  }

}
