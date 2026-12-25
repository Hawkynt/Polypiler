using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-locals.feature</c> (#3119): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "Locals on the JVM")]
public sealed class JvmLocalsSteps {

  private static readonly IrLocal _n = new("n", IrType.I32);

  private IrModule? _module;
  private int[] _arguments = [];
  private string[] _printed = [];
  private string _listing = "";

  private static IrModule Module(IrLocal[] locals, params IrStmt[] body)
    => new("Locals", [new IrFunction("Run", true, IrType.I32, [_n], locals, new IrBlock(body))]);

  private static IrConst Int(int value) => new(IrType.I32, value);

  private static IrBinary Of(IrBinaryOp op, IrLocal left, IrExpr right) => new(op, new IrLocalRef(left), right);

  [Given("^a module whose function declares a sum and a counter and adds up to n$")]
  public void ALoop() {
    var (sum, i) = (new IrLocal("sum", IrType.I32), new IrLocal("i", IrType.I32));
    this._module = Module([sum, i],
      new IrDeclare(sum, Int(0)),
      new IrDeclare(i, Int(0)),
      new IrWhile(Of(IrBinaryOp.LessOrEqual, i, new IrLocalRef(_n)), new IrBlock([
        new IrAssign(sum, Of(IrBinaryOp.Add, sum, new IrLocalRef(i))),
        new IrAssign(i, Of(IrBinaryOp.Add, i, Int(1)))
      ])),
      new IrReturn(new IrLocalRef(sum)));
  }

  [Given("^a module whose function sets a local to 7 when n is above 0 and returns it only then, else 3$")]
  public void ABranch() {
    var set = new IrLocal("set", IrType.I32);
    this._module = Module([set],
      new IrDeclare(set, null),
      new IrIf(Of(IrBinaryOp.Greater, _n, Int(0)), new IrBlock([new IrAssign(set, Int(7))]), null),
      // The verifier does not see that this is the path which wrote the local.
      new IrIf(Of(IrBinaryOp.Greater, _n, Int(0)), new IrBlock([new IrReturn(new IrLocalRef(set))]), null),
      new IrReturn(Int(3)));
  }

  [When("^it is translated to JVM bytecode and run by java with ([0-9]+)$")]
  public void RunWith(int argument) => this.Run(argument);

  [When("^it is translated to JVM bytecode and run by java with ([0-9]+) and ([0-9]+)$")]
  public void RunWithBoth(int first, int second) => this.Run(first, second);

  private void Run(params int[] arguments) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._arguments = arguments;
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-locals-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      var calls = string.Concat(arguments.Select(argument => $"System.out.println(Locals.Run({argument})); "));
      File.WriteAllText(Path.Combine(work, "Harness.java"), $"public class Harness {{ public static void main(String[] args) {{ {calls}}} }}\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
      this._listing = Succeeds("javap", ["-c", "Locals.class"], work);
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
  public void AsInterpreted() => Assert.That(this._printed, Is.EqualTo(this._arguments.Select(argument => $"{IrInterpreter.Call(this._module!, "Run", [argument])}")));

  [Then("^the function writes ([0-9]+) times to a local$")]
  public void Writes(int count) => Assert.That(Regex.Count(this._listing, ": (istore|iinc)"), Is.EqualTo(count), this._listing);

}
