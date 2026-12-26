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

/// <summary>
/// The steps of <c>tests/features/formats/fmt-jvm-steps.feature</c> (#3308, #3530, #3535) and <c>fmt-jvm-array-lengths.feature</c>
/// (#3529): the emitted class run by a Java program and listed by javap.
/// </summary>
[Binding, Scope(Feature = "Steps of a variable on the JVM"), Scope(Feature = "Array lengths on the JVM")]
public sealed class JvmStepSteps {

  private static readonly IrType _numbers = IrType.Array(IrType.I32);

  private IrModule? _module;
  private string _printed = "";
  private string[] _listing = [];

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrExprStmt Step(IrLocal local, bool trap) => new(new IrStep(new IrLocalRef(local), true, true, trap));

  [Given("^a module whose function counts the bytes of an array that are not zero, i\\+\\+ and count\\+\\+ in a loop$")]
  public void ACounter() {
    var bytes = new IrLocal("bytes", IrType.Array(IrType.U8));
    var count = new IrLocal("count", IrType.I32);
    var i = new IrLocal("i", IrType.I32);
    this.Runs(bytes, [count, i],
      new IrDeclare(count, I32(0)),
      new IrDeclare(i, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrArrayLength(new IrLocalRef(bytes))), new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrConvert(IrType.I32, new IrArrayLoad(new IrLocalRef(bytes), new IrLocalRef(i))), I32(0)), new IrBlock([Step(count, false)]), null),
        Step(i, false)
      ])),
      new IrReturn(new IrLocalRef(count)));
  }

  [Given("^a module whose function steps an i32 with a check and gives it back from the handler$")]
  public void ACheckedStep() {
    var x = new IrLocal("x", IrType.I32);
    this.Runs(x, [],
      new IrTry(new IrBlock([Step(x, true)]), [new IrCatch(IrExceptionClass.OverflowException, null, null, new IrBlock([new IrReturn(new IrLocalRef(x))]))], null),
      new IrReturn(I32(0)));
  }

  [Given("^a module whose function reads the bytes of an array at the position an element of another array holds$")]
  public void AnElementThatIsAPosition() {
    var bytes = new IrLocal("bytes", IrType.Array(IrType.U8));
    var at = new IrLocal("at", _numbers);
    var sum = new IrLocal("sum", IrType.I32);
    var position = new IrArrayLoad(new IrLocalRef(at), I32(0));
    this.Runs(bytes, [at, sum],
      new IrDeclare(at, new IrNewArray(_numbers, I32(1))),
      new IrDeclare(sum, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, position, new IrArrayLength(new IrLocalRef(bytes))), new IrBlock([
        new IrAssign(sum, new IrBinary(IrBinaryOp.Add, new IrLocalRef(sum), new IrConvert(IrType.I32, new IrArrayLoad(new IrLocalRef(bytes), new IrStep(position, true, true, false)))))
      ])),
      new IrReturn(new IrLocalRef(sum)));
  }

  [Given("^a module whose function steps an element with a check and gives it back from the handler$")]
  public void ACheckedStepOfAnElement() {
    var x = new IrLocal("x", IrType.I32);
    var at = new IrLocal("at", _numbers);
    var element = new IrArrayLoad(new IrLocalRef(at), I32(0));
    this.Runs(x, [at],
      new IrDeclare(at, new IrNewArray(_numbers, I32(1))),
      new IrStore(new IrLocalRef(at), I32(0), new IrLocalRef(x)),
      new IrTry(new IrBlock([new IrExprStmt(new IrStep(element, true, true, true))]), [new IrCatch(IrExceptionClass.OverflowException, null, null, new IrBlock([new IrReturn(element)]))], null),
      new IrReturn(I32(0)));
  }

  [Given("^a module whose function steps an element of a view of the array of n and gives back the array's element$")]
  public void AStepOfAViewElement() => this.StepsAView(0, 0);

  [Given("^a module whose function steps the element behind a view of one number and gives -1 from the handler$")]
  public void AStepBehindAView() => this.StepsAView(1, -1);

  /// <summary>Steps an element of a view of the first of two numbers and gives back that number, or a value from the handler.</summary>
  private void StepsAView(int index, int handled) {
    var n = new IrLocal("n", IrType.I32);
    var numbers = new IrLocal("numbers", _numbers);
    var view = new IrLocal("view", IrType.Span(IrType.I32));
    this.Runs(n, [numbers, view],
      new IrDeclare(numbers, new IrNewArray(_numbers, I32(2))),
      new IrStore(new IrLocalRef(numbers), I32(0), new IrLocalRef(n)),
      new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [new IrLocalRef(numbers), I32(0), I32(1)])),
      new IrTry(new IrBlock([new IrExprStmt(new IrStep(new IrArrayLoad(new IrLocalRef(view), I32(index)), true, true, false))]), [new IrCatch(IrExceptionClass.IndexOutOfRangeException, null, null, new IrBlock([new IrReturn(I32(handled))]))], null),
      new IrReturn(new IrArrayLoad(new IrLocalRef(numbers), I32(0))));
  }

  [Given("^a module whose function makes an array of 16 numbers and one as long as that and adds their lengths$")]
  public void LengthsThatCannotBeNegative() {
    var first = new IrLocal("first", _numbers);
    IrExpr length = new IrArrayLength(new IrLocalRef(first));
    this.Runs(new("n", IrType.I32), [first],
      new IrDeclare(first, new IrNewArray(_numbers, I32(16))),
      new IrReturn(new IrBinary(IrBinaryOp.Add, length, new IrArrayLength(new IrNewArray(_numbers, length)))));
  }

  [Given("^a module whose function makes an array of n numbers and gives -1 from the handler of the overflow$")]
  public void ALengthThatMayBeNegative() {
    var n = new IrLocal("n", IrType.I32);
    this.Runs(n, [],
      new IrTry(new IrBlock([new IrReturn(new IrArrayLength(new IrNewArray(_numbers, new IrLocalRef(n))))]), [new IrCatch(IrExceptionClass.OverflowException, null, null, new IrBlock([new IrReturn(I32(-1))]))], null),
      new IrReturn(I32(0)));
  }

  private void Runs(IrLocal parameter, IrLocal[] locals, params IrStmt[] body)
    => this._module = new("Steps", [new IrFunction("Run", true, IrType.I32, [parameter], locals, new IrBlock(body))]);

  [When("^it is translated to JVM bytecode and run by java with the bytes ([0-9 ]+)$")]
  public void RunBytes(string bytes) => this.Run($"new byte[] {{ {bytes.Replace(" ", ", ", StringComparison.Ordinal)} }}");

  [When("^it is translated to JVM bytecode and run by java with (-?[0-9]+)$")]
  public void Run(string argument) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-steps-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        public class Harness {
          public static void main(String[] args) { System.out.println(Steps.Run({{argument}})); }
        }
        """);
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
      this._listing = Succeeds("javap", ["-p", "-c", "Steps.class"], work).Split('\n');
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
  public void Prints(string expected) => Assert.That(this._printed, Is.EqualTo(expected));

  [Then("^java prints (-[0-9]+)$")]
  public void PrintsANegativeNumber(string expected) => this.Prints(expected);

  [Then("^the class has ([0-9]+) of \"([a-z0-9_]+)\" and ([0-9]+) of \"([a-z0-9_]+)\"$")]
  public void Has(int count, string instruction, int otherCount, string other) {
    this.Has(count, instruction);
    this.Has(otherCount, other);
  }

  [Then("^the class has ([0-9]+) of \"([a-z0-9]+)\"$")]
  public void Has(int count, string instruction)
    => Assert.That(this._listing.Count(line => Regex.IsMatch(line, $@":\s+{instruction}\b")), Is.EqualTo(count), instruction);

}
