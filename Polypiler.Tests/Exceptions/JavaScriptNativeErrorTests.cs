using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Exceptions;

/// <summary>
/// <c>new RangeError</c> and <c>new TypeError</c> (#2499): each constructs the exception of the IR library the class stands for,
/// with no argument, the message, or the message and <c>{ cause }</c>, which <c>catch</c>, <c>instanceof</c> and <c>e.message</c>
/// see as JavaScript does. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptNativeErrorTests {

  private const string Source = """
    function check(n) {
      if (n < 0) throw new RangeError('negative');
      if (n === 0) throw new TypeError('zero');
      if (n === 1) throw new RangeError();
      if (n === 2) throw new TypeError('two', { cause: new Error('inner') });
      return n * 2;
    }
    export function kind(n) {
      try { return check(n); }
      catch (e) {
        if (e instanceof RangeError) return -1;
        if (e instanceof TypeError) return -2;
        return -3;
      }
    }
    export function isError(n) { try { check(n); return 0; } catch (e) { return e instanceof Error ? 1 : 2; } }
    export function message(n) { try { check(n); return 'none'; } catch (e) { return e.message; } }
    export function cause(n) { try { check(n); return 'none'; } catch (e) { return e.cause ? e.cause.message : 'no cause'; } }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("errors.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: a RangeError and a TypeError caught by <c>instanceof</c> their own class and not the other,
  /// both by <c>instanceof Error</c>, and a value returned where nothing is thrown.
  /// </summary>
  [TestCase("kind", -1.0, -1.0)]
  [TestCase("kind", 0.0, -2.0)]
  [TestCase("kind", 1.0, -1.0)]
  [TestCase("kind", 2.0, -2.0)]
  [TestCase("kind", 3.0, 6.0)]
  [TestCase("isError", -1.0, 1.0)]
  [TestCase("isError", 0.0, 1.0)]
  [TestCase("isError", 3.0, 0.0)]
  public void NativeError_IsCaughtByItsClass(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Boundaries: a message, none, and a message with a cause, whose message the catch reads.</summary>
  [TestCase("message", -1.0, "negative")]
  [TestCase("message", 0.0, "zero")]
  [TestCase("message", 1.0, "")]
  [TestCase("message", 2.0, "two")]
  [TestCase("cause", -1.0, "no cause")]
  [TestCase("cause", 2.0, "inner")]
  public void NativeError_HasItsMessageAndCause(string function, double argument, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, [argument]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>Error path: arguments other than a message and <c>{ cause }</c> are refused by name, for a RangeError as for an Error.</summary>
  [Test]
  public void NativeError_OfOtherArguments_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("m.mjs", "export function f() { throw new RangeError('a', 'b'); }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("the arguments of an Error"));

}
