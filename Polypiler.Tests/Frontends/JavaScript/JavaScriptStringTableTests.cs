using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A const object literal of strings read only with a computed key (#2825), as <c>crypto/rfc3211wrap.js</c> looks a cipher's file
/// up by its name: a lookup of the literal's own keys, undefined for any other. The expected values are node's (22.23.3), except
/// that a name of <c>Object.prototype</c>, which node reads as the prototype's function, throws the TypeError here.
/// </summary>
[TestFixture]
public sealed class JavaScriptStringTableTests {

  private const string Source = """
    /** @param {string} name @returns {string} */
    export function look(name) {
      const paths = { 'DES': '../block/des.js', 'Triple DES': '../block/3des.js', AES: 'aes', '': 'empty', AES: 'aes2' };
      const p = paths[name];
      return p ? p : 'none:' + (p === undefined);
    }
    /** @param {string} name @returns {string} */
    export function guarded(name) {
      const names = { a: 'x' };
      try {
        const found = names[name];
        return found === undefined ? 'undefined' : 'string';
      } catch (e) {
        return 'TypeError';
      }
    }

    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertOutcome(string function, string argument, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, [argument])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, [argument])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: string keys and name keys, a key with a space, the empty key, a key named
  /// twice (the later value), and keys the literal does not name, which read undefined.
  /// </summary>
  [TestCase("DES", "../block/des.js")]
  [TestCase("Triple DES", "../block/3des.js")]
  [TestCase("AES", "aes2")]
  [TestCase("", "empty")]
  [TestCase("x", "none:true")]
  [TestCase("des", "none:true")]
  public void AKey_ReadsItsString(string key, string expected) => AssertOutcome("look", key, expected);

  /// <summary>
  /// Error path: a name of Object.prototype is no key of the table; reading it throws, where node reads the prototype's function
  /// and says "string" here, as a function is not undefined.
  /// </summary>
  [TestCase("a", "string")]
  [TestCase("b", "undefined")]
  [TestCase("toString", "TypeError")]
  [TestCase("constructor", "TypeError")]
  [TestCase("__proto__", "TypeError")]
  public void APrototypeName_Throws(string key, string expected) => AssertOutcome("guarded", key, expected);

  /// <summary>Error paths: a store into the object, a value that is no string, a key that is no string and a prototype name in the literal leave it no table.</summary>
  [TestCase("const t = { a: 'x' }; t[k] = 'y'; return t[k];")]
  [TestCase("const t = { a: 1 }; return t[k];")]
  [TestCase("const t = { a: 'x' }; return t[1];")]
  [TestCase("const t = { toString: 'x' }; return t[k];")]
  [TestCase("let t = { a: 'x' }; return t[k];")]
  public void AnythingButReadsOfStrings_IsRefused(string body) {
    var imported = JavaScriptFrontend.Import("m.mjs", $"/** @param {{string}} k */\nexport function f(k) {{ {body} }}");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Diagnostic>(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
  }
}
