using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-bounds.feature</c> (#3133, #4748): the emitted class run by a Java program and listed by javap.</summary>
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

  private static readonly IrConvert _unsigned = new(IrType.U32, new IrLocalRef(_n), IrConversion.Wrap);

  private void ReturnsUnsigned(IrBinaryOp op, IrExpr left, uint divisor)
    => this.Runs([], new IrReturn(new IrConvert(IrType.I32, new IrBinary(op, left, new IrConst(IrType.U32, divisor)), IrConversion.Wrap)));

  [Given(@"^a module whose function gives the remainder of the unsigned number n \* 3 by ([0-9]+)$")]
  public void AnUnsignedRemainder(uint divisor) => this.ReturnsUnsigned(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Multiply, _unsigned, new IrConst(IrType.U32, 3)), divisor);

  [Given("^a module whose function divides the unsigned number n by ([0-9]+)$")]
  public void AnUnsignedQuotient(uint divisor) => this.ReturnsUnsigned(IrBinaryOp.Divide, _unsigned, divisor);

  private static IrExpr Wide(IrLocal local, long factor) => new IrBinary(IrBinaryOp.Multiply, new IrConvert(IrType.I64, new IrLocalRef(local), IrConversion.Wrap), new IrConst(IrType.I64, factor));

  private static IrAssign Add(IrLocal local, IrExpr value) => new(local, new IrBinary(IrBinaryOp.Add, new IrLocalRef(local), value));

  /// <summary>A loop that counts from 0 up to one below the limit.</summary>
  private static IrStmt[] Count(IrLocal counter, IrExpr limit, params IrStmt[] body) => [
    new IrDeclare(counter, new IrConst(IrType.I32, 0)),
    new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(counter), limit), new IrBlock(body), new IrBlock([Add(counter, new IrConst(IrType.I32, 1))]))
  ];

  private void Runs(IrLocal[] locals, params IrStmt[] body) => this._module = new("Bounds", [new IrFunction("Run", true, IrType.I32, [_n], locals, new IrBlock(body))]);

  [Given(@"^a module whose function adds n to the 32 numbers of an array at r \* 8 \+ c, r below 4 and c below 8$")]
  public void TwoCounters() {
    var (row, column, fill, sum, data) = (new IrLocal("r", IrType.I32), new IrLocal("c", IrType.I32), new IrLocal("fill", IrType.I32), new IrLocal("sum", IrType.I32), new IrLocal("data", IrType.Array(IrType.I32)));
    var index = new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.Add, Wide(row, 8), Wide(column, 1)), IrConversion.Trap);
    this.Runs([row, column, fill, sum, data], [
      new IrDeclare(sum, new IrLocalRef(_n)),
      new IrDeclare(data, new IrNewArray(data.Type, new IrConst(IrType.I32, 32))),
      .. Count(fill, new IrConst(IrType.I32, 32), new IrStore(new IrLocalRef(data), new IrLocalRef(fill), new IrLocalRef(fill))),
      .. Count(row, new IrConst(IrType.I32, 4), Count(column, new IrConst(IrType.I32, 8), Add(sum, new IrArrayLoad(new IrLocalRef(data), index)))),
      new IrReturn(new IrLocalRef(sum))
    ]);
  }

  [Given("^a module whose function converts 65536 times each number below n to int$")]
  public void ACounterWithoutALimit() {
    var (counter, last) = (new IrLocal("i", IrType.I32), new IrLocal("last", IrType.I32));
    this.Runs([counter, last], [
      new IrDeclare(last, new IrConst(IrType.I32, 0)),
      .. Count(counter, new IrLocalRef(_n), new IrAssign(last, new IrConvert(IrType.I32, Wide(counter, 65_536), IrConversion.Trap))),
      new IrReturn(new IrLocalRef(last))
    ]);
  }

  /// <summary>The remainder by 5 of a sum in 64 bits, cut to an <c>i32</c>.</summary>
  private static IrConvert RemainderBy5(IrLocal local, long added)
    => new(IrType.I32, new IrBinary(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I64, new IrLocalRef(local), IrConversion.Wrap), new IrConst(IrType.I64, added)), new IrConst(IrType.I64, 5)), IrConversion.Wrap);

  [Given(@"^a module whose function adds up n times the remainder of x \+ 4 by 5 in 64 bits, x below 5$")]
  public void TheRemainderOfACounter() {
    var (counter, sum) = (new IrLocal("x", IrType.I32), new IrLocal("sum", IrType.I32));
    this.Runs([counter, sum], [
      new IrDeclare(sum, new IrConst(IrType.I32, 0)),
      .. Count(counter, new IrConst(IrType.I32, 5), Add(sum, new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_n), RemainderBy5(counter, 4)))),
      new IrReturn(new IrLocalRef(sum))
    ]);
  }

  [Given(@"^a module whose function gives the remainder of n \+ 1 by 5 in 64 bits$")]
  public void TheRemainderOfASum() => this.Runs([], new IrReturn(RemainderBy5(_n, 1)));

  [Given(@"^a module whose function gives the remainder of n \+ 1 by 5$")]
  public void TheRemainderOfAnySum() => this.Returns(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_n), new IrConst(IrType.I32, 1)), new IrConst(IrType.I32, 5));

  [Given("^a module whose function gives the Fletcher-16 checksum of the first n letters$")]
  public void AChecksum() {
    var (index, first, second) = (new IrLocal("i", IrType.I32), new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    IrBinary Modulo(IrLocal sum, IrExpr value) => new(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Add, new IrLocalRef(sum), value), new IrConst(IrType.I32, 255));
    var letter = new IrBinary(IrBinaryOp.And, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 'a')), new IrConst(IrType.I32, 255));
    this.Runs([index, first, second], [
      new IrDeclare(first, new IrConst(IrType.I32, 0)),
      new IrDeclare(second, new IrConst(IrType.I32, 0)),
      .. Count(index, new IrLocalRef(_n), new IrAssign(first, Modulo(first, letter)), new IrAssign(second, Modulo(second, new IrLocalRef(first)))),
      new IrReturn(new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.ShiftLeft, new IrLocalRef(second), new IrConst(IrType.I32, 8)), new IrLocalRef(first)))
    ]);
  }

  [When("^it is translated to JVM bytecode and run by java with (-?[0-9]+) and ([0-9]+)$")]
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
      this._printed = JvmTools.Harness(work).Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
      this._listing = JvmTools.Listing(work, ["-c", "Bounds.class"]);
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Then("^java prints \"?([^\" ]+)\"? and (-?[0-9]+)$")]
  public void Prints(string first, string second) => Assert.That(this._printed, Is.EqualTo(new[] { first, second }));

  [Then("^the function has no \"([a-z0-9]+)\" and no \"([a-z0-9]+)\"$")]
  public void HasNeither(string first, string second) => Assert.That(this._listing, Does.Not.Contain(first).And.Not.Contain(second));

  [Then("^the function never calls \"([A-Za-z]+)\"$")]
  public void NeverCalls(string name) => Assert.That(this._listing, Does.Not.Contain(name));

  [Then("^the function calls \"([A-Za-z]+)\"$")]
  public void Calls(string name) => Assert.That(this._listing, Does.Contain(name));

  [Then("^the function has an \"([a-z]+)\"$")]
  public void Has(string instruction) => Assert.That(this._listing, Does.Contain(instruction));

}
