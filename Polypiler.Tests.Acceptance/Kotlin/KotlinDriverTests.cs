using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Kotlin.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>
/// The drivers of <see cref="KotlinDriver"/> in a JVM that stays alive (#3692): every batch loads its
/// unit afresh, and one that throws on load, calls <c>System.exit</c> or has its JVM killed fails only
/// its own test, with the cause in its message; the batch after it gets its outcomes.
/// </summary>
[TestFixture, Layer("jvm")]
[Category("EndToEnd")]
public sealed class KotlinDriverTests {

  private const string Signature = "fun inc(a: Int): Int";

  /// <summary>The units, each a function <c>inc</c> of the same signature, by package: a sound one, one per way to fail, and one with state.</summary>
  private static readonly Dictionary<string, string> _bodies = new(StringComparer.Ordinal) {
    ["drivergood"] = $"{Signature} = a + 1\n",
    ["driverstate"] = $"var calls = 0\n\n{Signature} = a + ++calls\n",
    ["driverload"] = $"val boom: Int = Integer.getInteger(\"polypiler.no.such.property\")!!\n\n{Signature} = a + boom\n",
    ["driverexit"] = $"{Signature} = kotlin.system.exitProcess(a)\n",
    ["driverkill"] = $$"""
      {{Signature}} {
          val pid = ProcessHandle.current().pid().toString()
          val command = if (System.getProperty("os.name").startsWith("Windows")) listOf("taskkill", "/F", "/PID", pid) else listOf("kill", "-KILL", pid)
          ProcessBuilder(command).start().waitFor()
          Thread.sleep(60000)
          return a
      }

      """
  };

  private static readonly Lazy<KotlinSharedBuild> _build = new(() => new([.. _bodies.Keys.Select(Unit)]));

  private static KotlinUnit Unit(string package) {
    var module = KotlinFrontend.Import(package + ".kt", $"package {package}\n\n{Signature} = a + 1\n").Module!;
    return new KotlinUnit($"package {package}\n\n{_bodies[package]}", package, module, KotlinFixture.NamesOf(module));
  }

  private static async Task<IReadOnlyList<string>> Outcomes(string package, params int[] arguments)
    => await KotlinDriver.OutcomesAsync(await _build.Value.JarOf(Unit(package)), package, [.. arguments.Select(argument => new PrototypeCall("inc", [argument]))]);

  /// <summary>Test design 2 and 3: one call and many, in one batch each, with what the C# compiler's build gives.</summary>
  [TestCase(new[] { 41 }, new[] { "42" })]
  [TestCase(new[] { int.MaxValue, -1, 0 }, new[] { "-2147483648", "0", "1" })]
  [RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task ABatch_HasAnOutcomePerCall(int[] arguments, string[] outcomes)
    => Assert.That(await Outcomes("drivergood", arguments), Is.EqualTo(outcomes));

  /// <summary>Test design 1: every batch has a class loader of its own, so the state of a unit starts over in the next.</summary>
  [Test]
  [RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task TheStateOfAUnit_StartsOverInTheNextBatch() {
    Assert.That(await Outcomes("driverstate", 10, 10), Is.EqualTo(new[] { "11", "12" }));
    Assert.That(await Outcomes("driverstate", 10, 10), Is.EqualTo(new[] { "11", "12" }));
  }

  /// <summary>Test design 4: a unit that throws on load, ends the JVM or has it killed fails its own batch with the cause; the next batch runs.</summary>
  [TestCase("driverload", "java.lang.ExceptionInInitializerError")]
  [TestCase("driverexit", "the JVM worker ended with exit code 3")]
  [TestCase("driverkill", "the JVM worker ended with exit code")]
  [RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task ABatchThatFails_FailsAlone(string package, string cause) {
    var (outcomes, failure) = await KotlinDriver.TryOutcomesAsync(await _build.Value.JarOf(Unit(package)), package, [new PrototypeCall("inc", [3]), new PrototypeCall("inc", [4])]);
    Assert.That(outcomes, Is.Null);
    Assert.That(failure, Does.StartWith("java failed: ").And.Contain(cause));
    Assert.That(await Outcomes("drivergood", 1), Is.EqualTo(new[] { "2" }));
  }

}
