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

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-conditions.feature</c> (#3027): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "Conditions on the JVM")]
public sealed class JvmConditionSteps {

  private static readonly IrLocal _x = new("x", IrType.F64);
  private static readonly IrLocal _n = new("n", IrType.I32);

  private IrModule? _module;
  private object[] _arguments = [];
  private string[] _printed = [];
  private string _listing = "";

  private static IrModule Module(IrType result, IrLocal parameter, IrLocal[] locals, params IrStmt[] body)
    => new("Conditions", [new IrFunction("Run", true, result, [parameter], locals, new IrBlock(body))]);

  private static IrConst Int(int value) => new(IrType.I32, value);

  [Given("^a module whose function adds i while i is less than n$")]
  public void ALoop() {
    var (i, sum) = (new IrLocal("i", IrType.I32), new IrLocal("sum", IrType.I32));
    this._module = Module(IrType.I32, _n, [i, sum],
      new IrDeclare(i, Int(0)),
      new IrDeclare(sum, Int(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrLocalRef(_n)), new IrBlock([
        new IrAssign(sum, new IrBinary(IrBinaryOp.Add, new IrLocalRef(sum), new IrLocalRef(i))),
        new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), Int(1)))
      ])),
      new IrReturn(new IrLocalRef(sum)));
  }

  [Given(@"^a module whose function gives 1 when not x < 1\.0 and x == x, else 2$")]
  public void AComparisonOfDoubles() => this._module = Module(IrType.I32, _x, [],
    new IrIf(
      new IrBinary(IrBinaryOp.LogicalAnd,
        new IrUnary(IrUnaryOp.LogicalNot, new IrBinary(IrBinaryOp.Less, new IrLocalRef(_x), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1.0)))),
        new IrBinary(IrBinaryOp.Equal, new IrLocalRef(_x), new IrLocalRef(_x))),
      new IrBlock([new IrReturn(Int(1))]), null),
    new IrReturn(Int(2)));

  [Given("^a module whose function returns i less than 16$")]
  public void AReturnedComparison() => this._module = Module(IrType.Bool, _n, [],
    new IrReturn(new IrBinary(IrBinaryOp.Less, new IrLocalRef(_n), Int(16))));

  [Given("^a module whose function throws where false holds and else returns n plus 1$")]
  public void ASideSwitchedOff() => this._module = Module(IrType.I32, _n, [],
    new IrIf(new IrConst(IrType.Bool, 0), new IrBlock([
      new IrThrow(new IrNew(IrType.Object(IrExceptionClass.InvalidOperationException), IrExceptionClass.Constructor(IrExceptionClass.InvalidOperationException, 0), []))
    ]), null),
    new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(_n), Int(1))));

  [Given("^a module whose function counts in the left operand of an and with false and returns the count$")]
  public void AnOperandWithAnEffect() {
    var count = new IrGlobal("count", IrType.I32, Int(0));
    IrStmt Counted(int amount) => new IrGlobalAssign(count, new IrBinary(IrBinaryOp.Add, new IrGlobalRef(count), Int(amount)));
    var operand = new IrFunction("Counts", true, IrType.Bool, [_n], [], new IrBlock([Counted(1), new IrReturn(new IrConst(IrType.Bool, 1))]));
    var run = new IrFunction("Run", true, IrType.I32, [_n], [], new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, new IrCall("Counts", IrType.Bool, [new IrLocalRef(_n)]), new IrConst(IrType.Bool, 0)), new IrBlock([Counted(10)]), null),
      new IrReturn(new IrGlobalRef(count))
    ]));
    this._module = new("Conditions", [operand, run]) { Globals = [count] };
  }

  [When("^it is translated to JVM bytecode and run by java with ([0-9]+)$")]
  public void RunWith(int argument) => this.Run([argument], $"{argument}");

  [When(@"^it is translated to JVM bytecode and run by java with 0\.5, 1\.0 and NaN$")]
  public void RunWithDoubles() => this.Run([0.5, 1.0, double.NaN], "0.5", "1.0", "Double.NaN");

  private void Run(object[] arguments, params string[] literals) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._arguments = arguments;
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-conditions-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      var calls = string.Concat(literals.Select(literal => $"System.out.println(Conditions.Run({literal})); "));
      File.WriteAllText(Path.Combine(work, "Harness.java"), $"public class Harness {{ public static void main(String[] args) {{ {calls}}} }}\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
      this._listing = Succeeds("javap", ["-c", "Conditions.class"], work);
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
  public void AsInterpreted() => Assert.That(this._printed,
    Is.EqualTo(this._arguments.Select(argument => $"{IrInterpreter.Call(this._module!, "Run", [argument])}".ToLowerInvariant())));

  private int Lines(string pattern) => Regex.Count(this._listing, pattern);

  [Then("^the function has one conditional jump and loads no boolean$")]
  public void OneJump() => Assert.Multiple(() => {
    Assert.That(this.Lines(": if"), Is.EqualTo(1), this._listing);
    // The zeros both variables are declared with; the step of the loop is an iinc.
    Assert.That(this.Lines(": iconst_"), Is.EqualTo(2), this._listing);
  });

  [Then("^the function loads a boolean$")]
  public void ABoolean() => Assert.That(this.Lines(": iconst_[01]"), Is.EqualTo(2), this._listing);

  [Then("^the function has no conditional jump and no athrow$")]
  public void NoTest() => Assert.That(this.Lines(": (if|athrow)"), Is.Zero, this._listing);

  [Then("^the function calls the operand once$")]
  public void OneCall() => Assert.That(this.Lines(": invokestatic .*Counts"), Is.EqualTo(1), this._listing);

}
