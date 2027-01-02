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
  /// Error path: a function of the language or a timer is no host the file registers with, and an argument that calls, stores or
  /// counts does something itself: node runs each of them, so none is left out - it is refused by name.
  /// </summary>
  [TestCase("Number(run());")]
  [TestCase("BigInt('x');")]
  [TestCase("setTimeout(run, 0);")]
  [TestCase("Register(run());")]
  [TestCase("let count = 0; Register(count = 5);")]
  [TestCase("let count = 0; Register(count++);")]
  [TestCase("Register([run()]);")]
  public void CallsThatDoSomethingThemselves_AreNoHostCalls(string statement) {
    var imported = JavaScriptFrontend.Import("called.js", "function run() {\nconsole.log('ran'); return 5; }\n" + statement);
    Assert.That(imported.Caveats.Select(caveat => caveat.Id), Does.Not.Contain(JavaScriptFrontend.HostCall));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => (diagnostic.Code, diagnostic.Line)),
      Has.Some.EqualTo(("PLY1102", 3)));
  }

  /// <summary>Happy path: a conversion of the language around a call runs the call; it was left out as a host's. Node writes ran.</summary>
  [Test]
  public void AConversionAroundACall_RunsTheCall()
    => Assert.That(Written(Imported("converted.js", "function run() { console.log('ran'); return 5; }\nString(run());").Module!), Is.EqualTo("ran\n"));

  /// <summary>Equivalence class: what a host call is handed - a function written there, an object, a literal of names - does nothing by itself.</summary>
  [TestCase("Register(() => twice(2));")]
  [TestCase("Register({ twice, size: -1 }, [1, 2]);")]
  [TestCase("Register(new Box());")]
  public void HostCalls_MayBeHandedWhatDoesNothing(string statement) {
    var imported = Imported("handed.js", "class Box { constructor() { this.side = 1; } }\nfunction twice(n) { return n * 2; }\n" + statement);
    Assert.That(imported.Caveats.Select(caveat => caveat.Id), Does.Contain(JavaScriptFrontend.HostCall));
  }

  /// <summary>
  /// Boundary: a name read before its <c>const</c>, <c>let</c> or <c>class</c> is a ReferenceError in node, so the statement is
  /// not left out; after it, and for a function or a <c>var</c>, which are there from the start, it does nothing.
  /// </summary>
  [TestCase("if (!later) { }\nconst later = 1;", false)]
  [TestCase("void later;\nlet later = 1;", false)]
  [TestCase("void later;\nclass later { }", false)]
  [TestCase("const later = 1;\nif (!later) { }", true)]
  [TestCase("void later;\nvar later = 1;", true)]
  [TestCase("void later;\nfunction later() { return 1; }", true)]
  public void ANameReadBeforeItIsDeclared_IsNotLeftOut(string statements, bool leftOut) {
    var imported = JavaScriptFrontend.Import("early.js", "function f(n) { return n; }\n" + statements);
    var refused = imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    Assert.That(!refused && imported.Module!.Initializer is null, Is.EqualTo(leftOut), string.Join("; ", imported.Diagnostics));
  }

  /// <summary>Error path: a name the file imports is declared, so a call of it is no host's; a module the translation does not link is refused by name.</summary>
  [TestCase("import { g } from './lib.mjs';\ng(1);")]
  [TestCase("import g from './lib.mjs';\ng(1);")]
  [TestCase("import * as g from './lib.mjs';\ng(1);")]
  public void ACallOfAnImportedName_IsNoHostCall(string source) {
    var imported = JavaScriptFrontend.Import("importing.mjs", source + "\nexport function f(n) { return n; }");
    Assert.That(imported.Caveats.Select(caveat => caveat.Id), Does.Not.Contain(JavaScriptFrontend.HostCall));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Code), Has.Some.EqualTo("PLY1102"));
  }

  /// <summary>
  /// An export of names the file has declared by then only hands them out: in a file imported alone, which no link takes the export
  /// of (#4161), it is left out. One of a name that has no value yet or is declared nowhere throws in node, one that calls runs the
  /// call, and a <c>module</c> or <c>exports</c> the file declares is an object of its own: none of these is left out.
  /// </summary>
  [TestCase("module.exports = { f };", true)]
  [TestCase("module.exports = f;", true)]
  [TestCase("module.exports.f = f;", true)]
  [TestCase("exports.f = f;", true)]
  [TestCase("exports.f = exports.g = f;", true)]
  [TestCase("module.exports = Object.freeze({ f });", true)]
  [TestCase("if (typeof module !== 'undefined' && module.exports) module.exports = { f };", true)]
  [TestCase("if (typeof module !== 'undefined') { module.exports = { f }; }", true)]
  [TestCase("const late = 1;\nmodule.exports = { f, late };", true)]
  [TestCase("module.exports = { f, late };\nconst late = 1;", false)]
  [TestCase("module.exports = { f, missing };", false)]
  [TestCase("module.exports = { f, two: f(2) };", false)]
  [TestCase("module.exports.a.b = f;", false)]
  [TestCase("module.other = f;", false)]
  [TestCase("class Box { constructor() { this.f = 1; } }\nconst exports = new Box();\nexports.f = 2;", false)]
  public void AnExportOfNames_IsLeftOut(string statements, bool leftOut) {
    var imported = JavaScriptFrontend.Import("alone.js", "function f(n) { return n; }\n" + statements);
    var refused = imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    Assert.That(!refused && imported.Module!.Initializer is null, Is.EqualTo(leftOut), string.Join("; ", imported.Diagnostics));
  }

  /// <summary>Freezing a literal nothing reads does nothing; freezing what the file calls for runs or is refused.</summary>
  [TestCase("const D = Object.freeze({ A: 'a' });", true)]
  [TestCase("Object.freeze([1, 2]);", true)]
  [TestCase("const D = Object.freeze({ A: missing });", false)]
  [TestCase("const D = Object.freeze({ A: 'a' });\nconsole.log(D.A);", false)]
  public void AFrozenLiteral_IsLeftOutWhereNothingReadsIt(string statements, bool leftOut) {
    var imported = JavaScriptFrontend.Import("frozen.js", "function f(n) { return n; }\n" + statements);
    var refused = imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    Assert.That(!refused && imported.Module!.Initializer is null, Is.EqualTo(leftOut), string.Join("; ", imported.Diagnostics));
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
