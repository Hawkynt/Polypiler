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

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-far-jumps.feature</c> (#2988): a long loop run by java and by the interpreter of the IR.</summary>
[Binding, Scope(Feature = "Far jumps on the JVM")]
public sealed class JvmFarJumpSteps {

  private IrModule? _module;
  private string _printed = "";
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  [Given(@"^a module with a loop of (\d+) rounds over a body of (\d+) bytes of code$")]
  public void Loop(int rounds, int bytes) {
    // x = x * 3 is four bytes: iload_0, iconst_3, imul, istore_0.
    var (x, round) = (new IrLocal("x", IrType.I32), new IrLocal("round", IrType.I32));
    static IrStmt To(IrBinaryOp op, IrLocal local, int operand) => new IrAssign(local, new IrBinary(op, new IrLocalRef(local), new IrConst(IrType.I32, operand)));
    this._module = new("Far", [new IrFunction("Loop", true, IrType.I32, [x], [round], new IrBlock([
      new IrDeclare(round, new IrConst(IrType.I32, 0)),
      new IrWhile(
        new IrBinary(IrBinaryOp.Less, new IrLocalRef(round), new IrConst(IrType.I32, rounds)),
        new IrBlock([To(IrBinaryOp.Add, round, 1), .. Enumerable.Repeat(To(IrBinaryOp.Multiply, x, 3), bytes / 4)])),
      new IrReturn(new IrLocalRef(x))
    ]))]);
  }

  [When("^it is translated to JVM bytecode$")]
  public void Translated() => this._diagnostics = JvmEmitter.Check(this._module!);

  [When("^it is translated to JVM bytecode and run by java$")]
  public void Run() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-far-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), "public class Harness { public static void main(String[] args) { System.out.print(Far.Loop(5)); } }\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java prints what the interpreter gives$")]
  public void AsInterpreted() => Assert.That(this._printed, Is.EqualTo($"{IrInterpreter.Call(this._module!, "Loop", [5])}"));

  [Then("^it is refused with (PLY\\d+)$")]
  public void Refused(string code) => Assert.That(this._diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

}
