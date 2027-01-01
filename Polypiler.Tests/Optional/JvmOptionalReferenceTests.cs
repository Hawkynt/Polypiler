using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;
using Polypiler.Tests.Backends.Jvm;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references on the JVM (#1756): the reference itself, <c>null</c> for none; the class file
/// passes <c>java -Xverify:all</c> and agrees with the interpreter.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class JvmOptionalReferenceTests {

  /// <summary>Runs the calls, each a Java expression on the class <c>M</c>, one line of output each.</summary>
  private static string[] Run(IrModule module, params string[] calls) {
    var legalized = JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    Assert.That(JvmEmitter.Check(legalized).Select(problem => problem.Message), Is.Empty);
    var lines = string.Join("\n", calls.Select(call => $"    try {{ System.out.println({call}); }} catch (RuntimeException e) {{ System.out.println(\"trap\"); }}"));
    return JvmTestRunner.RunHarness(JvmEmitter.Emit(legalized), $"public class Harness {{\n  public static void main(String[] args) {{\n{lines}\n  }}\n}}\n").Split('\n');
  }

  private static IEnumerable<string> Kinds() => OptionalReferenceModules.Kinds;

  [TestCaseSource(nameof(Kinds))]
  public void EveryKind_HoldsSomeAndNone(string kind)
    => Assert.That(Run(OptionalReferenceModules.SomeOrNone(kind), "M.F(true)", "M.F(false)"), Is.EqualTo(new[] { "false", "true" }));

  [Test]
  public void TheReferenceMadeOptional_IsTheOneChangedAfterwards() {
    Assert.That(Run(OptionalReferenceModules.Aliased(), "M.F()"), Is.EqualTo(new[] { "7" }));
    Assert.That(Run(OptionalReferenceModules.AliasedArray(), "M.F()"), Is.EqualTo(new[] { "7" }));
    Assert.That(Run(OptionalReferenceModules.Rebound(), "M.F()"), Is.EqualTo(new[] { "2" }));
  }

  [Test]
  public void Coalesce_RunsAsTheInterpreterDoes() {
    Assert.That(Run(OptionalReferenceModules.Coalesced(), "M.Count(true)", "M.Count(false)", "M.Unwrapped(true)", "M.Unwrapped(false)"), Is.EqualTo(new[] { "1", "0", "1", "trap" }));
    Assert.That(Run(OptionalReferenceModules.CoalescedList(), "M.Count(true)", "M.Count(false)", "M.Either(false, true)", "M.Either(false, false)"),
      Is.EqualTo(new[] { "1", "0", "false", "true" }));
  }

}
