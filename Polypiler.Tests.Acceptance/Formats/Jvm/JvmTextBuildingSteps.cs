using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-text-building.feature</c> (#2927): the emitted class called by a Java program.</summary>
[Binding, Scope(Feature = "Text built by count, from code units and in a radix on the JVM")]
public sealed class JvmTextBuildingSteps {

  private IrModule? _module;
  private Func<string, string> _argument = text => $"\"{text}\"";
  private string _output = "";
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  private static IrModule Module(IrType parameter, Func<IrExpr, IrExpr> body) {
    var value = new IrLocal("value", parameter);
    return new("TextBuilding", [new IrFunction("Of", true, IrType.String, [value], [], new IrBlock([new IrReturn(body(new IrLocalRef(value)))]))]);
  }

  [Given("^a module that pads its text in front to (\\d+) with \"(.*)\"$")]
  public void Pads(int length, string filler)
    => this._module = Module(IrType.String, value => new IrIntrinsic(IrIntrinsicOp.StrPadStart, IrType.String, [value, new IrConst(IrType.I32, length), new IrStrConst(filler)]));

  [Given(@"^a module that writes an integer in radix (\d+) with sign and magnitude$")]
  public void WritesInRadix(int radix) {
    this._module = Module(IrType.I32, value => NumberTextOperations.Radix(value, radix, 0, false, RadixMode.SignMagnitude));
    this._argument = number => number;
  }

  [Given("^a module that repeats \"(.*)\" as often as its argument says$")]
  public void Repeats(string text) {
    this._module = Module(IrType.I32, value => new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [new IrStrConst(text), value]));
    this._argument = number => number;
  }

  [Given("^a module that writes a double with two fixed digits$")]
  public void WritesFixed() {
    this._module = Module(IrType.F64, value => NumberTextOperations.Fixed(IrIntrinsicOp.FixedEcma, value, 2));
    this._argument = number => number;
  }

  [Given("^a module that writes a double with two fixed digits as .NET does$")]
  public void WritesFixedOfDotNet() => this._module = Module(IrType.F64, value => NumberTextOperations.Fixed(IrIntrinsicOp.FixedDotNet, value, 2));

  [When("^it is checked for the JVM$")]
  public void Checked() => this._diagnostics = JvmEmitter.Check(this._module!);

  [When("^it is translated to JVM bytecode and run by java on \"(.*)\"$")]
  public void Run(string value) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-text-building-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        public class Harness {
          public static void main(String[] args) {
            try {
              System.out.println(TextBuilding.Of({{this._argument(value)}}));
            } catch (RuntimeException e) {
              System.out.println(e.getClass().getSimpleName());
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

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string what) {
    Assert.That(this._diagnostics, Has.Count.EqualTo(1));
    Assert.That((this._diagnostics[0].Code, this._diagnostics[0].Message), Is.EqualTo((code, $"{what} is not supported by the JVM backend")));
  }

}
