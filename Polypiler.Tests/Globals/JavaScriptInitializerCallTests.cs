using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// An initializer may call a function that reads or writes variables of the module declared before it (#2652), as
/// <c>block/kalyna.js</c> builds its T-tables from <c>SB</c> and <c>MDS</c>: the module evaluates its declarations in source order
/// (ECMA-262 §16.2), and the module's initializer assigns the variable there (#2641). One that reaches the variable itself or one
/// declared after it stays refused, where JavaScript throws a ReferenceError. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptInitializerCallTests {

  private const string Tables = """
    let SB = [3, 1, 4, 1];
    /** @returns {number[]} */
    function build() { const t = []; for (let i = 0; i < SB.length; i++) t.push(SB[i] * 2 + 1); return t; }
    function twice() { return build(); }
    const T = twice();
    /** @param {number} i @returns {number} */
    export function f(i) { return T[i] * 10 + T.length; }
    """;

  private const string Counted = """
    let calls = 0;
    /** @returns {number} */
    function h() { calls = calls + 1; return calls * 7; }
    const K = h();
    const W = 'w' + h();
    /** @param {number} i @returns {number} */
    export function f(i) { return K * 1000 + W.length * 100 + calls * 10 + i; }
    """;

  private const string Made = """
    const T1 = [1, 2];
    const T2 = [3, 4];
    function For(l) { return l === 1 ? T1 : T2; }
    class A { /** @param {int32} l */ constructor(l) { /** @type {int32[]} */ this.t = For(l); } }
    class B extends A { /** @param {int32} l */ constructor(l) { super(l); /** @type {int32} */ this.u = l + 4; } }
    function Make(l) { return new B(l); }
    const X = Make(1);
    const Y = Make(2);
    function Sum() { return X.t[0] + Y.t[1] + Y.u; }
    const S = Sum();
    /** @param {number} i @returns {number} */
    export function f(i) { return X.t[i] * 1000 + Y.t[i] * 100 + S; }
    """;

  private const string Field = """
    const T1 = [1, 2];
    function For() { return T1; }
    class B { t = For(); }
    function Make() { return new B(); }
    const X = Make();
    /** @param {number} i @returns {number} */
    export function f(i) { return X.t[i]; }
    """;

  private const string Virtual = "class A { constructor() { /** @type {int32} */ this.v = this.g(); } /** @returns {int32} */ g() { return 1; } }\n";

  private static System.Collections.Generic.IEnumerable<string> Refusals(string source)
    => JavaScriptFrontend.Import("calls.mjs", source, null).Diagnostics.Select(diagnostic => diagnostic.Message);

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("calls.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, double i) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, "f", [i]));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [i])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path: a list built through two calls from an earlier table is given its value when the module loads.</summary>
  [TestCase(0.0, 74.0)]
  [TestCase(2.0, 94.0)]
  [TestCase(3.0, 34.0)]
  public void AListBuiltFromAnEarlierTable_IsAssignedWhenTheModuleLoads(double i, double node) {
    var module = Imported(Tables);
    Assert.That(module.Functions.Single(function => function.Name == module.Initializer).Body.Statements.OfType<IrGlobalAssign>().Select(assign => assign.Global.Name), Is.EqualTo(new[] { "T" }));
    Assert.That(Run(module, i), Is.EqualTo(node));
  }

  /// <summary>Equivalence classes and boundary: a number and a string whose calls read and write the same earlier variable, which keeps both writes.</summary>
  [TestCase(0.0, 7320.0)]
  [TestCase(5.0, 7325.0)]
  public void CallsThatWriteAnEarlierVariable_RunInSourceOrder(double i, double node)
    => Assert.That(Run(Imported(Counted), i), Is.EqualTo(node));

  /// <summary>Error path: a call that reads the variable it initializes stays refused.</summary>
  [Test]
  public void ACallThatReadsTheVariableItself_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("calls.mjs", "/** @returns {number} */\nfunction own() { return X + 1; }\nconst X = own();\nexport function f() { return X; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("an initializer that calls own, which reads or writes a variable of the module"));

  /// <summary>
  /// Happy path, boundaries and equivalence classes (#3839): objects made by a call whose constructor, through the one of its base
  /// class, reads tables declared before them - as faest makes BYTE_OPS_128 with MakeByteOps - and a call that reads those objects,
  /// declared right before it, are assigned when the module loads, in source order.
  /// </summary>
  [TestCase(0.0, 1311.0)]
  [TestCase(1.0, 2411.0)]
  public void ObjectsMadeByACallFromEarlierTables_AreAssignedWhenTheModuleLoads(double i, double node) {
    var module = Imported(Made);
    Assert.That(module.Functions.Single(function => function.Name == module.Initializer).Body.Statements.OfType<IrGlobalAssign>().Select(assign => assign.Global.Name),
      Is.EqualTo(new[] { "X", "Y", "S" }));
    Assert.That(Run(module, i), Is.EqualTo(node));
    var script = LegalizedJavaScript.Emit(module, JavaScriptProfile.Default).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(script, JavaScriptProfile.Default), Is.Empty, script);
  }

  /// <summary>Equivalence class (#3839): the value of a field declaration, which the constructor stores, calls the function that reads the table.</summary>
  [TestCase(0.0, 1.0)]
  [TestCase(1.0, 2.0)]
  public void AnObjectWhoseFieldDeclarationReadsAnEarlierTable_IsAssignedWhenTheModuleLoads(double i, double node)
    => Assert.That(Run(Imported(Field), i), Is.EqualTo(node));

  /// <summary>
  /// Error paths (#3839): a constructor the initializer reaches - through a call or directly with new - that reads a variable declared
  /// after it, or the variable itself, stays refused, where JavaScript throws a ReferenceError.
  /// </summary>
  [TestCase("function For() { return T1; }\nclass B { constructor() { /** @type {int32[]} */ this.t = For(); } }\nfunction Make() { return new B(); }\nconst X = Make();\nlet T1 = [1, 2];\nexport function f() { return X.t[1]; }\n", "Make")]
  [TestCase("class B { constructor() { /** @type {int32} */ this.v = X === undefined ? 1 : 2; } }\nfunction Make() { return new B(); }\nconst X = Make();\nexport function f() { return X.v; }\n", "Make")]
  [TestCase("class B { constructor() { /** @type {int32} */ this.v = 2; } /** @returns {int32} */ g() { return L[0]; } }\nconst O = new B();\nconst X = O.g();\nlet L = [5];\nexport function f() { return X; }\n", "B.g")]
  [TestCase("class B { /** @param {int32} l */ constructor(l) { /** @type {int32} */ this.v = L[l]; } }\nconst X = new B(0);\nlet L = [5];\nexport function f() { return X.v; }\n", "the constructor of B")]
  public void AConstructorThatReadsALaterVariable_IsRefused(string source, string function)
    => Assert.That(JavaScriptFrontend.Import("calls.mjs", source, null).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains($"an initializer that calls {function}, which reads or writes a variable of the module"));

  /// <summary>
  /// Error paths (#3839): the method a constructor calls is the one of the class of the object, so an override that reads a variable
  /// declared after the initializer - itself or through a call - refuses it, where JavaScript throws a ReferenceError.
  /// </summary>
  [TestCase("function Make() { return new C(); }\nconst X = Make();\n", "L[0]", "Make")]
  [TestCase("const X = new C();\n", "L[0]", "the constructor of C")]
  [TestCase("function Make() { return new C(); }\nfunction Late() { return L[0]; }\nconst X = Make();\n", "Late()", "Make")]
  public void AnOverrideThatReadsALaterVariable_IsRefused(string made, string read, string function)
    => Assert.That(Refusals($"{Virtual}class C extends A {{ /** @returns {{int32}} */ g() {{ return {read}; }} }}\n{made}let L = [5];\nexport function f() {{ return X.v; }}\n"),
      Has.Some.Contains($"an initializer that calls {function}, which reads or writes a variable of the module"));

  private const string Labels = "class E { constructor() { /** @type {int32} */ this.A = 1; Object.freeze(this); } }\n"
    + "/** @param {int32} l @returns {int32} */ function g(l) { switch (l) { case M.A: return 5; } return 6; }\n"
    + "class B { /** @param {int32} l */ constructor(l) { /** @type {int32} */ this.v = g(l); } }\n"
    + "class D { constructor() { /** @type {int32} */ this.v = this.g(); } /** @returns {int32} */ g() { return 1; } }\n"
    + "class C extends D { /** @returns {int32} */ g() { return g(1); } }\n"
    + "function Make() { return new C(); }\n";

  /// <summary>
  /// Error paths (#3839, #4129): a case label folded to its integer leaves no trace in the function, yet a constructor or an override
  /// the initializer runs reads the object of the label, which the module declares after it.
  /// </summary>
  [TestCase("new B(1)", "the constructor of B")]
  [TestCase("new C()", "the constructor of C")]
  [TestCase("Make()", "Make")]
  public void AConstructorThatReadsALaterLabel_IsRefused(string made, string function)
    => Assert.That(Refusals($"{Labels}const X = {made};\nconst M = new E();\nexport function f() {{ return X.v; }}\n"),
      Has.Some.Contains($"an initializer that calls {function}, which reads or writes a variable of the module"));

  /// <summary>Boundary (#3839, #4129): the same objects made right after the object of the label.</summary>
  [TestCase("new B(1)", 0.0, 5.0)]
  [TestCase("new B(2)", 0.0, 6.0)]
  [TestCase("new C()", 1.0, 6.0)]
  [TestCase("Make()", 2.0, 7.0)]
  public void AConstructorThatReadsAnEarlierLabel_Imports(string made, double i, double node)
    => Assert.That(Run(Imported($"{Labels}const M = new E();\nconst X = {made};\n/** @param {{number}} i @returns {{number}} */\nexport function f(i) {{ return X.v + i; }}\n"), i), Is.EqualTo(node));

  /// <summary>Equivalence class (#3839): an override that reads a variable declared before the initializer, whose value then the object keeps.</summary>
  [TestCase(0.0, 23.0)]
  [TestCase(4.0, 27.0)]
  public void AnOverrideThatReadsAnEarlierVariable_IsAssignedWhenTheModuleLoads(double i, double node)
    => Assert.That(Run(Imported($"let k = 2;\n{Virtual}class C extends A {{ /** @returns {{int32}} */ g() {{ return k; }} }}\nfunction Make() {{ return new C(); }}\nconst X = Make();\nk = 3;\n"
      + "/** @param {number} i @returns {number} */\nexport function f(i) { return X.v * 10 + k + i; }\n"), i), Is.EqualTo(node));

  /// <summary>
  /// Error paths (#3839): a class is in its temporal dead zone until the module reaches its declaration, so an initializer that runs
  /// a function that makes an object of a later class, or calls a static method of one, is refused.
  /// </summary>
  [TestCase("let k = 2;\nfunction Make() { return new B(); }\nconst X = Make().v;\nclass B { constructor() { /** @type {int32} */ this.v = k; } }\n")]
  [TestCase("function Make() { return new B().v; }\nconst X = Make();\nclass B { constructor() { /** @type {int32} */ this.v = 4; } }\n")]
  [TestCase("let k = 2;\nfunction Make() { return B.make(); }\nconst X = Make();\nclass B { static make() { return k; } }\n")]
  [TestCase("const X = B.make();\nclass B { static make() { return 4; } }\n")]
  public void AFunctionThatUsesALaterClass_IsRefused(string source)
    => Assert.That(Refusals(source + "export function f() { return X; }\n"), Has.Some.Contains("a use of B, a class the module declares after X"));

  /// <summary>Boundary (#3839): the class made for the rows of a table of tuples (#2843) is none of the source, so the table makes its objects.</summary>
  [TestCase(0.0, 19.0)]
  [TestCase(1.0, 28.0)]
  public void ATableOfTuplesBesideAComputedVariable_IsAssignedWhenTheModuleLoads(double i, double node)
    => Assert.That(Run(Imported("let k = 2;\nfunction g() { return k * 4; }\nconst X = g();\nconst T = [['a', 1], ['b', k]];\nk = 3;\n"
      + "/** @param {int32} i @returns {number} */\nexport function f(i) { return T[i][1] * 10 + T[i][0].length + X - i * 1; }\n"), i), Is.EqualTo(node));

  /// <summary>Boundary (#3839): a constructor function is hoisted, so a call may make its object before the module reaches it.</summary>
  [TestCase(0.0, 65.0)]
  [TestCase(4.0, 69.0)]
  public void AConstructorFunctionDeclaredLater_IsMadeWhenTheModuleLoads(double i, double node)
    => Assert.That(Run(Imported("let k = 2;\nfunction Make() { return new P(3); }\nconst X = Make();\n/** @constructor @param {int32} a */\nfunction P(a) { /** @type {int32} */ this.v = a * k; }\nk = 5;\n"
      + "/** @param {number} i @returns {number} */\nexport function f(i) { return X.v * 10 + k + i; }\n"), i), Is.EqualTo(node));

  /// <summary>Error path: GlobalsReached refuses no module.</summary>
  [Test]
  public void GlobalsReached_RefusesNoModule()
    => Assert.That(() => IrVerifier.GlobalsReached(null!), Throws.ArgumentNullException);
}
