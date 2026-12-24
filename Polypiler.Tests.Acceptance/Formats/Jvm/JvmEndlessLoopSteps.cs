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

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-endless-loops.feature</c> (#3005): the loop of the emitted class run by a Java program.</summary>
[Binding, Scope(Feature = "Endless loops on the JVM")]
public sealed class JvmEndlessLoopSteps {

  private IrModule? _module;
  private string _printed = "";
  private string _listing = "";

  [Given(@"^a module whose function adds n, n \+ 1, n \+ 2 in a loop without a condition until the sum is over 100$")]
  public void WithoutACondition() => this._module = Module((n, sum) => [
    new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([.. Step(n, sum), new IrIf(Compare(IrBinaryOp.Greater, sum), new IrBlock([new IrReturn(new IrLocalRef(sum))]), null)]))
  ]);

  [Given(@"^a module whose function adds n, n \+ 1, n \+ 2 in a loop while the sum is at most 100$")]
  public void WithACondition() => this._module = Module((n, sum) => [
    new IrWhile(Compare(IrBinaryOp.LessOrEqual, sum), new IrBlock(Step(n, sum))),
    new IrReturn(new IrLocalRef(sum))
  ]);

  private static IrModule Module(Func<IrLocal, IrLocal, IrStmt[]> body) {
    var (n, sum) = (new IrLocal("n", IrType.I32), new IrLocal("sum", IrType.I32));
    return new("Endless", [new IrFunction("Sum", true, IrType.I32, [n], [sum], new IrBlock([new IrDeclare(sum, new IrConst(IrType.I32, 0)), .. body(n, sum)]))]);
  }

  private static IrBinary Compare(IrBinaryOp op, IrLocal sum) => new(op, new IrLocalRef(sum), new IrConst(IrType.I32, 100));

  private static IrStmt[] Step(IrLocal n, IrLocal sum) => [
    new IrAssign(sum, new IrBinary(IrBinaryOp.Add, new IrLocalRef(sum), new IrLocalRef(n))),
    new IrAssign(n, new IrBinary(IrBinaryOp.Add, new IrLocalRef(n), new IrConst(IrType.I32, 1)))
  ];

  [When("^it is translated to JVM bytecode and run by java$")]
  public void Run() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-endless-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), "public class Harness { public static void main(String[] args) { System.out.print(Endless.Sum(5)); } }\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
      this._listing = Succeeds("javap", ["-c", "Endless.class"], work);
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
  public void AsInterpreted() => Assert.That(this._printed, Is.EqualTo($"{IrInterpreter.Call(this._module!, "Sum", [5])}"));

  [Then("^its loop tests the condition$")]
  public void Tests() => Assert.That(this._listing.Split('\n').Count(line => line.Contains(": if", StringComparison.Ordinal)), Is.Positive);

}
