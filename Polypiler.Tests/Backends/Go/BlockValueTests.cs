using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Statements inside expressions in Go (#3044): where they stand, which operands wait in a variable, and what stays a
/// function literal. <c>be-go-block-values.feature</c> compares what the packages compute with .NET and node.
/// </summary>
[TestFixture]
public sealed class BlockValueTests {

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _y = L("y", IrType.I32);

  private static readonly IrLocal _s = L("s", IrType.String);

  private static readonly IrNull _null = new(IrType.String);

  /// <summary>What legalization makes of a block value: the call of a lambda that runs the statements and returns the value.</summary>
  private static IrInvoke In(IrExpr value, params IrStmt[] body)
    => new(value.Type, IrLambda.Of([], value.Type, [.. body.SelectMany(Declared)], Block([.. body, new IrReturn(value)])), []);

  private static IrLocal[] Declared(IrStmt statement) => statement switch {
    IrDeclare declaration => [declaration.Local],
    IrForEachCollection loop => [loop.Element!],
    IrTry attempt => [attempt.Catches[0].Local!],
    _ => []
  };

  private static string Text(IrType result, IrLocal[] parameters, params IrStmt[] body) => Emit(new IrModule("M", [Function("f", result, parameters, body)]));

  private static string Value(IrExpr value, params IrLocal[] parameters) => Text(value.Type, parameters, new IrReturn(value)).Split(" {\n", 2)[1].Split("\n}\n")[0];

  private static IrBinary Sum(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrAssign Seven(IrLocal local) => new(local, I(7));

  [Test]
  public void OnlyAnOperandThatChanges_WaitsInAVariable() => Assert.Multiple(() => {
    Assert.That(Value(Sum(R(_x), In(R(_x), Seven(_x))), _x), Is.EqualTo("\tt := x\n\tx = 7\n\treturn t + x"), "a variable the statements write");
    Assert.That(Value(Sum(R(_y), In(R(_x), Seven(_x))), _x, _y), Is.EqualTo("\tx = 7\n\treturn y + x"), "one they do not");
    Assert.That(Value(Sum(I(3), In(R(_x), Seven(_x))), _x), Is.EqualTo("\tx = 7\n\treturn 3 + x"), "a constant");
    Assert.That(Value(Sum(In(R(_x), Seven(_x)), R(_x)), _x), Is.EqualTo("\tx = 7\n\treturn x + x"), "none before it");
    Assert.That(Value(Sum(Sum(R(_x), R(_y)), In(R(_x), Seven(_x))), _x, _y), Is.EqualTo("\tt := x + y\n\tx = 7\n\treturn t + x"), "a computed one");
    Assert.That(Value(Sum(R(_x), In(R(_y))), _x, _y), Is.EqualTo("\treturn x + y"), "no statement");
    Assert.That(Value(Sum(R(_x), new IrBind(_x, I(7))), _x), Is.EqualTo("\tt := x\n\tx = 7\n\treturn t + x"), "an assignment that is a value");
    Assert.That(Value(Sum(R(_x), new IrStep(new IrLocalRef(_y), true, true, false)), _x, _y), Is.EqualTo("\tt := y\n\ty++\n\treturn x + t"), "a step of another variable");
  });

  [Test]
  public void AStatementOfAnOperandThatMayNotRun_StandsInItsBranch() => Assert.Multiple(() => {
    var positive = Bin(IrBinaryOp.Greater, In(R(_x), Seven(_x)), I(0));
    var test = Bin(IrBinaryOp.Greater, R(_y), I(1));
    Assert.That(Value(Bin(IrBinaryOp.LogicalAnd, test, positive), _x, _y), Is.EqualTo("\tt := y > 1\n\tif t {\n\t\tx = 7\n\t\tt = x > 0\n\t}\n\treturn t"));
    Assert.That(Value(Bin(IrBinaryOp.LogicalOr, test, positive), _x, _y), Is.EqualTo("\tt := y > 1\n\tif !t {\n\t\tx = 7\n\t\tt = x > 0\n\t}\n\treturn t"));
    Assert.That(Value(new IrConditional(test, In(R(_x), Seven(_x)), I(0)), _x, _y), Is.EqualTo("\tif y > 1 {\n\t\tx = 7\n\t\treturn x\n\t}\n\treturn 0"));
  });

  [Test]
  public void AStatementInACondition_StandsInTheLoop() => Assert.Multiple(() => {
    var next = Bin(IrBinaryOp.Greater, In(R(_x), new IrAssign(_x, Bin(IrBinaryOp.ShiftRight, R(_x), I(1)))), I(0));
    var skip = new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(2)), Block(new IrContinue()), null);
    var add = new IrAssign(_y, Sum(R(_y), R(_x)));
    var step = Block(new IrAssign(_y, Sum(R(_y), I(1))));
    string Loop(IrStmt loop) => Text(IrType.I32, [_x, _y], loop, new IrReturn(R(_y))).Split("{\n", 2)[1];
    Assert.That(Loop(new IrWhile(next, Block(skip, add))), Does.StartWith("\tfor {\n\t\tx >>= 1\n\t\tif x <= 0 {\n\t\t\tbreak\n\t\t}\n\t\tif x == 2 {\n\t\t\tcontinue\n\t\t}\n\t\ty += x\n\t}\n"), "a continue reaches the test without a flag");
    Assert.That(Loop(new IrFor(next, Block(skip, add), step)), Does.StartWith("\tfor t := true; ; t = false {\n\t\tif !t {\n\t\t\ty++\n\t\t}\n\t\tx >>= 1\n\t\tif x <= 0 {"), "a step");
    Assert.That(Loop(new IrDoWhile(Block(add), next)), Does.StartWith("\tfor {\n\t\ty += x\n\t\tx >>= 1\n\t\tif x <= 0 {\n\t\t\tbreak\n\t\t}\n\t}\n"), "a test at the end");
  });

  /// <summary>Two bodies with a variable of one name stand in one function: the second takes another name, and so do its uses, a closure's too.</summary>
  [Test]
  public void VariablesOfOneName_GetNamesOfTheirOwn() => Assert.Multiple(() => {
    var (n, e, i) = (L("n", IrType.I32), L("e", IrExceptionClass.Reference), L("i", IrType.I32));
    var list = L("l", IrType.List(IrType.I32));
    IrExpr Doubled(IrLocal of) => In(R(n), new IrDeclare(n, R(of)), new IrAssign(n, Sum(R(n), R(n))));
    Assert.That(Value(Sum(Doubled(_x), Doubled(_y)), _x, _y), Is.EqualTo("\tn := x\n\tn += n\n\tt := n\n\tn2 := y\n\tn2 += n2\n\treturn t + n2"));
    Assert.That(Text(IrType.I32, [_x], new IrDeclare(n, I(1)), new IrReturn(Sum(R(n), Doubled(_x)))), Does.Contain("\tvar n int32 = 1\n\tn2 := x\n\tn2 += n2\n\treturn n + n2"), "one of the function");

    var maker = IrLambda.Of([_x], IrType.I32, [i], Block(new IrDeclare(i, R(n)), new IrReturn(Sum(Sum(R(_x), R(i)), In(R(n), new IrAssign(n, Sum(R(n), I(1))))))));
    var held = L("h", maker.Type);
    IrExpr Closing(IrLocal of) => In(new IrInvoke(IrType.I32, R(held), [I(1)]), new IrDeclare(n, R(of)), new IrDeclare(held, maker));
    var closing = Value(Sum(Closing(_y), Closing(_y)), _y);
    Assert.That(closing, Does.Contain("\tn2 := y\n\th2 := func(x int32) int32 {\n\t\ti := n2\n\t\tt2 := x + i\n\t\tn2++\n\t\treturn t2 + n2\n\t}\n"), "the closure of the second one");

    IrStmt[] Every(IrLocal of) => [
      new IrDeclare(n, R(of)), new IrDeclare(i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(i), I(2)), Block(new IrAssign(n, Sum(R(n), R(i)))), Block(new IrAssign(i, Sum(R(i), I(1))))) { PerIteration = [i] },
      new IrForEachCollection(R(list), EnumerationMode.Live, L("item", IrType.I32), null, Block(new IrAssign(n, Sum(R(n), R(L("item", IrType.I32)))))),
      new IrTry(Block(new IrAssign(n, Bin(IrBinaryOp.Divide, I(6), R(n)))), [new IrCatch(IrExceptionClass.Exception, e, null, Block(new IrAssign(n, I(3))))], null)
    ];
    var every = Value(Sum(In(R(n), Every(_x)), In(R(n), Every(_y))), _x, _y, list);
    Assert.That(every, Does.Contain("\tfor i2 := int32(0); i2 < 2; i2++ {\n\t\tn2 += i2\n\t}\n").And.Contain("\t\tn2 += item").And.Contain("\t\tn2 = 3\n"));
  });

  [Test]
  public void WhatIsNoBlockValue_StaysAFunctionLiteral() => Assert.Multiple(() => {
    var p = L("p", IrType.I32);
    var parameter = new IrInvoke(IrType.I32, IrLambda.Of([p], IrType.I32, [], Block(new IrReturn(R(p)))), [R(_x)]);
    Assert.That(Value(parameter, _x), Is.EqualTo("\treturn func(p int32) int32 {\n\t\treturn p\n\t}(x)"));
    var early = new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(1)), Block(new IrReturn(I(2))), null);
    Assert.That(Value(In(R(_x), early), _x), Does.StartWith("\treturn func() int32 {\n\t\tif x == 1 {\n\t\t\treturn 2\n\t\t}\n\t\treturn x\n\t}()"));
    Assert.That(Value(In(R(_x), Block(early)), _x), Does.StartWith("\treturn func() int32 {"));
  });

  [Test]
  public void ACompoundAssignment_IsWrittenOnlyWhereItsTargetStays() => Assert.Multiple(() => {
    static string Body(string body) => GoIr.Emit(PrototypeFixture.Import("S.cs", $"using System; public struct C {{ public int V; }} public class B {{ public int V; public C W; }} public static class S {{ static int G(int[] a) {{ a[0] = 1; return 2; }} static int H(int[] a) {{ return a[0]; }} public static int F(int[] a, C[] c, B b, int i) {{ {body} }} }}")).Split("func F(")[1].Split("\n}\n")[0].Split("{\n", 2)[1];
    Assert.That(Body("a[i] += H(a); return i;"), Is.EqualTo("\ta[i] += h(a)\n\treturn i"), "a call that only reads");
    Assert.That(Body("a[i] += G(a); return i;"), Is.EqualTo("\tt := a[i]\n\ta[i] = t + g(a)\n\treturn i"), "a call that stores");
    Assert.That(Body("a[i] += i++; return i;"), Does.Contain("\ti++\n\ta[t3] = t2 + t\n"), "a step of the index");
    Assert.That(Body("i += i++; return i;"), Does.Contain("\ti++\n\ti = t2 + t\n"), "a step of the variable");
    Assert.That(Body("c[i].V = i++; return i;"), Is.EqualTo("\tt2 := i\n\tt := i\n\ti++\n\tc[t2].V = t\n\treturn i"), "a field of an element");
    Assert.That(Body("b.W.V = i++; return i;"), Is.EqualTo("\tt := i\n\ti++\n\tb.W.V = t\n\treturn i"), "a field of a struct in an object");
    Assert.That(Body("Func<int, int> f = d => { i += d; return i; }; i += f(2); return i + f(1);"), Does.Contain("\tt := i\n\ti = t + f(2)\n\tt2 := i\n\treturn t2 + f(1)"), "a closure that writes the variable");
    Assert.That(Body("Func<int, int> f = d => d + i; i += f(2); return i + f(1);"), Does.Contain("\ti += f(2)\n\treturn i + f(1)"), "a closure that reads it");
  });

  [Test]
  public void AStringThatMayBeNull_IsHeldAndTestedBehindTheStatements() => Assert.Multiple(() => {
    var other = L("o", IrType.String);
    IrStmt Tested(IrLocal local) => new IrIf(new IrIsNull(R(local)), Block(new IrReturn(I(0))), null);
    string Of(IrExpr value) => Text(IrType.I32, [_s, other], Tested(other), new IrIf(value, Block(new IrReturn(I(1))), null), new IrReturn(I(2)));
    IrExpr IsA(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [text, new IrStrConst("a")]);
    var copied = In(R(_s), new IrAssign(_s, R(other)));
    var cleared = In(R(_s), new IrAssign(_s, _null));
    Assert.That(Of(new IrIsNull(cleared)), Does.Contain("\ts = nil\n\tif s == nil {"));
    Assert.That(Of(IsA(cleared)), Does.Contain("\ts = nil\n\tif s != nil && *s == \"a\" {"));
    Assert.That(Of(IsA(copied)), Does.Contain("\ts = *o\n\tif s == \"a\" {"), "a value the test before proved");
    Assert.That(Text(IrType.I32, [_s], new IrAssign(_s, cleared), Tested(_s), new IrReturn(I(2))), Does.Contain("\ts = nil\n"), "given to a place that may be null");
    var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(_s)]);
    var guarded = Text(IrType.I32, [_s, other], Tested(other), new IrIf(Bin(IrBinaryOp.LogicalAnd, new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(In(R(_s), new IrAssign(_s, R(_s))))), Bin(IrBinaryOp.Greater, length, I(1))), Block(new IrReturn(I(1))), null), new IrReturn(I(2)));
    Assert.That(guarded, Does.Contain("*s"), "a test of the value is one of the variable");
  });

  [Test]
  public void WhatStandsBesideStatements_IsWrittenAsBefore() => Assert.Multiple(() => {
    var (n, list, item) = (L("n", IrType.I32), L("l", IrType.List(IrType.I32)), L("item", IrType.I32));
    var total = In(R(n), new IrDeclare(n, I(0)), new IrForEachCollection(R(list), EnumerationMode.Live, item, null, Block(new IrAssign(n, Sum(R(n), R(item))))));
    Assert.That(Value(Sum(R(_y), total), _y, list), Does.EndWith("\treturn y + n"), "a loop writes its element, not the operand before it");
    Assert.That(Value(Sum(Sum(new IrBind(_y, I(3)), In(R(_x), Seven(_x))), R(_y)), _x, _y), Is.EqualTo("\ty = 3\n\tt := y\n\tx = 7\n\treturn t + x + y"), "an assignment that is a value");
    var stepped = In(R(_x), new IrExprStmt(new IrStep(R(_x), true, true, false)));
    Assert.That(Value(Sum(R(_x), stepped), _x), Is.EqualTo("\tt := x\n\tx++\n\treturn t + x"), "a step for its effect");
    // A closure whose parameter has the name of a variable that got another one keeps it.
    var twice = IrLambda.Of([n], IrType.I32, [], Block(new IrReturn(Sum(R(n), R(n)))));
    var held = L("h", twice.Type);
    IrExpr Twice(IrLocal of) => In(new IrInvoke(IrType.I32, R(held), [R(n)]), new IrDeclare(n, R(of)), new IrDeclare(held, twice));
    Assert.That(Value(Sum(Twice(_x), Twice(_y)), _x, _y), Does.Contain("\tn3 := y\n\th2 := func(n int32) int32 {\n\t\treturn n + n\n\t}\n").And.EndWith("h2(n3)"));
  });

  [Test]
  public void ATestBehindStatements_ProvesWhatItTests() => Assert.Multiple(() => {
    var other = L("o", IrType.String);
    IrExpr IsA(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [text, new IrStrConst("a")]);
    string Of(params IrStmt[] body) => Text(IrType.I32, [_s, other, _x], [.. body, new IrReturn(I(2))]);
    var absent = In(new IrIsNull(R(_s)), new IrAssign(_s, new IrConditional(Bin(IrBinaryOp.Equal, R(_x), I(1)), _null, R(other))));
    Assert.That(Of(new IrIf(absent, Block(new IrReturn(I(0))), null), new IrIf(IsA(R(_s)), Block(new IrReturn(I(1))), null)), Does.Contain("\tif s == nil {\n\t\treturn 0\n\t}\n\tif *s == \"a\" {"));
    var chosen = new IrConditional(Bin(IrBinaryOp.Equal, R(_x), I(1)), In(R(_s), new IrAssign(_s, _null)), new IrStrConst("b"));
    Assert.That(Of(new IrIf(IsA(chosen), Block(new IrReturn(I(1))), null)), Does.Contain("\t\ts = nil\n\t\tt = s\n"), "a branch of a choice");
  });

  /// <summary>A method that assigns before it reads its object does not check the receiver by itself.</summary>
  [Test]
  public void AMethodThatStartsWithStatements_HasItsReceiverChecked() {
    var module = Core.Frontends.JavaScript.JavaScriptFrontend.Import("m.js", "let g = 0; class A { constructor() { this.v = 1; } m(k) { return (k * (g = 2) + this.v + g) | 0; } } export function f(q) { const k = q | 0; const a = k > 1 ? new A() : null; return a.m(k); }").Module!;
    Assert.That(string.Join("\n", Legalized(module).Select(file => file.Content)), Does.Contain("plyNotNilA(a).M("));
  }

  /// <summary>Every source of the acceptance test in one package: no closure, and no variable that nothing reads.</summary>
  [Test]
  public void TheScript_NeedsNoClosureForAStatement() {
    var module = Core.Frontends.JavaScript.JavaScriptFrontend.Import("m.js", GoBlockValueCases.Script).Module!;
    var text = Legalized(module).Single(file => file.Path == "m.go").Content;
    Assert.That(text, Does.Not.Contain("}()").And.Not.Contain("}(x)"));
    Assert.That(text.Split("func Skipping(")[1].Split("\n}\n")[0], Does.Contain("\tfor {\n").And.Not.Contain(":= true"));
    Assert.That(text.Split("func Both(")[1], Does.Contain("\tif t {\n"));
  }

}
