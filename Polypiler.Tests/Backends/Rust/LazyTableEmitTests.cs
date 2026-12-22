using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A table a function makes that is not computed ahead is made on first use, in a <c>LazyLock</c> (#2622), where that gives
/// what the module's start gives: the call is handed constants and tables nothing writes, reads nothing that changes, and
/// writes only the elements of arrays its functions make or are handed new. <c>make</c> reads a table of the element type it
/// writes, which keeps the module from computing it ahead.
/// </summary>
[TestFixture]
public sealed class LazyTableEmitTests {

  private static readonly IrType Bytes = IrType.Array(IrType.U8);
  private const string Refusal = "a global array of the type u8[] without a first value of a known length' cannot be expressed in Rust profile 'rust2024' (in the global 'MADE')";

  private static IrConst U8(long value) => new(IrType.U8, value);
  private static IrConst I32(long value) => new(IrType.I32, value);

  private static readonly IrGlobal Source = new("SOURCE", Bytes, new IrIntrinsic(IrIntrinsicOp.ArrayOf, Bytes, [U8(1), U8(2)]));
  private static readonly IrGlobal Other = new("OTHER", Bytes, new IrIntrinsic(IrIntrinsicOp.ArrayOf, Bytes, [U8(3), U8(4)]));
  private static readonly IrGlobal Counter = new("COUNTER", IrType.I32, I32(0));

  /// <summary>
  /// <c>MADE = make(argument)</c>, where <c>make(source)</c> makes an array of two bytes, gives its first element the second of
  /// <c>source</c>, runs the statements given and returns it; <c>f</c> reads <c>MADE</c>, <c>bump</c> assigns <c>COUNTER</c> and
  /// writes <c>OTHER</c>.
  /// </summary>
  private static IrModule Module(IrExpr? argument, IReadOnlyList<IrFunction> helpers, IReadOnlyList<IrLocal> locals, params IrStmt[] statements) {
    var source = new IrLocal("source", Bytes);
    var table = new IrLocal("table", Bytes);
    var make = new IrFunction("make", false, Bytes, [source], [table, .. locals], new IrBlock([
      new IrDeclare(table, new IrNewArray(Bytes, I32(2))),
      new IrStore(new IrLocalRef(table), I32(0), new IrArrayLoad(new IrLocalRef(source), I32(1))),
      .. statements,
      new IrReturn(new IrLocalRef(table))]));
    var made = new IrGlobal("MADE", Bytes, new IrCall("make", Bytes, [argument ?? new IrGlobalRef(Source)]));
    var read = new IrFunction("f", true, IrType.U8, [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrGlobalRef(made), I32(0)))]));
    var bump = new IrFunction("bump", true, IrType.Void, [], [], new IrBlock([
      new IrGlobalAssign(Counter, I32(1)),
      new IrStore(new IrGlobalRef(Other), I32(1), U8(5))]));
    return new IrModule("Tables", [make, read, bump, .. helpers]) { Globals = [Source, Other, Counter, made] };
  }

  private static IReadOnlyList<string> Problems(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return [.. RustCrates.Check(module).Select(diagnostic => diagnostic.Message)];
  }

  /// <summary><c>low(p)</c> writes the first element of its parameter, as the low part of a double-double is written.</summary>
  private static IrFunction Low() {
    var target = new IrLocal("target", Bytes);
    return new IrFunction("low", false, IrType.Void, [target], [], new IrBlock([new IrStore(new IrLocalRef(target), I32(0), U8(7))]));
  }

  /// <summary><c>pass(p)</c> hands its parameter on to <c>low</c>.</summary>
  private static IrFunction Pass() {
    var given = new IrLocal("given", Bytes);
    return new IrFunction("pass", false, IrType.Void, [given], [], new IrBlock([new IrExprStmt(new IrCall("low", IrType.Void, [new IrLocalRef(given)]))]));
  }

  [Test]
  public void ATableReadFromAnotherTable_IsMadeOnFirstUse() {
    var text = RustCrates.ModuleText(RustCrates.Emit(Module(null, [], [])));
    Assert.That(text, Does.Match(@"static MADE: LazyLock<Mutex<Vec<u8>>> =\s+LazyLock::new\(\|\| Mutex::new\(make\("), text);
  }

  /// <summary>A helper writes an array the function makes, handed to it directly, as a new array, or through another helper's parameter.</summary>
  [Test]
  public void AHelperThatWritesANewArrayItIsHanded_IsMadeOnFirstUse() {
    var scratch = new IrLocal("scratch", Bytes);
    var module = Module(null, [Low(), Pass()], [scratch],
      new IrDeclare(scratch, new IrNewArray(Bytes, I32(1))),
      new IrExprStmt(new IrCall("low", IrType.Void, [new IrLocalRef(scratch)])),
      new IrExprStmt(new IrCall("pass", IrType.Void, [new IrLocalRef(scratch)])),
      new IrExprStmt(new IrCall("low", IrType.Void, [new IrNewArray(Bytes, I32(1))])),
      new IrExprStmt(new IrStep(new IrArrayLoad(new IrLocalRef(scratch), I32(0)), true, false, false)));
    Assert.That(Problems(module), Is.Empty);
  }

  private static IEnumerable<TestCaseData> Unalike() {
    var source = new IrLocalRef(new IrLocal("source", Bytes));
    yield return new TestCaseData(null, new IrFunction[0], new IrStmt[] { new IrStore(source, I32(0), U8(1)) }).SetName("ACallThatStoresIntoTheTableItIsHanded_IsRefused");
    yield return new TestCaseData(null, new IrFunction[0], new IrStmt[] { new IrExprStmt(new IrStep(new IrArrayLoad(source, I32(0)), true, false, false)) }).SetName("ACallThatStepsAnElementOfTheTableItIsHanded_IsRefused");
    yield return new TestCaseData(null, new IrFunction[0], new IrStmt[] { new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [source, U8(1)])) }).SetName("ACallThatFillsAnArray_IsRefused");
    yield return new TestCaseData(null, new[] { Low() }, new IrStmt[] { new IrExprStmt(new IrCall("low", IrType.Void, [source])) }).SetName("AHelperHandedTheTableToWrite_IsRefused");
    yield return new TestCaseData(null, new[] { Low(), Pass() }, new IrStmt[] { new IrExprStmt(new IrCall("pass", IrType.Void, [source])) }).SetName("AHelperHandedTheTableToHandOnToWrite_IsRefused");
    yield return new TestCaseData(new IrGlobalRef(Other), new IrFunction[0], new IrStmt[0]).SetName("ACallHandedATableTheModuleWrites_IsRefused");
    yield return new TestCaseData(null, new[] { Low() }, new IrStmt[] { new IrExprStmt(new IrCall("low", IrType.Void, [source])), new IrExprStmt(new IrCall("low", IrType.Void, [source])) }).SetName("AHelperHandedTheTableTwiceToWrite_IsRefused");
  }

  [TestCaseSource(nameof(Unalike))]
  public void AFirstValueMadeLaterThanTheSourceMakesIt_IsRefused(IrExpr? argument, IrFunction[] helpers, IrStmt[] statements)
    => Assert.That(Problems(Module(argument, helpers, [], statements)), Has.Some.Contains(Refusal));

}
