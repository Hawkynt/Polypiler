using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The JVM backend writes the call of a function that is one operator as the operator (#3652). The pass itself is tested
/// by <see cref="OperatorCallsTests"/>; the values java prints are those of node for the same source.
/// </summary>
[TestFixture]
public sealed class JvmOperatorCallTests {

  private const string Source = """
    function Add32(a, b) { return (a + b) >>> 0; }
    function Xor32(a, b) { return (a ^ b) >>> 0; }
    function Not32(value) { return (~value) >>> 0; }
    function Mix(a, b) { return ((a ^ b) + a) >>> 0; }
    export function f(n) { const a = (n | 0) >>> 0; return Xor32(Add32(a, 5), Not32(a)) | 0; }
    export function g(n) { const a = (n | 0) >>> 0; return (Mix(a, 1) ^ Mix(3, a)) | 0; }
    """;

  private static IrModule Legal(TargetPassOptions? passes)
    => JvmEmitter.Legalize(JavaScriptFrontend.Import("Words.mjs", Source).Module!, () => PrecomputedImplementations.Module, passes: passes);

  /// <summary>The functions a function calls, by name.</summary>
  private static IEnumerable<string> Called(IrModule module, string name)
    => IrTree.Nodes(module.Functions.Single(function => function.Name == name).Body).OfType<IrCall>().Select(call => call.Function).Distinct();

  [Test]
  public void OneOperator_IsWritten_SeveralAreCalled() {
    var module = Legal(null);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Called(module, "f"), Is.Empty);
    Assert.That(Called(module, "g"), Is.EqualTo(new[] { "Mix" }));
  }

  [Test]
  public void TheOptions_SwitchItOff() {
    Assert.That(Called(Legal(TargetPassOptions.None), "f"), Does.Contain("Add32").And.Contain("Xor32"));
    Assert.That(Called(Legal(new() { Disabled = new HashSet<string> { "O0006" } }), "f"), Does.Contain("Add32").And.Contain("Xor32"));
    Assert.That(Called(Legal(new() { Disabled = new HashSet<string> { "O0030" } }), "f"), Does.Not.Contain("Xor32"));
  }

  [Test]
  public void ASecondLegalization_FindsNothingToDo() {
    var once = Legal(null);
    var twice = JvmEmitter.Legalize(once, () => PrecomputedImplementations.Module);
    Assert.That(Called(twice, "f"), Is.Empty);
    Assert.That(twice.Functions.Select(function => function.Name), Is.EqualTo(once.Functions.Select(function => function.Name)));
  }

  [Test]
  public void Java_PrintsTheValuesOfNode() => Assert.That(RunHarness(JvmEmitter.Emit(Legal(null), JvmProfile.Default, new JvmEmitOptions()), """
    public class Harness {
      public static void main(String[] args) {
        for (int n : new int[] { 0, 1, -1, 7, Integer.MIN_VALUE, Integer.MAX_VALUE }) System.out.println(Words.f(n) + " " + Words.g(n));
      }
    }
    """), Is.EqualTo("-6 7\n-8 4\n4 2\n-12 10\n-6 -2147483641\n4 -2147483646"));

}
