using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Python;

/// <summary>
/// The initializer of a module in CPython (#1788): the top-level code of a JavaScript module and the
/// static initializer of a lifted JVM class run once, when the generated module is imported, after every
/// global has its first value. A sequence of calls on one import has the outcomes the interpreter gives
/// for the same sequence on one instance of the module, and an initializer that throws fails the import.
/// </summary>
[TestFixture, Layer("pyperl")]
[Category("EndToEnd")]
public sealed class PythonModuleInitializerTests {

  /// <summary>The JavaScript sources: what the top level does, the calls made on one import and their outcomes.</summary>
  public static IEnumerable<TestCaseData> JavaScript() {
    yield return new TestCaseData("""
      let total = 0;
      function add(n) { total += n; return total; }
      add(5);
      export function main() { return add(1); }
      """, new[] { "6", "7" }).SetName("TopLevelCall_ChangesAGlobal");
    yield return new TestCaseData("""
      /** @param {number} x @returns {number} */
      function twice(x) { return x * 2; }
      /** @param {number} x @returns {number} */
      function thrice(x) { return x * 3; }
      let chosen = 0;
      /** @param {number} which */
      function register(which) { chosen = which; }
      register(3);
      export function main() { return chosen === 3 ? thrice(7) : twice(7); }
      """, new[] { "21", "21" }).SetName("TopLevelCode_RegistersAFunction");
    yield return new TestCaseData("""
      export function main() { return count; }
      let count = 1;
      count += 2;
      const step = 4;
      count += step;
      """, new[] { "7", "7" }).SetName("TopLevelCode_ReadsAGlobalDeclaredAfterItsFirstStatement");
  }

  [TestCaseSource(nameof(JavaScript))]
  [RequiresToolchain("python")]
  public async Task JavaScriptTopLevel_RunsOnceOnImport(string source, string[] expected) {
    var module = JavaScriptFrontend.Import("init.js", source).Module;
    Assert.That(module, Is.Not.Null);
    Assert.That(module!.Initializer, Is.Not.Null, "the source has top-level code");
    await Compare(module, expected);
  }

  /// <summary>A JVM class with a static initializer: the JavaScript module of the first case built by the JVM backend and lifted back.</summary>
  [Test]
  [RequiresToolchain("python")]
  public async Task JvmStaticInitializer_RunsOnceOnImport() {
    var source = JavaScriptFrontend.Import("Init.js", """
      let total = 0;
      function add(n) { total += n; return total; }
      add(5);
      export function main() { return add(1); }
      """).Module!;
    var legalized = JvmEmitter.Legalize(Optimizer.Run(source, new OptimizerOptions { Target = RuleTarget.Neutral }).Module, () => PrecomputedImplementations.Module);
    var file = JvmEmitter.Emit(legalized).Single();
    var lifted = JvmFrontend.Import(file.Path, file.BinaryContent!);
    Assert.That(lifted.Diagnostics, Is.Empty, string.Join("; ", lifted.Diagnostics));
    Assert.That(lifted.Module!.Initializer, Is.Not.Null, "the class has a static initializer");
    await Compare(lifted.Module, ["6", "7"]);
  }

  /// <summary>Top-level code that throws: node fails to load the module, and so does CPython to import it. The module has a global, without which the frontend reads no top-level code.</summary>
  [Test]
  [RequiresToolchain("python")]
  public async Task ThrowingTopLevel_FailsTheImport() {
    var module = JavaScriptFrontend.Import("init.js", """
      let loaded = 0;
      export function main() { return loaded; }
      loaded = 1;
      throw new Error("x");
      """).Module!;
    Assert.That(() => IrInterpreter.Instantiate(module).Call("main"), Throws.InstanceOf<IrException>());
    var translated = PythonFixtures.Translate(module);
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    var (exitCode, _, stderr) = await PythonDriver.RunAsync(new Dictionary<string, string> {
      ["generated.py"] = translated.Source!,
      ["run.py"] = "import generated\nprint(generated.main())\n"
    }, "run.py");
    Assert.That(exitCode, Is.Not.Zero, stderr);
    Assert.That(stderr, Does.Contain("Traceback"));
  }

  /// <summary>Calls <c>main</c> twice on one import and on one instance of the module, and compares both with the outcomes given.</summary>
  private static async Task Compare(IrModule module, string[] expected) {
    var instance = IrInterpreter.Instantiate(module);
    var interpreted = expected.Select(_ => PrototypeFixture.Show(instance.Call("main"))).ToList();
    Assert.That(interpreted, Is.EqualTo(expected), "the interpreter");
    var translated = PythonFixtures.Translate(module);
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    var main = translated.Names!["main"];
    var outcomes = await PythonDriver.OutcomesAsync(translated.Source!, [.. expected.Select(_ => new PrototypeCall(main, []))]);
    Assert.That(outcomes, Is.EqualTo(expected), translated.Source);
  }

}
