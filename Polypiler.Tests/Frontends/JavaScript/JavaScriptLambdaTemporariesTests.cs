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
/// The temporaries of a nested function are its own (#3825): <c>log[n] = v + log[(n + 5) % 6]</c> evaluates the index of the
/// read once, through a temporary the lambda declares at its start, not the function around it. A function declaration, which is
/// hoisted, and an arrow import alike, and the function around keeps its own temporaries. So does an arrow called at once, as
/// faest builds its vectors (#3833): <c>v[v.length - 1].a = 7</c> in it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptLambdaTemporariesTests {

  private const string Head = """
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const log = [0, 0, 0, 0, 0, 0];
      let n = 0;

    """;

  [TestCase("function f(v) { log[n] = v + log[(n + 5) % 6]; return 1; }\nreturn f(k) + log[0];", 4, TestName = "AFunctionDeclarationsTemporary_IsItsOwn")]
  [TestCase("const f = (v) => { log[n] = v + log[(n + 5) % 6]; return 1; };\nreturn f(k) + log[0];", 4, TestName = "AnArrowsTemporary_IsItsOwn")]
  [TestCase("const r = f(k);\nfunction f(v) { log[n] = v + log[(n + 5) % 6]; n = (n + 1) % 6; return 1; }\nreturn r + f(k + 1) + log[0] + log[1];", 12,
    TestName = "AFunctionDeclarationCalledBeforeItsLine_KeepsItsTemporary")]
  [TestCase("function f(v) { log[n] = v + 1; return 1; }\nreturn f(k) + log[0];", 5, TestName = "AFunctionDeclarationWithoutATemporary_ImportsAsBefore")]
  [TestCase("function f(v) { log[n] = v + log[(n + 5) % 6]; n = n + 1; return 1; }\nlog[n] = k + log[(n + 1) % 6];\nreturn f(k) + log[0] + log[1];", 4,
    TestName = "TheFunctionAround_KeepsItsOwnTemporary")]
  [TestCase("function f(v) { const g = (w) => { log[n] = w + log[(n + 5) % 6]; return 2; }; log[1] = v + log[(n + 3) % 6]; return g(v) + 1; }\nreturn f(k) + log[0] + log[1];", 9,
    TestName = "AnArrowInAFunctionDeclaration_EachKeepsItsTemporary")]
  public void ANestedFunctionsTemporaries_AreDeclaredInIt(string body, int expected) {
    var imported = JavaScriptFrontend.Import("temporaries.mjs", Head + body + "\n}\n");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [3])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [3])), Is.EqualTo(expected));
  }

  private const string AtOnce = """
    class P { constructor(a) { this.a = a; } }
    class H { constructor() { /** @type {P[]} */ this.items = (() => { const v = []; v.push(new P(1)); v.push(new P(2)); v[v.length - 1].a = 7; return v; })(); } }
    export function inConstructor() { const h = new H(); return h.items[1].a; }
    export function inFunction() { const items = (() => { const v = []; v.push(new P(1)); v.push(new P(2)); v[v.length - 1].a = 7; return v; })(); return items[1].a * 10 + items[0].a; }
    export function firstElement() { const items = (() => { const v = []; v.push(new P(1)); v.push(new P(2)); v[0].a = 7; return v; })(); return items[0].a * 10 + items[1].a; }
    export function numberElement() { const items = (() => { const v = [1, 2]; v[v.length - 1] = 7; return v; })(); return items[1]; }
    export function calledLater() { const g = () => { const v = [new P(1), new P(2)]; v[v.length - 1].a = 7; return v; }; return g()[1].a; }
    /** @param {int32} k @returns {int32} */
    export function declaredLater(k) {
      /** @type {int32[]} */
      const log = [0, 0, 0, 0, 0, 2];
      let n = 0;
      const r = f(k) + log[0];
      function f(v) { log[n] = v + log[(n + 5) % 6]; return 1; }
      return r;
    }
    """;

  [TestCase("inConstructor", new object[0], 7, TestName = "AnArrowCalledAtOnceInAConstructor_KeepsItsTemporary")]
  [TestCase("inFunction", new object[0], 71, TestName = "AnArrowCalledAtOnceInAFunction_KeepsItsTemporary")]
  [TestCase("firstElement", new object[0], 72, TestName = "AnArrowCalledAtOnceStoringTheFirstElement_NeedsNoTemporary")]
  [TestCase("numberElement", new object[0], 7, TestName = "AnArrowCalledAtOnceStoringANumberElement_ImportsAsBefore")]
  [TestCase("calledLater", new object[0], 7, TestName = "AnArrowStoringThroughTheLastElement_KeepsItsTemporary")]
  [TestCase("declaredLater", new object[] { 3 }, 6, TestName = "AFunctionDeclarationReadingAnElementBeforeItsLine_KeepsItsTemporary")]
  public void AnArrowCalledAtOnce_KeepsItsTemporaries(string function, object[] arguments, int expected) {
    var imported = JavaScriptFrontend.Import("at-once.mjs", AtOnce);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, arguments)), Is.EqualTo(expected), text);
  }

}
