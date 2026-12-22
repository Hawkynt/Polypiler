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
/// <c>new Array(n)</c> of strings (#2490): an array of <c>n</c> empty strings, since no string of the IR is undefined; an element never
/// stored reads the empty string, which <c>join</c> writes as it writes undefined. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStringArrayTests {

  private const string Source = """
    export function filled(n) { const parts = new Array(n); for (let i = 0; i < n; i++) parts[i] = (i + 10).toString(16); return parts.join("-") + "|" + parts.length; }
    export function gap(n) { const parts = new Array(3); parts[0] = "a"; parts[2] = "c"; return parts.join(",") + n; }
    export function none(n) { /** @type {string[]} */ const parts = new Array(); return parts.length + n; }
    export function hole(n) { const parts = new Array(2); parts[0] = "x"; return parts[1] + n; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("strings.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path, boundaries and equivalence classes: none, one and three elements filled, one left unstored, <c>new Array()</c>.</summary>
  [TestCase("filled", 0.0, "|0")]
  [TestCase("filled", 1.0, "a|1")]
  [TestCase("filled", 3.0, "a-b-c|3")]
  [TestCase("gap", 1.0, "a,,c1")]
  public void ArrayOfStrings_IsWhatNodeJoins(string function, double argument, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, [argument]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>Boundary: <c>new Array()</c> of strings is empty.</summary>
  [Test]
  public void NoLength_IsEmpty() {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "none", [2.0])), Is.EqualTo(2.0));
    Assert.That(Convert.ToDouble(_compiled.Method("none").Invoke(null, [2.0])), Is.EqualTo(2.0));
  }

  /// <summary>
  /// Error path: an element never stored, read on its own, is the empty string where node reads undefined and writes
  /// "undefined1" - the deviation the caveat js-oob-read names.
  /// </summary>
  [Test]
  public void ElementNeverStored_ReadsTheEmptyString() {
    Assert.That(IrInterpreter.Call(_imported.Module!, "hole", [1.0]), Is.EqualTo("1"));
    Assert.That(_imported.Caveats.Select(caveat => caveat.Id), Does.Contain(JavaScriptFrontend.OutOfRangeAccess));
  }

}
