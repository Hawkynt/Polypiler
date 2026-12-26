using System;
using System.Collections.Generic;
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
/// The statements at the top level of a file that are no declaration run once, in source order, as the module loads, whether or
/// not the file has variables of its own (#3710): a script's top level is its program. The expected output is node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTopLevelEffectsTests {

  private static ImportResult Imported(string path, string source) {
    var imported = JavaScriptFrontend.Import(path, source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

  private static string Written(IrModule module) {
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host);
    return host.Output;
  }

  /// <summary>
  /// Happy path and equivalence classes: a call written out, an <c>if</c> and a loop at the top level of a script without
  /// variables of its own, in source order, before and after the declarations of the functions they call.
  /// </summary>
  [Test]
  public void TheStatements_RunInOrder_WithoutGlobals() {
    var imported = Imported("script.js", """
      console.log(String(twice(2)));
      function twice(n) { return n * 2; }
      if (twice(1) === 2) console.log('two');
      for (let i = 0; i < 3; i++) console.log(String(i));
      function unused(n) { return n; }
      """);
    Assert.That(imported.Module!.Initializer, Is.Not.Null);
    Assert.That(Written(imported.Module!), Is.EqualTo("4\ntwo\n0\n1\n2\n"));
  }

  /// <summary>The C# translation runs them as the module loads, as the interpreter does.</summary>
  [Test]
  public void CSharpTranslation_RunsThem() {
    var imported = Imported("module.mjs", """
      export function twice(n) { return n * 2; }
      console.log('loaded');
      """);
    var text = LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("HostStreams.Out("));
    Assert.That(GeneratedCSharp.Compile(text, false).Method("twice").Invoke(null, [2.0]), Is.EqualTo(4.0));
  }

  /// <summary>
  /// Error path: a script whose top level calls a function that throws an Error subclass throws as it loads, with the message
  /// node writes, as node exits 1 with <c>MyErr: boom</c>.
  /// </summary>
  [Test]
  public void AThrowingScript_ThrowsAsItLoads() {
    var imported = Imported("top.js", """
      class MyErr extends Error { constructor(m) { super(m); } }
      function run() { throw new MyErr('boom'); }
      run();
      """);
    Assert.That(imported.Module!.Initializer, Is.Not.Null);
    Assert.That(() => IrInterpreter.InstantiateHosted(imported.Module!, new FixedHost([], new Dictionary<string, string>())),
      Throws.Exception.With.Message.Contains("boom"));
  }

  /// <summary>
  /// Equivalence classes left out: a statement that can neither be observed nor throw, and a pure literal of the file's
  /// functions, which defines them. What does something beside them still runs.
  /// </summary>
  [Test]
  public void InertStatements_AndDefinitions_AreLeftOut() {
    var imported = Imported("inert.js", """
      function twice(n) { return n * 2; }
      void twice;
      if (!twice) { }
      if (typeof twice === 'undefined' || twice !== twice) { } else { }
      module.exports = { half(n) { return n / 2; } };
      console.log(String(twice(3)));
      """);
    Assert.That(Written(imported.Module!), Is.EqualTo("6\n"));
    Assert.That(imported.Caveats.Select(caveat => caveat.Id), Does.Not.Contain(JavaScriptFrontend.HostCall));
  }

  /// <summary>
  /// Error path of what may be observed or throw: a name the file declares nowhere (a ReferenceError in node), a member read
  /// (a getter may run), a conversion (valueOf may run) and a definition that also does something run as the module loads
  /// or are refused by name - never left out.
  /// </summary>
  [TestCase("missing;")]
  [TestCase("const o = { x: 1 };\no.x;")]
  [TestCase("const o = { x: 1 };\n+o;")]
  [TestCase("const o = { x: 1 };\no == 1;")]
  [TestCase("(function () { const O = { g(a) { return a; } }; console.log('ran'); })();")]
  public void WhatMayBeObserved_RunsOrIsRefused(string statement) {
    var imported = JavaScriptFrontend.Import("observed.js", "function f(n) { return n; }\n" + statement);
    var errors = imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
    if (imported.Module is null)
      Assert.That(errors.Select(diagnostic => diagnostic.Code), Is.Not.Empty.And.All.EqualTo("PLY1102"));
    else
      Assert.That(imported.Module.Initializer, Is.Not.Null);
  }

  /// <summary>
  /// A call of a name the file declares nowhere hands what it defines to a host the translation has none of: it is left out,
  /// and a caveat names each such call and its line, a long one cut short.
  /// </summary>
  [Test]
  public void HostCalls_AreLeftOut_AndNamed() {
    var imported = Imported("hosted.js", """
      function twice(n) { return n * 2; }
      Register(twice);
      RegisterAlgorithm(twice, 'a name long enough that the caveat shows only its start');
      console.log(String(twice(3)));
      """);
    Assert.That(Written(imported.Module!), Is.EqualTo("6\n"));
    Assert.That(imported.Caveats.Single(caveat => caveat.Id == JavaScriptFrontend.HostCall).Description, Does.EndWith(
      "left to the host and does not run in the translation: Register(twice) at line 2, "
      + "RegisterAlgorithm(twice, 'a name long enough that the cav... at line 3"));
  }

  /// <summary>
  /// A store at the top level runs as the module loads, as it would in a function: into an element of a list and a field of
  /// an object of a class of the file. Node writes 11. One into an object literal after it is built is refused by name, in a
  /// function as at the top level.
  /// </summary>
  [Test]
  public void AStoreAtTheTopLevel_Runs() {
    var imported = Imported("stores.js", """
      function f(n) { return n + 1; }
      class Box { constructor() { this.side = 1; } }
      const T = [1, 2];
      T[0] = 5;
      const b = new Box();
      b.side = 2;
      b.side++;
      console.log(String(f(T[0] + b.side + T[1])));
      """);
    Assert.That(Written(imported.Module!), Is.EqualTo("11\n"));
    Assert.That(JavaScriptFrontend.Import("literal.js", "function f(n) { return n; }\nconst O = { C: 1 };\nO.C = 2;").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'an object literal written after it is built (O.C)' is not supported yet"));
  }

  /// <summary>Boundary: a file whose top level only runs, with no function of its own, is refused by name as a file without one.</summary>
  [Test]
  public void AFileOfStatementsAlone_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("only.js", "console.log('x');").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("'a file without a function' is not supported yet"));

  /// <summary>Boundary: a file of declarations alone has no initializer, with or without variables.</summary>
  [TestCase("export function f(n) { return n + 1; }")]
  [TestCase("let count = 0;\nexport function f(n) { count += n; return count; }")]
  public void DeclarationsAlone_HaveNoInitializer(string source)
    => Assert.That(Imported("plain.mjs", source).Module!.Initializer, Is.Null);

  /// <summary>Error path: a statement at the top level the subset does not have is refused by name, never dropped.</summary>
  [Test]
  public void AStatementTheSubsetLacks_IsRefusedByName() {
    var diagnostics = JavaScriptFrontend.Import("refused.js", """
      function f(m) { return m; }
      with (Math) { max(1, 2); }
      """).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
    Assert.That(diagnostics, Is.Not.Empty);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Has.All.EqualTo("PLY1102"));
  }

}
