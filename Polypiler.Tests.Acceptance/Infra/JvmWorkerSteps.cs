using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>The steps of <c>tests/features/infra/infra-jvm-worker.feature</c> (#3450): one worker on the pinned JDK.</summary>
[Binding, Scope(Feature = "One JVM runs the harnesses of many tests")]
public sealed class JvmWorkerSteps : IDisposable {

  private readonly string _directory = Path.Combine(Path.GetTempPath(), "polypiler-jvm-worker-steps-" + Guid.NewGuid().ToString("N"));
  private readonly List<JvmRun> _runs = [];
  private JvmWorker? _worker;
  private string _version = "";
  private string _listing = "";

  [Given("^a JVM worker$")]
  public void AWorker() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._worker = JvmWorker.Start("java");
  }

  [When("^it runs a harness that prints \"(.*)\" and counts its runs in a static field$")]
  public void ACounter(string name)
    => this.Run($"static int runs; public static void main(String[] args) {{ System.out.print(\"{name} \" + ++runs + \" \" + ProcessHandle.current().pid()); }}");

  /// <summary>A static method <c>int(int)</c> whose <c>iload_0; ireturn</c> becomes <c>iload_0; areturn</c>, which no compiler writes.</summary>
  [When("^it runs a harness that calls a method returning an int as a reference$")]
  public void ABrokenClass() {
    var x = new IrLocal("x", IrType.I32);
    var module = new IrModule("Broken", [new("Same", true, IrType.I32, [x], [], new IrBlock([new IrReturn(new IrLocalRef(x))]))]);
    var file = JvmEmitter.Emit(module, null, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Single();
    var bytes = file.GetBytes().ToArray();
    bytes[bytes.AsSpan().IndexOf(new byte[] { 0x1A, 0xAC }) + 1] = 0xB0;
    this.Run("public static void main(String[] args) { System.out.print(Broken.Same(7)); }", (file.Path, bytes));
  }

  [Then("^the outputs are \"(.*)\" and \"(.*)\"$")]
  public void TheOutputs(string first, string second)
    => Assert.That(this._runs.Select(run => (run.ExitCode, Printed(run))), Is.EqualTo(new[] { (0, first), (0, second) }));

  [Then("^both ran in the same process$")]
  public void OneProcess() => Assert.That(this._runs.Select(run => run.Output.Split(' ')[^1]).Distinct().Count(), Is.EqualTo(1));

  [Then("^the first harness fails with \"(.*)\"$")]
  public void TheFirstFails(string problem) {
    Assert.That((this._runs[0].ExitCode, this._runs[0].Output), Is.EqualTo((1, "")));
    Assert.That(this._runs[0].Errors, Does.StartWith(problem));
  }

  [Then("^the output of the second is \"(.*)\"$")]
  public void TheSecond(string output) => Assert.That(Printed(this._runs[1]), Is.EqualTo(output));

  [Given("^the pinned JDK on the path$")]
  public void ThePinnedJdk() => new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

  [When("^a scenario runs a harness that prints the version of its JVM$")]
  public void AVersion() {
    Directory.CreateDirectory(this._directory);
    File.WriteAllText(Path.Combine(this._directory, "Harness.java"), "public class Harness { public static void main(String[] args) { System.out.println(System.getProperty(\"java.version\")); } }\n");
    this._version = JvmTools.Harness(this._directory);
  }

  [When("^a scenario lists that harness$")]
  public void AListing() => this._listing = JvmTools.Listing(this._directory, "-p", "Harness.class");

  /// <summary>The runner images name a JDK 21 in <c>JAVA_HOME_21_X64</c>, which the unit tests take and the scenarios must not.</summary>
  [Then("^the version is the one the lock pins$")]
  public void ThePinnedVersion() {
    var pinned = ToolchainLock.Load(Path.Combine(PrototypeFixture.RepositoryRoot, ToolchainLock.RepositoryPath))["jdk"].Version;
    Assert.That(this._version.Split('.')[0], Is.EqualTo(pinned.Split('.')[0]));
  }

  [Then("^the listing declares its main method$")]
  public void TheMainMethod() => Assert.That(this._listing, Does.Contain("public static void main(java.lang.String[]);"));

  public void Dispose() {
    this._worker?.Dispose();
    if (Directory.Exists(this._directory))
      Directory.Delete(this._directory, true);
  }

  /// <summary>What a harness printed before the number of its process.</summary>
  private static string Printed(JvmRun run) => run.Output[..run.Output.LastIndexOf(' ')];

  private void Run(string members, params (string Path, byte[] Bytes)[] classes) {
    var directory = Path.Combine(this._directory, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    foreach (var (path, bytes) in classes)
      File.WriteAllBytes(Path.Combine(directory, path), bytes);
    var source = Path.Combine(directory, "Harness.java");
    File.WriteAllText(source, $"public class Harness {{ {members} }}\n");
    this._runs.Add(this._worker!.Request("Harness", directory, "-cp", directory, source));
  }

}
