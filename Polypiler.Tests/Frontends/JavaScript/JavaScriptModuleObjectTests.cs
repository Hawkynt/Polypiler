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
/// A top-level <c>var</c> or <c>let</c> made with <c>new</c> (#2506): one no function names is a local of the module's initializer,
/// which makes the object when the module loads, as a <c>const</c> of one is - wake.js registers its algorithms this way; one a
/// function reads is a variable of the module, which the module's initializer makes when it loads (#2752). The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptModuleObjectTests {

  private const string Source = """
    class Foo { constructor(n) { this.name = 'foo' + n; } }
    var inst = new Foo(1);
    let other = new Foo(22);
    const reg = [];
    reg.push(inst.name);
    reg.push(other.name);
    var table = new Uint8Array(4);
    table[1] = 7;
    export function count() { return reg.length; }
    export function total() { return reg[0].length * 10 + reg[1].length + table[1] * 100; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("objects.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a <c>var</c> and a <c>let</c> made with <c>new</c> read by the top level, and a
  /// typed array made with <c>new</c> that a function reads, which stays a variable of the module.
  /// </summary>
  [TestCase("count", 2.0)]
  [TestCase("total", 745.0)]
  public void ObjectOfTheTopLevel_IsMadeWhenTheModuleLoads(string function, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: the objects are locals of the initializer, the typed array a global of the module.</summary>
  [Test]
  public void ObjectOfTheTopLevel_IsNoGlobal()
    => Assert.That(_imported.Module!.Globals.Select(global => global.Name), Does.Contain("table").And.Not.Contains("inst").And.Not.Contains("other"));

  /// <summary>Equivalence class: an object made with new that a function reads is made when the module loads.</summary>
  [Test]
  public void ObjectAFunctionReads_IsMadeWhenTheModuleLoads() {
    var imported = JavaScriptFrontend.Import("m.mjs", """
      class Foo { constructor() { this.name = 'foo'; } }
      var inst = new Foo();
      export function f() { return inst.name.length; }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [])), Is.EqualTo(3.0));
  }

}
