using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-bigint.feature</c> (#2919): the emitted class called by a Java program.</summary>
[Binding, Scope(Feature = "Arbitrary-precision integers on the JVM")]
public sealed class JvmBigIntSteps {

  private IrModule? _module;
  private string _output = "";
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  private static IrModule Module(IReadOnlyList<IrLocal> parameters, IrExpr result)
    => new("BigInts", [new IrFunction("Of", true, result.Type, parameters, [], new IrBlock([new IrReturn(result)]))]);

  [Given("^a module that computes \"(\\w+)\" of two arbitrary-precision integers$")]
  public void Computes(string operation) {
    var (a, b) = (new IrLocal("a", IrType.BigInt), new IrLocal("b", IrType.BigInt));
    this._module = Module([a, b], new IrBinary(Enum.Parse<IrBinaryOp>(operation), new IrLocalRef(a), new IrLocalRef(b)));
  }

  [Given("^a module with a parameter of the dynamic type$")]
  public void Dynamic() => this._module = Module([new IrLocal("value", IrType.Variant)], new IrConst(IrType.I32, 0));

  [When("^it is checked for the JVM$")]
  public void Checked() => this._diagnostics = JvmEmitter.Check(this._module!);

  [When("^it is translated to JVM bytecode and run by java on \"(-?\\d+)\" and \"(-?\\d+)\"$")]
  public void Run(string a, string b) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-bigint-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        import java.math.BigInteger;
        public class Harness {
          public static void main(String[] args) {
            try {
              System.out.println(BigInts.Of(new BigInteger("{{a}}"), new BigInteger("{{b}}")));
            } catch (RuntimeException e) {
              System.out.println(e.getClass().getName());
            }
          }
        }
        """);
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._output = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java printed \"(.*)\"$")]
  public void Printed(string text) => Assert.That(this._output, Is.EqualTo(text));

  [Then("^it is refused with (PLY\\d+)$")]
  public void Refused(string code) => Assert.That(this._diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

}
