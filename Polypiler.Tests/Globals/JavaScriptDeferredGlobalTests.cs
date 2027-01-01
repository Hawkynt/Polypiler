using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// A variable of the module whose initializer the IR does not take as static - an Array of objects made with <c>new</c>, the
/// length of an array, an Array that lists an element of another - holds an empty value of its type, and the module's
/// initializer gives it its value when the module loads, in source order between the statements of the top level (#2641), as
/// <c>LUXURY_LEVELS</c> of <c>random/ranlux.js</c> and <c>MAX_CHAIN_LENGTH</c> of <c>compression/shoco.js</c>. So is every
/// variable whose initializer reads one given its value so. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptDeferredGlobalTests {

  private const string Levels = """
    class Level { constructor(skip, name) { this.skip = skip; this.name = name; } }
    const LEVELS = [new Level(24, 'low'), new Level(97, 'mid'), new Level(389, 'high')];
    let K = [7, 8];
    const T = [3, 4, 5];
    const N = T.length;
    const PAIR = [T[0], N];
    const COUNT = LEVELS.length * 10;
    /** @param {number} i @returns {number} */
    export function f(i) { return LEVELS[i].skip + LEVELS[i].name.length * 1000 + N * 10000 + PAIR[1] * 100000 + COUNT * 1000000 + K[1] * 100000000; }
    """;

  private const string Ordered = """
    const T = [1, 2, 3];
    for (var i = 0; i < 1; i++) T[i] = 10;
    const N = T.length + T[0];
    T[1] = 20;
    /** @param {number} i @returns {number} */
    export function f(i) { return N * 100 + T[1] + i; }
    """;

  private const string Texts = """
    const T = [1, 2, 3];
    const W = 'k' + T.length;
    const B = T.length > 2;
    /** @param {number} i @returns {number} */
    export function f(i) { return W.length * 100 + (B ? 10 : 0) + i; }
    """;

  private const string Named = """
    function initialize() { return 5; }
    const T = [1, 2];
    const N = T.length;
    /** @param {number} i @returns {number} */
    export function f(i) { return N + initialize() + i; }
    """;

  private const string Alone = """
    class P { constructor(v) { this.v = v; } }
    const L = [new P(4)];
    /** @param {number} i @returns {number} */
    export function f(i) { return L[0].v + i; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("deferred.mjs", source, null);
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

  private static IrGlobal Global(IrModule module, string name) => module.Globals.Single(global => global.Name == name);

  private static IrFunction Initializer(IrModule module) => module.Functions.Single(function => function.Name == module.Initializer);

  /// <summary>
  /// Happy path and equivalence classes: an Array of objects, an array length, a listed Array that reads an element, and a
  /// number that reads a variable given its value so; the static Array after them keeps its initializer.
  /// </summary>
  [TestCase(0.0, 830333024.0)]
  [TestCase(1.0, 830333097.0)]
  [TestCase(2.0, 830334389.0)]
  public void InitializersThatAreNotStatic_AreAssignedWhenTheModuleLoads(double i, double node) {
    var module = Imported(Levels);
    Assert.That(new[] { "LEVELS", "N", "COUNT" }.Select(name => Global(module, name).Initializer is null or IrCollection { Arguments.Count: 0 }), Is.All.True);
    Assert.That(Global(module, "PAIR").Initializer, Is.EqualTo(new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 2))));
    Assert.That(Global(module, "K").Initializer, Is.InstanceOf<IrIntrinsic>());
    Assert.That(Initializer(module).Body.Statements.OfType<IrGlobalAssign>().Select(assign => assign.Global.Name), Is.EqualTo(new[] { "LEVELS", "N", "COUNT" }));
    Assert.That(Run(module, i), Is.EqualTo(node));
  }

  /// <summary>Equivalence class: the statements of the top level run before and after the assignment, in source order, a loop with a hoisted var among them.</summary>
  [TestCase(0.0, 1320.0)]
  [TestCase(1.0, 1321.0)]
  public void TheAssignments_StandBetweenTheStatementsInSourceOrder(double i, double node)
    => Assert.That(Run(Imported(Ordered), i), Is.EqualTo(node));

  /// <summary>Equivalence classes: a string, whose placeholder is the empty string, and a truth value.</summary>
  [TestCase(0.0, 210.0)]
  [TestCase(1.0, 211.0)]
  public void AStringAndATruthValue_AreAssigned(double i, double node) {
    var module = Imported(Texts);
    Assert.That(Global(module, "W").Initializer, Is.EqualTo(new IrStrConst("")));
    Assert.That(Run(module, i), Is.EqualTo(node));
  }

  /// <summary>Boundary: a module without statements of its own gets an initializer named apart from its function initialize.</summary>
  [TestCase(0.0, 7.0)]
  [TestCase(1.0, 8.0)]
  public void AModuleWithoutAnInitializer_GetsOneNamedApart(double i, double node) {
    var module = Imported(Named);
    Assert.That(module.Initializer, Is.EqualTo("initialize1"));
    Assert.That(Run(module, i), Is.EqualTo(node));
  }

  /// <summary>Boundary: the variable is the only one of the module and its initializer the only statement of the function made for it.</summary>
  [TestCase(0.0, 4.0)]
  [TestCase(1.0, 5.0)]
  public void TheOnlyVariable_IsAssignedAlone(double i, double node) {
    var module = Imported(Alone);
    Assert.That(module.Globals.Select(global => global.Name), Is.EqualTo(new[] { "L" }));
    Assert.That(Initializer(module).Body.Statements, Has.Count.EqualTo(1));
    Assert.That(Run(module, i), Is.EqualTo(node));
  }

  /// <summary>
  /// Error path: an Array the module computes otherwise than by listing its elements, of a length that may depend on what the module
  /// ran before, is refused by name: the module's initializer fills an array global, it does not replace it (#2660).
  /// </summary>
  [Test]
  public void AnArrayComputedWhenTheModuleLoads_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("deferred.mjs", "const T = [1, 2, 3];\nlet n = 2;\nconst S = T.slice(0, n);\n/** @param {number} i @returns {number} */\nexport function f(i) { return S[i]; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("an array in the variable S of the module that is computed when the module loads"));

  /// <summary>Error path: an initializer given its value so that calls a function that reads a variable of the module declared after it stays refused (#2652).</summary>
  [Test]
  public void AnAssignedInitializerThatCallsAnImpureFunction_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("deferred.mjs", "function g() { return y; }\nconst T = [1, 2];\nlet x = T.length + g();\nlet y = 1;\n/** @returns {number} */\nexport function f() { return x; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("an initializer that calls g, which reads or writes a variable of the module"));
}
