using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The code units of a string a loop walks are taken once in front of it (#4245). The packages are built and run in
/// <c>tests/features/lang/go/be-go-text-loops.feature</c>.
/// </summary>
[TestFixture]
public sealed class TextUnitTests {

  private static readonly IrLocal _s = L("s", IrType.String);

  private static readonly IrLocal _r = L("r", IrType.String);

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static readonly IrLocal _t = L("t", IrType.I32);

  private static readonly IrLocal _i = L("i", IrType.I32);

  private static readonly IrLocal _k = L("k", IrType.I32);

  private static readonly IrLocal _length = L("length", IrType.I32);

  private static IrIntrinsic Length(IrLocal text) => new(IrIntrinsicOp.StrLength, IrType.I32, [R(text)]);

  private static IrIntrinsic Unit(IrLocal text, IrExpr index) => new(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [R(text), index]);

  private static IrExpr Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrAssign Add(IrExpr value) => new(_t, Plus(R(_t), value.Type == IrType.I32 ? value : new IrConvert(IrType.I32, value)));

  private static IrAssign Step(IrLocal counter, long by = 1) => new(counter, Plus(R(counter), I(by)));

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrStmt[] Loop(IrExpr bound, params IrStmt[] body) => Loop(_i, bound, body);

  private static IrStmt[] Loop(IrLocal counter, IrExpr bound, params IrStmt[] body)
    => [new IrDeclare(counter, I(0)), new IrFor(Less(R(counter), bound), Block(body), Block(Step(counter)))];

  private static IrModule Module(params IrStmt[] body) => new("M", [Function("f", IrType.I32, [_s, _n], [new IrDeclare(_t, I(0)), .. body, new IrReturn(R(_t))])]);

  /// <summary>The Go of a function of a string and a number, without the declaration of the sum and its return.</summary>
  private static string Text(params IrStmt[] body) {
    var text = Emit(GoTextUnits.Run(Module(body)));
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\treturn t\n}\n", start, StringComparison.Ordinal)].Replace("\tvar t int32\n", "", StringComparison.Ordinal).Replace("\n\t", "\n", StringComparison.Ordinal).Trim('\n', '\t');
  }

  private static bool IsLeft(IrModule module) => ReferenceEquals(GoTextUnits.Run(module), module);

  private static bool IsLeft(params IrStmt[] body) => IsLeft(Module(body));

  private static int Taken(params IrStmt[] body) => Taken(Module(body));

  private static int Taken(IrModule module) => GoTextUnits.Run(module).Functions.SelectMany(function => IrTree.Nodes(function.Body)).Count(node => node is IrIntrinsic { Op: IrIntrinsicOp.StrToCodeUnits });

  [Test]
  public void ALoopOverTheUnits_TakesThemOnce() => Assert.Multiple(() => {
    Assert.That(Text(Loop(Length(_s), Add(Unit(_s, R(_i))))), Is.EqualTo("units := utf16.Encode([]rune(s))\nfor _, x := range units {\n\tt += int32(x)\n}"));
    Assert.That(Text(new IrDeclare(_i, I(0)), new IrWhile(Less(R(_i), Length(_s)), Block(Add(Unit(_s, R(_i))), Step(_i, 2)))), Does.StartWith("units := utf16.Encode([]rune(s))\n").And.Contain("units[i]").And.Contain("len(units)"));
  });

  /// <summary>C# reads a <c>char</c>, a type of its own beside the 16 bits JavaScript reads.</summary>
  [Test]
  public void AUnit_KeepsTheTypeItIsReadWith() {
    var type = IrType.U16.As(IrLogicalType.Char);
    var letter = L("c", type);
    IrStmt read = new IrDeclare(letter, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, type, [R(_s), R(_i)]));
    var alone = GoTextUnits.Run(Module(Loop(Length(_s), read, Add(R(letter)))));
    var both = GoTextUnits.Run(Module(Loop(Length(_s), read, Add(R(letter)), Add(Unit(_s, R(_i))))));
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(alone), Is.Empty);
      Assert.That(alone.Functions[0].Locals.Single(local => local.Name == "units").Type, Is.EqualTo(IrType.Array(type)));
      Assert.That(Emit(alone), Does.Contain("for _, c := range units {\n\t\tt += int32(c)\n"));
      Assert.That(IrVerifier.Verify(both), Is.Empty);
      Assert.That(Emit(both), Does.Not.Contain("plyCodeUnitAt"));
    });
  }

  [Test]
  public void TheVariableOfTheLength_GoesWhereNothingElseReadsIt() => Assert.Multiple(() => {
    var declared = new IrDeclare(_length, Length(_s));
    Assert.That(Text([declared, .. Loop(R(_length), Add(Unit(_s, R(_i))))]), Does.Not.Contain("length"));
    Assert.That(Text([declared, .. Loop(R(_length), Add(Unit(_s, R(_i)))), Add(R(_length))]), Does.Contain("t += int32(len(units))"));
    Assert.That(Text([.. Loop(Length(_s), Add(Unit(_s, R(_i)))), declared, .. Loop(_k, R(_length), Add(Unit(_s, R(_k))))]), Does.Not.Contain("length").And.Not.Contain("units["), "behind the first loop");
    var written = Text([declared, .. Loop(R(_length), Add(Unit(_s, R(_i)))), new IrAssign(_s, new IrStrConst("é")), Add(R(_length))]);
    Assert.That(written, Does.Contain("length := int32(len(units))"), "the length of the string as it was");
    Assert.That(Text([declared, new IrIf(Less(R(_n), I(3)), Block(new IrAssign(_length, R(_n))), null), .. Loop(R(_length), Add(Unit(_s, R(_i))))]), Does.Contain("length = n"), "a length that is made shorter");
  });

  [Test]
  public void ALengthAskedForEarlier_IsThatOfTheUnits()
    => Assert.That(Text([new IrDeclare(_length, Length(_s)), Add(R(_n)), .. Loop(R(_length), Add(Unit(_s, R(_i))))]), Is.EqualTo("units := utf16.Encode([]rune(s))\nt += n\nfor _, x := range units {\n\tt += int32(x)\n}"));

  [Test]
  public void EveryLoopUpToTheNextWrite_ReadsTheSameUnits() => Assert.Multiple(() => {
    Assert.That(Taken([.. Loop(Length(_s), Add(Unit(_s, R(_i)))), .. Loop(_k, Length(_s), Add(Unit(_s, R(_k))))]), Is.EqualTo(1));
    var twice = Text([.. Loop(Length(_s), Add(Unit(_s, R(_i)))), new IrAssign(_s, new IrStrConst("é")), .. Loop(_k, Length(_s), Add(Unit(_s, R(_k))), Add(Unit(_s, I(0))))]);
    Assert.That(twice, Does.Contain("utf16.Encode([]rune(s))").And.Contain("units"));
    Assert.That(Taken([.. Loop(Length(_s), Add(Unit(_s, R(_i)))), new IrAssign(_s, new IrStrConst("é")), .. Loop(_k, Length(_s), Add(Unit(_s, R(_k))))]), Is.EqualTo(2));
  });

  [Test]
  public void ALoopInALoop_TakesTheUnitsInFrontOfTheOuterOne() {
    var inner = Loop(_k, Length(_s), Add(Unit(_s, R(_k))));
    var changing = Loop(R(_n), [.. inner, new IrAssign(_s, new IrStrConst("é"))]);
    Assert.Multiple(() => {
      Assert.That(Text(Loop(R(_n), inner)), Does.StartWith("units := utf16.Encode([]rune(s))\n"));
      Assert.That(Text(changing), Does.StartWith("for ").And.Contain("\tunits := utf16.Encode([]rune(s))\n\tfor _, x := range units {"), "the string is another in the next pass");
    });
  }

  [Test]
  public void ACounterInTheBlockOfItsLoop_StaysThere()
    => Assert.That(Text(Block(Loop(Length(_s), Add(Unit(_s, R(_i)))))), Does.Contain("utf16.Encode([]rune(s))").And.Not.Contain("plyCodeUnitAt"));

  [Test]
  public void AVariableThatNamesTheString_IsTheString() {
    IrStmt[] Read(IrLocal copy, params IrStmt[] behind) => [new IrDeclare(copy, R(_s)), Add(Unit(copy, R(_i))), .. behind];
    var second = L("r$2", IrType.String);
    var renamed = Loop(R(_n), [new IrDeclare(_r, R(_s)), new IrAssign(_s, new IrStrConst("é")), .. Loop(_k, Length(_r), Add(Unit(_r, R(_k))))]);
    Assert.Multiple(() => {
      Assert.That(Text(Loop(Length(_s), [.. Read(_r), .. Read(second)])), Does.Not.Contain("plyCodeUnitAt").And.Not.Contain("r :="));
      Assert.That(Text(Loop(Length(_s), Read(_r, new IrIf(Less(R(_n), I(3)), Block(Add(Unit(_r, I(0)))), null)))), Does.Not.Contain("plyCodeUnitAt"));
      Assert.That(Text(Block(new IrDeclare(_r, R(_s)), Add(Unit(_r, I(0)))), Block(Loop(Length(_s), Add(Unit(_s, R(_i)))))), Does.Contain("range"), "a copy in a block of its own");
      Assert.That(Taken(renamed), Is.EqualTo(1));
      Assert.That(Text(renamed), Does.Contain("r := s"), "the string it names is written while it is read");
      Assert.That(Text(Loop(Length(_s), Read(_r, new IrAssign(_r, new IrStrConst("é")), Add(Length(_r))))), Does.Contain("r = "), "a variable of its own");
    });
  }

  [Test]
  public void NamesInUse_AreNotTakenAgain() {
    var units = L("units", IrType.I32);
    var second = L("units$2", IrType.I32);
    var module = GoTextUnits.Run(Module([new IrDeclare(units, I(1)), new IrDeclare(second, I(2)), .. Loop(Length(_s), Add(Unit(_s, R(_i)))), Add(R(units)), Add(R(second))]));
    Assert.That(module.Functions[0].Locals.Select(local => local.Name), Does.Contain("units$3").And.Exactly(1).EqualTo("units"));
  }

  [Test]
  public void ALoopThatMayStopEarly_OrDoesNotReadTheUnits_Stays() => Assert.Multiple(() => {
    var space = Bin(IrBinaryOp.Equal, Unit(_s, R(_i)), C(IrType.U16, 32));
    Assert.That(IsLeft(new IrDeclare(_i, I(0)), new IrWhile(Bin(IrBinaryOp.LogicalAnd, Less(R(_i), Length(_s)), space), Block(Add(Unit(_s, R(_i))), Step(_i)))), "the condition reads them");
    Assert.That(IsLeft(Loop(R(_n), Add(Unit(_s, R(_i))))), "up to a number");
    Assert.That(IsLeft([.. Loop(Length(_s), Add(R(_i))), Add(Unit(_s, I(0)))]), "one unit behind the loop");
    Assert.That(IsLeft([.. Loop(Length(_s), Add(R(_i)))]), "no unit");
    Assert.That(IsLeft(Add(Unit(_s, I(0)))), "no loop");
  });

  [Test]
  public void AStringThatIsNotTheSameInEveryPass_Stays() => Assert.Multiple(() => {
    Assert.That(IsLeft(Loop(Length(_s), Add(Unit(_s, R(_i))), new IrAssign(_s, new IrStrConst("é")))), "written in the loop");
    var closure = new IrLambda(IrType.Function(IrType.I32), [_s], [], [], Block(new IrReturn(Length(_s))));
    var held = L("held", closure.Type);
    Assert.That(IsLeft([new IrDeclare(held, closure), .. Loop(Length(_s), Add(Unit(_s, R(_i))))]), "captured");
    var ofParts = new IrBlockValue(Block(new IrDeclare(_k, I(3))), R(_k));
    Assert.That(IsLeft([Add(ofParts), .. Loop(Length(_s), Add(Unit(_s, R(_i))))]), "a block value");
  });

  [Test]
  public void AStringThatMayBeNull_IsNotReadEarly() {
    var module = Module(Loop(Length(_s), Add(Unit(_s, R(_i)))));
    var called = module with { Functions = [.. module.Functions, Function("g", IrType.I32, [], new IrReturn(new IrCall("f", IrType.I32, [new IrNull(IrType.String), I(1)])))] };
    Assert.Multiple(() => {
      Assert.That(IsLeft(called));
      Assert.That(IsLeft(module), Is.False);
    });
  }

  [Test]
  public void TheSwitches_LeaveTheLoop() {
    var read = new IrIf(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(0)), Less(R(_i), Length(_s))), Block(Add(Unit(_s, R(_i)))), null);
    var module = Module(Loop(Length(_s), read));
    string Text(TargetPassOptions passes) => GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.Single(file => file.Content.Contains("func F(", StringComparison.Ordinal)).Content;
    TargetPassOptions Without(PassEntry pass) => new() { Disabled = new HashSet<string> { pass.Id } };
    Assert.Multiple(() => {
      Assert.That(Text(TargetPassOptions.Default), Does.Contain("units := utf16.Encode([]rune(s))\n").And.Not.Contain("i >= 0"));
      Assert.That(Text(TargetPassOptions.None), Does.Contain("i >= 0 && i < plyUTF16Len(s)").And.Contain("plyCodeUnitAt(s, "));
      Assert.That(Text(Without(GoEmitter.KnownBounds)), Does.Contain("i >= 0"));
      Assert.That(Text(Without(GoEmitter.DecidedConditions)), Does.Contain("i >= 0"));
      Assert.That(Text(Without(GoEmitter.LoopLengths)), Does.Contain("plyCodeUnitAt(s, ").And.Not.Contain("i >= 0"));
      Assert.Throws<ArgumentNullException>(() => GoTextUnits.Run(null!));
    });
  }

  /// <summary>The array of units is ranged over by its elements although the loop writes others of its type; not where something else holds it.</summary>
  [Test]
  public void TheUnits_HaveNoOtherName() {
    var words = IrType.Array(IrType.U16);
    var units = L("units", words);
    var other = L("other", words);
    var taken = new IrDeclare(units, new IrIntrinsic(IrIntrinsicOp.StrToCodeUnits, words, [R(_s)]));
    var output = new IrDeclare(other, new IrNewArray(words, R(_n)));
    IrStmt[] Copy(params IrStmt[] before) => [taken, output, .. before, .. Loop(new IrArrayLength(R(units)), new IrStore(R(other), R(_i), new IrArrayLoad(R(units), R(_i))))];
    Assert.Multiple(() => {
      Assert.That(Emit(Module(Copy())), Does.Contain(" := range units {").And.Not.Contain("units[i]"));
      Assert.That(Emit(Module(Copy(new IrAssign(other, R(units))))), Does.Contain("units[i]"), "another name");
      Assert.That(Emit(Module(Copy(new IrAssign(units, R(other))))), Does.Contain("units[i]"), "another array");
    });
  }

}
