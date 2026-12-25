using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-checked-floats.feature</c> (#3141): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "Checked conversions of floats on the JVM")]
public sealed class JvmCheckedFloatSteps {

  private IrModule? _module;
  private string _printed = "";
  private string[] _listing = [];

  [Given("^a module whose function adds the checked int of x and of its negation$")]
  public void ASum() {
    var x = new IrLocal("x", IrType.F64);
    IrConvert Checked(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);
    var sum = new IrBinary(IrBinaryOp.Add, Checked(new IrLocalRef(x)), Checked(new IrUnary(IrUnaryOp.Negate, new IrLocalRef(x))));
    this._module = new("Checked", [new IrFunction("Run", true, IrType.I32, [x], [], new IrBlock([new IrReturn(sum)]))]);
  }

  [When("^it is translated to JVM bytecode and run by java with ([0-9.]+)$")]
  public void Run(string value) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-checked-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        public class Harness {
          public static void main(String[] args) {
            try {
              System.out.println(Checked.Run({{value}}));
            } catch (RuntimeException e) {
              System.out.println(e.getClass().getSimpleName() + ": " + e.getMessage());
            }
          }
        }
        """);
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
      this._listing = Succeeds("javap", ["-p", "-c", "Checked.class"], work).Split('\n');
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java prints ([0-9]+)$")]
  [Then("^java prints \"(.+)\"$")]
  public void Prints(string expected) => Assert.That(this._printed, Is.EqualTo(expected));

  [Then("^the class has ([0-9]+) \"([a-z]+)\" and ([0-9]+) calls of \"(.+)\"$")]
  public void Has(int count, string instruction, int calls, string method) {
    Assert.That(this._listing.Count(line => line.Contains(instruction, StringComparison.Ordinal)), Is.EqualTo(count));
    Assert.That(this._listing.Count(line => line.Contains("invokestatic", StringComparison.Ordinal) && line.Contains(method, StringComparison.Ordinal)), Is.EqualTo(calls));
  }

}
