using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Tests.Optimize;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The variables conditions bound are integers on the JVM (#3198), by the pass every backend shares (#3598), whose own
/// tests are <see cref="FloatCountersTests"/>. The oracles are the interpreter on the module before the pass, and java.
/// </summary>
[TestFixture]
public sealed class JvmCountersTests {

  private static IrModule Script(string body) {
    var imported = JavaScriptFrontend.Import("Counted.mjs", $"export function f(n) {{ n = n | 0; {body} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Counted" };
  }

  private static IrFunction Legalized(IrModule module, TargetPassOptions? passes = null)
    => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes).Functions.Single(function => function.Name == "f");

  private static IEnumerable<TestCaseData> Options() {
    yield return new(null, "i64");
    yield return new(TargetPassOptions.Default, "i64");
    yield return new(TargetPassOptions.None, "f64");
    yield return new(new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }, "f64");
    yield return new(new TargetPassOptions { Disabled = new HashSet<string> { "O0500" } }, "i64");
  }

  /// <summary>Test design 1: the pass is a part of O0030 and is switched off with it.</summary>
  [TestCaseSource(nameof(Options))]
  public void TheOptions_SwitchIt(TargetPassOptions? passes, string type) {
    var function = Legalized(Script("let t = 0; let p = 0; while (p < n && t < 99) { t = (t + (p | 0)) | 0; p += 2; } return t;"), passes);
    Assert.That(function.Locals.First(local => local.Name == "p").Type.ToString().ToLowerInvariant(), Is.EqualTo(type));
  }

  /// <summary>Test design 2: a counter in a <c>long</c> steps in a <c>long</c>, where a condition shows an <c>int</c> too.</summary>
  [Test]
  public void ACounterOfALong_StepsInALong() {
    var function = Legalized(Script("let t = 0; for (let p = n - 1; p >= 0 && t < 100000; p -= 1) t = (t * 3 + (p | 0)) | 0; return t;"));
    var steps = IrTree.Nodes(function.Body).OfType<IrBinary>().Where(node => node is { Op: IrBinaryOp.Subtract, Left: IrLocalRef { Local.Name: "p" } }).ToList();
    Assert.That(steps.Select(step => (step.Left.Type, step.Type)), Is.EqualTo(new[] { (IrType.I64, IrType.I64) }));
  }

  /// <summary>Test design 3: the verifier takes the classes, and java gives the values of the interpreter.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/17")]
  [TestCase("jvm/21")]
  public void Java_GivesTheSameValues(string profile) {
    var random = new Random(3198);
    var functions = Enumerable.Range(0, 24).Select(index => new FloatCountersTests.Drawn(random).Module().Functions[0] with { Name = $"f{index}" }).ToList();
    var all = new IrModule("Drawn", functions);
    var calls = functions.SelectMany(function => FloatCountersTests.Arguments.Select(n => (function.Name, n))).ToList();
    var printed = RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(all, () => PrecomputedImplementations.Module), JvmProfile.Parse(profile)), $$"""
      public class Harness {
        interface Body { int run(); }
        static void print(Body body) {
          try { System.out.println(body.run()); } catch (RuntimeException thrown) { System.out.println("thrown"); }
        }
        public static void main(String[] args) {
          {{string.Concat(calls.Select(call => $"print(() -> Drawn.{call.Name}({call.n}, {call.n} / 2.0));\n"))}}
        }
      }
      """).Split('\n');
    Assert.That(printed, Is.EqualTo(calls.Select(call => FloatCountersTests.Called(all, call.Name, call.n, call.n / 2.0) is var value && value.Contains(':') ? "thrown" : value)));
  }
}
