using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-bounds.feature</c> (#3133): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "Bounds of values on the JVM")]
public sealed class JvmBoundsSteps {

  private static readonly IrLocal _n = new("n", IrType.I32);

  private IrModule? _module;
  private string[] _printed = [];
  private string _listing = "";

  private void Returns(IrBinaryOp op, IrExpr left, IrExpr right)
    => this._module = new("Bounds", [new IrFunction("Run", true, IrType.I32, [_n], [], new IrBlock([new IrReturn(new IrBinary(op, left, right))]))]);

  [Given("^a module whose function gives the remainder of n by 16$")]
  public void ARemainder() => this.Returns(IrBinaryOp.Remainder, new IrLocalRef(_n), new IrConst(IrType.I32, 16));

  [Given("^a module whose function divides the smallest int by n$")]
  public void AQuotient() => this.Returns(IrBinaryOp.Divide, new IrConst(IrType.I32, int.MinValue), new IrLocalRef(_n));

  [When("^it is translated to JVM bytecode and run by java with (-[0-9]+) and ([0-9]+)$")]
  public void Run(int first, int second) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-bounds-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        public class Harness {
          public static void main(String[] args) {
            for (int n : new int[] { {{first}}, {{second}} })
              try {
                System.out.println(Bounds.Run(n));
              } catch (RuntimeException e) {
                System.out.println(e.getClass().getSimpleName());
              }
          }
        }
        """);
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
      this._listing = Succeeds("javap", ["-c", "Bounds.class"], work);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java prints \"?([^\" ]+)\"? and (-?[0-9]+)$")]
  public void Prints(string first, string second) => Assert.That(this._printed, Is.EqualTo(new[] { first, second }));

  [Then("^the function has no \"([a-z]+)\" and no \"([a-z]+)\"$")]
  public void HasNeither(string first, string second) => Assert.That(this._listing, Does.Not.Contain(first).And.Not.Contain(second));

  [Then("^the function has an \"([a-z]+)\"$")]
  public void Has(string instruction) => Assert.That(this._listing, Does.Contain(instruction));

}
