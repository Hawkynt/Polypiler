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
/// An undeclared parameter of a method of the file, of which a method no Number has is called (<c>k.slice()</c>), takes what the
/// calls of the file pass rather than being a Number as well (#2617). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptObjectMethodParameterTests {

  private const string Source = """
    class M { mac(k) { const c = k.slice(); return c.length; } one(k) { return k.slice(1).length; } two(k) { return k.slice(1, 2).length; } }
    /** @returns {number} */ export function direct() { return new M().mac([1, 2]); }
    /** @returns {number} */ export function held() { const m = new M(); return m.mac([1, 2]) + m.mac([3]) * 10 + m.one([4, 5, 6]) * 100 + m.two([7, 8, 9]) * 1000; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("method.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: slice with none, one and two arguments, a call through new M() and through a
  /// variable; node gives 2 and 1212.
  /// </summary>
  [TestCase("direct", 2.0)]
  [TestCase("held", 1212.0)]
  public void AParameterCopiedWithSlice_TakesTheArraysPassed(string function, double node) {
    var module = Imported(Source);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>Equivalence class: a string passed takes the string's slice; node gives 2.</summary>
  [Test]
  public void AStringPassed_IsSlicedAsAString() {
    var module = Imported("class M { one(k) { return k.slice(1).length; } }\n/** @returns {number} */ export function text() { return new M().one(\"abc\"); }\n");
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "text", [])), Is.EqualTo(2.0));
  }

  /// <summary>Error path: calls that pass a number and an Array leave the parameter both, which stays refused.</summary>
  [Test]
  public void ANumberAndAnArrayPassed_AreRefused() {
    var imported = JavaScriptFrontend.Import("method.mjs", "class M { mac(k) { return k.slice().length; } }\n/** @returns {number} */ export function f() { const m = new M(); return m.mac([1]) + m.mac(5); }\n");
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("'k'", StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
