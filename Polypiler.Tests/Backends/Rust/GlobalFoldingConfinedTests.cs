using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The first value of a global array whose initializer the effect summary takes for the worst case
/// (#2534): an initializer that fills an array, builds a list or is handed the array of an earlier global
/// is folded where it and the functions it calls only compute and write no element of a type the arrays
/// of the globals it reads hold.
/// </summary>
[TestFixture]
public sealed class GlobalFoldingConfinedTests {

  private static readonly IrType Bytes = IrType.Array(IrType.U8);
  private static readonly IrType Words = IrType.Array(IrType.U32);
  private const string Refusal = "a global array of the type u8[] without a first value of a known length";

  private static IrConst U8(long value) => new(IrType.U8, value);
  private static IrConst U32(long value) => new(IrType.U32, value);
  private static IrConst I32(long value) => new(IrType.I32, value);

  /// <summary>
  /// A module with a table <c>MADE = make(argument)</c>, where <c>make</c> makes an array of two bytes,
  /// fills it with 0, runs the statements given and returns it; <c>f</c> reads its first element.
  /// </summary>
  private static IrModule Module(IrType parameterType, IrExpr argument, IReadOnlyList<IrGlobal> before, IReadOnlyList<IrLocal> locals, params IrStmt[] statements) {
    var source = new IrLocal("source", parameterType);
    var table = new IrLocal("table", Bytes);
    var make = new IrFunction("make", false, Bytes, [source], [table, .. locals], new IrBlock([
      new IrDeclare(table, new IrNewArray(Bytes, I32(2))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [new IrLocalRef(table), U8(0)])),
      .. statements,
      new IrStore(new IrLocalRef(table), I32(1), U8(9)),
      new IrReturn(new IrLocalRef(table))]));
    var made = new IrGlobal("MADE", Bytes, new IrCall("make", Bytes, [argument]));
    var read = new IrFunction("f", true, IrType.U8, [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrGlobalRef(made), I32(0)))]));
    return new IrModule("Tables", [make, read]) { Globals = [.. before, made] };
  }

  private static IrGlobal Earlier() => new("EARLIER", Words, new IrIntrinsic(IrIntrinsicOp.ArrayOf, Words, [U32(5), U32(6)]));

  private static IrModule WithEarlier(IReadOnlyList<IrLocal> locals, params IrStmt[] statements) {
    var earlier = Earlier();
    return Module(Words, new IrGlobalRef(earlier), [earlier], locals, statements);
  }

  private static IReadOnlyList<string> Problems(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return [.. RustCrates.Check(module).Select(diagnostic => diagnostic.Message)];
  }

  [Test]
  public void ATableFilledFromAnEarlierGlobalsArray_IsItsConstant() {
    var text = RustCrates.ModuleText(RustCrates.Emit(WithEarlier([])));
    Assert.That(text, Does.Contain("static MADE: [u8; 2] = [0, 9];").And.Not.Contains("Mutex"), text);
  }

  [Test]
  public void ATableBuiltBesideAListOfItsOwn_IsItsConstant() {
    var list = new IrLocal("list", IrType.List(IrType.U8));
    var module = WithEarlier([list],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), U8(3)])));
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("static MADE: [u8; 2] = [0, 9];").And.Not.Contains("Mutex"), text);
  }

  /// <summary>Each statement may write the earlier global's array, or is seen: the table is refused as before.</summary>
  private static IEnumerable<TestCaseData> Unconfined() {
    var source = new IrLocalRef(new IrLocal("source", Words));
    var words = new IrLocal("words", IrType.List(IrType.U32));
    yield return new TestCaseData(new IrLocal[0], new IrStmt[] { new IrStore(source, I32(0), U32(7)) }).SetName("AStoreIntoAnElementOfTheTypeTheGlobalHolds");
    yield return new TestCaseData(new IrLocal[0], new IrStmt[] { new IrExprStmt(new IrStep(new IrArrayLoad(source, I32(0)), true, false, false)) }).SetName("AStepOfSuchAnElement");
    yield return new TestCaseData(new[] { words }, new IrStmt[] {
      new IrDeclare(words, new IrCollection(IrCollectionOp.ListNew, words.Type, [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(words), U32(1)])) }).SetName("AListOfSuchElementsChanged");
    yield return new TestCaseData(new IrLocal[0], new IrStmt[] { new IrWriteLine(new IrStrConst("x")) }).SetName("ALineWritten");
    yield return new TestCaseData(new IrLocal[0], new IrStmt[] {
      new IrExprStmt(new IrBlockValue(new IrBlock([new IrWriteLine(new IrStrConst("x"))]), I32(0))) }).SetName("ALineWrittenInsideAnExpression");
  }

  [TestCaseSource(nameof(Unconfined))]
  public void AnInitializerThatMayWriteTheGlobalsArrayOrIsSeen_IsNotFolded(IrLocal[] locals, IrStmt[] statements)
    => Assert.That(Problems(WithEarlier(locals, statements)), Has.Some.Contains(Refusal));

  [Test]
  public void AnInitializerHandedABigInt_IsNotFolded() {
    var big = new IrGlobal("BIG", IrType.BigInt, new IrBigConst(5));
    Assert.That(Problems(Module(IrType.BigInt, new IrGlobalRef(big), [big], [])), Has.Some.Contains(Refusal));
  }

  [Test]
  public void ATableALaterInitializerHandsToACall_IsNotFolded() {
    var module = WithEarlier([]);
    var made = module.Globals.Single(global => global.Name == "MADE");
    var given = new IrLocal("given", Bytes);
    var copy = new IrFunction("copy", false, Bytes, [given], [], new IrBlock([new IrReturn(new IrLocalRef(given))]));
    var later = new IrGlobal("LATER", Bytes, new IrCall("copy", Bytes, [new IrGlobalRef(made)]));
    var read = new IrFunction("g", true, IrType.U8, [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrGlobalRef(later), I32(0)))]));
    module = module with { Functions = [.. module.Functions, copy, read], Globals = [.. module.Globals, later] };
    Assert.That(Problems(module), Has.Some.Contains(Refusal));
  }

}
