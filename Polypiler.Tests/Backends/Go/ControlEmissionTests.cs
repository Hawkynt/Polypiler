using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The statements of the control issue (#689) and the functions, structs, globals and layout of the
/// module issue (#690) as text: loops in the forms of <c>for</c>, a counted loop with its counter in
/// the clause, <c>if</c> chains outdented after a branch that cannot fall through, <c>switch</c>
/// without <c>fallthrough</c>, values Go has no expression for in statements before their use,
/// nothing declared that nothing reads, a terminating statement at the end of every function with a
/// result, and the files of the module.
/// </summary>
[TestFixture]
public sealed class ControlEmissionTests {

  private static readonly IrLocal _n = L("n", IrType.I32), _i = L("i", IrType.I32), _sum = L("sum", IrType.I32);
  private static readonly IrLocal _c = L("c", IrType.Bool), _a = L("a", IrType.I32), _b = L("b", IrType.I32);

  private static IrStmt Inc(IrLocal local) => new IrAssign(local, Bin(IrBinaryOp.Add, R(local), I(1)));

  private static string Text(IrType result, IrLocal[] parameters, params IrStmt[] body) {
    var text = Emit(new IrModule("M", [Function("f", result, parameters, body)]));
    return text[text.IndexOf("func F(", System.StringComparison.Ordinal)..];
  }

  [Test]
  public void CountedLoop_TakesItsCounterIntoTheClause() {
    var text = Text(IrType.I32, [_n],
      new IrDeclare(_sum, I(0)),
      new IrDeclare(_i, I(1)),
      new IrFor(Bin(IrBinaryOp.LessOrEqual, R(_i), R(_n)), Block(new IrAssign(_sum, Bin(IrBinaryOp.Add, R(_sum), R(_i)))), Block(Inc(_i))),
      new IrReturn(R(_sum)));
    Assert.That(text, Does.Contain("\tvar sum int32\n\tfor i := int32(1); i <= n; i++ {\n\t\tsum += i\n\t}\n\treturn sum\n"));
  }

  [Test]
  public void CountedWhile_WithTheStepAtTheEnd_IsAThreeClauseFor_AndAnAssignedCounterStaysOutside() {
    var text = Text(IrType.I32, [_n],
      new IrDeclare(_i, null),
      new IrAssign(_i, I(0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(_i), R(_n)), Block(new IrExprStmt(new IrStep(R(_i), true, false, false)))),
      new IrReturn(R(_i)));
    Assert.That(text, Does.Contain("\tvar i int32\n\tfor i = 0; i < n; i++ {\n\t}\n\treturn i\n"));
  }

  [Test]
  public void StepThatReadsAVariableOfTheBody_StandsBehindIt() {
    var take = new IrDeclare(_b, Bin(IrBinaryOp.And, R(_n), I(3)));
    var advance = new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), R(_b)));
    Assert.That(Text(IrType.Void, [_n], new IrDeclare(_i, I(0)), new IrWhile(Bin(IrBinaryOp.Less, R(_i), R(_n)), Block(take, advance))),
      Does.Contain("\tfor i < n {\n\t\tb := n & 3\n\t\ti += b\n\t}\n"));
  }

  [Test]
  public void FunctionValueCalledForItsEffect_IsAStatement() {
    var act = L("act", IrType.Function(IrType.Void, IrType.I32));
    var next = L("next", IrType.Function(IrType.I32));
    var text = Emit(new("M", [new IrFunction("f", false, IrType.Void, [act, next], [], Block(new IrExprStmt(new IrInvoke(IrType.Void, R(act), [I(1)])), new IrExprStmt(new IrInvoke(IrType.I32, R(next), []))))]));
    Assert.That(text, Does.Contain("\tact(1)\n\tnext()\n"));
  }

  [Test]
  public void Loops_TakeEveryFormOfFor() {
    Assert.That(Text(IrType.Void, [_c], new IrWhile(R(_c), Block())), Does.Contain("\tfor c {\n\t}\n"));
    Assert.That(Text(IrType.I32, [], new IrWhile(C(IrType.Bool, 1), Block(new IrReturn(I(1))))), Does.Contain("\tfor {\n\t\treturn 1\n\t}\n}"));
    Assert.That(Text(IrType.Void, [_a], new IrDoWhile(Block(new IrAssign(_a, Bin(IrBinaryOp.Add, R(_a), I(2)))), Bin(IrBinaryOp.Less, R(_a), I(10)))),
      Does.Contain("\tfor {\n\t\ta += 2\n\t\tif a >= 10 {\n\t\t\tbreak\n\t\t}\n\t}\n"));
    Assert.That(Text(IrType.Void, [_a, _c], new IrDoWhile(Block(new IrIf(R(_c), Block(new IrContinue()), null)), Bin(IrBinaryOp.Less, R(_a), I(10)))),
      Does.Contain("for t := true; ; t = false {\n\t\tif !t {\n\t\t\tif a >= 10 {\n\t\t\t\tbreak\n\t\t\t}\n\t\t}\n"));
    Assert.That(Text(IrType.Void, [_a, _c], new IrFor(R(_c), Block(new IrIf(R(_c), Block(new IrContinue()), null)), Block(Inc(_a), Inc(_a)))),
      Does.Contain("for t := true; ; t = false {\n\t\tif !t {\n\t\t\ta++\n\t\t\ta++\n\t\t}\n\t\tif !c {\n\t\t\tbreak\n\t\t}\n"));
    Assert.That(Text(IrType.Void, [_a, _c], new IrFor(R(_c), Block(), Block(Inc(_a), Inc(_a)))), Does.Contain("\tfor c {\n\t\ta++\n\t\ta++\n\t}\n"));
    Assert.That(Text(IrType.Void, [_a, _c], new IrFor(R(_c), Block(), Block(Inc(_a)))), Does.Contain("\tfor ; c; a++ {\n\t}\n"));
  }

  [Test]
  public void LoopCondition_ThatNeedsStatements_IsTestedInTheBody() {
    var condition = new IrConditional(R(_c), Bin(IrBinaryOp.Less, R(_a), I(3)), C(IrType.Bool, 0));
    var text = Text(IrType.Void, [_a, _c], new IrWhile(condition, Block(Inc(_a))));
    Assert.That(text, Does.Contain("\tfor {\n\t\tvar t bool\n\t\tif c {\n\t\t\tt = a < 3\n\t\t}\n\t\tif !t {\n\t\t\tbreak\n\t\t}\n\t\ta++\n\t}\n"));
  }

  /// <summary>A Go variable is zero as it is declared (#3579).</summary>
  [Test]
  public void AChoiceWithZero_AssignsTheOtherValueOnly() {
    IrConditional Choice(IrExpr other) => new(R(_c), R(_a), other);
    Assert.That(Text(IrType.I32, [_a, _c], new IrReturn(Bin(IrBinaryOp.Add, Choice(I(0)), I(1)))), Does.Contain("\tvar t int32\n\tif c {\n\t\tt = a\n\t}\n\treturn t + 1\n"));
    Assert.That(Text(IrType.I32, [_a, _c], new IrReturn(Bin(IrBinaryOp.Add, Choice(I(2)), I(1)))), Does.Contain("\tvar t int32 = 2\n"));
    Assert.That(Text(IrType.I32, [_a, _c], new IrDeclare(_b, Choice(I(0))), new IrReturn(R(_b))), Does.Contain("\tvar b int32\n\tif c {\n\t\tb = a\n\t}\n\treturn b\n"));
    Assert.That(Text(IrType.I32, [_a, _c], new IrDeclare(_b, Choice(I(2))), new IrReturn(R(_b))), Does.Contain("\t} else {\n\t\tb = 2\n\t}\n"));
    Assert.That(Text(IrType.I32, [_a, _b, _c], new IrAssign(_b, Choice(I(0))), new IrReturn(R(_b))), Does.Contain("\t} else {\n\t\tb = 0\n\t}\n"), "a variable that holds something");
  }

  [Test]
  public void If_ChainsWithElseIf_AndOutdentsAfterABranchThatEnds() {
    var chain = new IrIf(Bin(IrBinaryOp.Less, R(_a), I(0)), Block(new IrAssign(_b, I(1))),
      Block(new IrIf(Bin(IrBinaryOp.Equal, R(_a), I(0)), Block(new IrAssign(_b, I(2))), Block(new IrAssign(_b, I(3))))));
    Assert.That(Text(IrType.I32, [_a, _b], chain, new IrReturn(R(_b))), Does.Contain("\tif a < 0 {\n\t\tb = 1\n\t} else if a == 0 {\n\t\tb = 2\n\t} else {\n\t\tb = 3\n\t}\n"));
    var returns = new IrIf(Bin(IrBinaryOp.Less, R(_a), I(0)), Block(new IrReturn(I(-1))), Block(new IrReturn(I(1))));
    Assert.That(Text(IrType.I32, [_a], returns), Does.Contain("\tif a < 0 {\n\t\treturn -1\n\t}\n\treturn 1\n}"));
    var declares = new IrIf(R(_c), Block(new IrReturn(I(-1))), Block(new IrDeclare(_i, R(_a)), new IrReturn(R(_i))));
    Assert.That(Text(IrType.I32, [_a, _c], declares), Does.Contain("\tif c {\n\t\treturn -1\n\t}\n\ti := a\n\treturn i\n}"));
  }

  [Test]
  public void Switch_HasNoFallthrough_AndLeavesOutTheBreakThatEndsASection() {
    var choice = new IrSwitch(R(_a), [
      new IrSwitchSection([1, 7], false, Block(new IrAssign(_b, I(0)), new IrBreak())),
      new IrSwitchSection([2], false, Block(new IrReturn(I(4)))),
      new IrSwitchSection([3], true, Block(new IrAssign(_b, I(-1))))
    ]);
    var text = Text(IrType.I32, [_a, _b], choice, new IrReturn(R(_b)));
    Assert.That(text, Does.Contain("\tswitch a {\n\tcase 1, 7:\n\t\tb = 0\n\tcase 2:\n\t\treturn 4\n\tdefault:\n\t\tb = -1\n\t}\n").And.Not.Contains("fallthrough"));
    var total = new IrSwitch(R(_a), [new IrSwitchSection([1], false, Block(new IrReturn(I(1)))), new IrSwitchSection([], true, Block(new IrReturn(I(2))))]);
    Assert.That(Text(IrType.I32, [_a], total), Does.Not.Contain("unreachable"));
  }

  [Test]
  public void FunctionsThatGoDoesNotSeeEnd_EndInAPanic() {
    var open = new IrIf(R(_c), Block(new IrReturn(I(1))), null);
    var loop = new IrWhile(R(_c), Block(new IrReturn(I(1))));
    Assert.That(Text(IrType.I32, [_c], open, new IrWhile(C(IrType.Bool, 1), Block(new IrBreak())), new IrReturn(I(0))), Does.Contain("\treturn 0\n}"));
    Assert.That(Text(IrType.I32, [_c], loop), Does.EndWith("\tpanic(\"unreachable\")\n}\n"));
    var blocked = Text(IrType.I32, [_c], Block(new IrDeclare(_i, I(1)), new IrReturn(R(_i))));
    Assert.That(blocked, Does.Not.Contain("unreachable"));
    var thrown = Text(IrType.I32, [_c], new IrThrow(new IrNew(IrType.Object(IrExceptionClass.OverflowException), IrExceptionClass.Constructor(IrExceptionClass.OverflowException, 1), [new IrStrConst("integer overflow")])));
    Assert.That(thrown, Does.Contain("\tpanic(\"integer overflow\")\n}").And.Not.Contain("unreachable"));
    var plain = Text(IrType.Void, [], new IrThrow(new IrNew(IrType.Object(IrExceptionClass.DivideByZeroException), IrExceptionClass.Constructor(IrExceptionClass.DivideByZeroException, 0), [])));
    Assert.That(plain, Does.Contain("panic(\""));
  }

  [Test]
  public void ValuesGoHasNoExpressionFor_AreStatementsBeforeTheirUse() {
    var choice = new IrConditional(R(_c), Bin(IrBinaryOp.Add, R(_a), I(1)), R(_b));
    Assert.That(Text(IrType.I32, [_c, _a, _b], new IrReturn(Bin(IrBinaryOp.Multiply, choice, I(2)))),
      Does.Contain("\tvar t int32\n\tif c {\n\t\tt = a + 1\n\t} else {\n\t\tt = b\n\t}\n\treturn t * 2\n"));
    Assert.That(Text(IrType.I32, [_c, _a, _b], new IrReturn(choice)), Does.Contain("\tif c {\n\t\treturn a + 1\n\t}\n\treturn b\n"));
    Assert.That(Text(IrType.I32, [_c, _a, _b], new IrDeclare(_i, choice), new IrReturn(R(_i))), Does.Contain("\tvar i int32\n\tif c {\n\t\ti = a + 1\n\t} else {\n\t\ti = b\n\t}\n"));
    var step = new IrStep(R(_a), true, true, false);
    Assert.That(Text(IrType.I32, [_a], new IrReturn(Bin(IrBinaryOp.Add, step, R(_a)))), Does.Contain("\tt := a\n\ta++\n\treturn t + a\n"));
    var trapping = new IrStep(R(_a), false, false, true);
    Assert.That(Text(IrType.I32, [_a], new IrReturn(trapping)), Does.Contain("\ta = plySubCheckedInt32(a, 1)\n\treturn a\n"));
    var rightNeedsStatements = Bin(IrBinaryOp.LogicalAnd, R(_c), Bin(IrBinaryOp.Less, new IrStep(R(_a), true, false, false), I(3)));
    Assert.That(Text(IrType.Bool, [_c, _a], new IrReturn(rightNeedsStatements)), Does.Contain("\tt := c\n\tif t {\n\t\ta++\n\t\tt = a < 3\n\t}\n\treturn t\n"));
    var thrown = new IrThrowExpression(IrType.I32, new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("no")]));
    Assert.That(Text(IrType.I32, [], new IrReturn(thrown)), Does.Contain("return func() int32 {\n\t\tpanic(\"no\")\n\t}()"));
  }

  [Test]
  public void OperandsBeforeACall_ThatReadState_AreEvaluatedFirst() {
    var log = L("log", IrType.Array(IrType.I32));
    var callee = Function("g", IrType.I32, [log], new IrStore(R(log), I(0), I(2)), new IrReturn(I(1)));
    var call = new IrCall("g", IrType.I32, [R(log)]);
    var module = new IrModule("M", [Function("f", IrType.I32, [log], new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(log), I(0)), call))), callee]);
    Assert.That(Emit(module), Does.Contain("\tt := log[0]\n\treturn t + G(log)\n"));
    var calls = new IrModule("M", [Function("f", IrType.I32, [log], new IrReturn(Bin(IrBinaryOp.Subtract, call, call))), callee]);
    Assert.That(Emit(calls), Does.Contain("\treturn G(log) - G(log)\n"));
  }

  [Test]
  public void NothingIsDeclaredThatNothingReads_AndEffectsStay() {
    var unused = L("unused", IrType.I32);
    var log = L("log", IrType.Array(IrType.I32));
    var callee = Function("g", IrType.I32, [], new IrReturn(I(1)));
    var module = new IrModule("M", [Function("f", IrType.Void, [log],
      new IrDeclare(unused, new IrCall("g", IrType.I32, [])),
      new IrAssign(unused, new IrArrayLoad(R(log), I(1))),
      new IrAssign(unused, I(3)),
      new IrExprStmt(Bin(IrBinaryOp.Add, I(1), I(2))),
      new IrExprStmt(new IrArrayLength(R(log))),
      new IrExprStmt(R(log))), callee]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("func F(log []int32) {\n\tG()\n\t_ = log[1]\n\t_ = int32(len(log))\n}").And.Not.Contains("unused"));
  }

  /// <summary>An operand no statement can change stands in the call, also in front of one that needs statements; an element waits in a temporary (#3068).</summary>
  [Test]
  public void AConstantOperand_WaitsInNoTemporary() {
    var data = L("data", IrType.Array(IrType.I32));
    var (text, flag) = (L("text", IrType.String), L("flag", IrType.Bool));
    var callee = Function("g", IrType.Void, [data, text, flag, _a, _b, _n], new IrReturn(null));
    var step = new IrStep(new IrArrayLoad(R(data), I(0)), true, true, false);
    var module = new IrModule("M", [Function("f", IrType.Void, [data], new IrExprStmt(new IrCall("g", IrType.Void,
      [new IrNull(IrType.Array(IrType.I32)), new IrStrConst("x"), C(IrType.Bool, 1), I(4), new IrArrayLoad(R(data), I(1)), step]))), callee]);
    Assert.That(Emit(module), Does.Contain("\tt2 := data[1]\n\tt := data[0]\n\tdata[0]++\n\tG(nil, \"x\", true, 4, t2, t)\n"));
  }

  /// <summary>A choice evaluated for its effect is the test and what its alternatives do, no variable (#3068).</summary>
  [TestCase(0, 0, "func F(c bool, log []int32) {\n}")]
  [TestCase(1, 0, "\tif c {\n\t\tG()\n\t}\n}")]
  [TestCase(0, 1, "\tif !c {\n\t\tG()\n\t}\n}")]
  [TestCase(1, 2, "\tif c {\n\t\tG()\n\t} else {\n\t\t_ = log[1]\n\t}\n}")]
  public void AChoiceNothingReads_IsWhatItsAlternativesDo(int whenTrue, int whenFalse, string expected) {
    var log = L("log", IrType.Array(IrType.I32));
    IrExpr Alternative(int kind) => kind switch { 0 => I(4), 1 => new IrCall("g", IrType.I32, []), _ => new IrArrayLoad(R(log), I(1)) };
    var module = new IrModule("M", [Function("f", IrType.Void, [_c, log], new IrDeclare(_a, new IrConditional(R(_c), Alternative(whenTrue), Alternative(whenFalse)))), Function("g", IrType.I32, [], new IrReturn(I(1)))]);
    Assert.That(Emit(module), Does.Contain(expected));
  }

  [Test]
  public void AChoiceThatDoesNothing_KeepsTheEffectOfItsTest() {
    var module = new IrModule("M", [Function("f", IrType.Void, [], new IrDeclare(_a, new IrConditional(new IrCall("g", IrType.Bool, []), I(4), I(8)))), Function("g", IrType.Bool, [], new IrReturn(C(IrType.Bool, 1)))]);
    Assert.That(Emit(module), Does.Contain("func F() {\n\tG()\n}"));
  }

  [Test]
  public void Stores_AreAssignmentsToElements_AndStepsOfThem() {
    var data = L("data", IrType.Array(IrType.U8));
    Assert.That(Text(IrType.Void, [data], new IrStore(R(data), I(0), C(IrType.U8, 7))), Does.Contain("\tdata[0] = 7\n"));
    Assert.That(Text(IrType.Void, [data], new IrExprStmt(new IrStep(new IrArrayLoad(R(data), I(1)), true, true, false))), Does.Contain("\tdata[1]++\n"));
    var counts = L("counts", IrType.Array(IrType.I32));
    Assert.That(Text(IrType.Void, [counts], new IrStore(R(counts), I(2), Bin(IrBinaryOp.Add, new IrArrayLoad(R(counts), I(2)), I(5)))), Does.Contain("\tcounts[2] += 5\n"));
    Assert.That(Text(IrType.Void, [counts], new IrStore(R(counts), I(2), Bin(IrBinaryOp.Subtract, new IrArrayLoad(R(counts), I(2)), I(1)))), Does.Contain("\tcounts[2]--\n"));
    Assert.That(Text(IrType.I32, [counts], new IrReturn(new IrStep(new IrArrayLoad(R(counts), I(0)), false, true, false))), Does.Contain("\tt := counts[0]\n\tcounts[0]--\n\treturn t\n"));
    Assert.That(Text(IrType.Array(IrType.I64), [_n], new IrReturn(new IrNewArray(IrType.Array(IrType.I64), R(_n)))), Does.Contain("return make([]int64, n)"));
    Assert.That(Text(IrType.Array(IrType.I32), [], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I(1), I(2)]))), Does.Contain("return []int32{1, 2}"));
    var index64 = L("i", IrType.I64);
    var clamped = new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.Clamp, IrType.I64, [R(index64), C(IrType.I64, -1), C(IrType.I64, int.MaxValue)]));
    Assert.That(Text(IrType.I32, [counts, index64], new IrReturn(new IrArrayLoad(R(counts), clamped))), Does.Contain("return counts[i]"));
  }

  [Test]
  public void StructsAndGlobals_AreGoTypesAndVariables() {
    var point = new IrStructType("Point");
    point.Define([new IrField("x", IrType.I32, false), new IrField("Weight", IrType.F64, false)]);
    var plain = new IrStructType("Pair");
    plain.Define([new IrField("first", IrType.I32, false), new IrField("second", IrType.I32, false)]);
    var p = L("p", IrType.Struct(point));
    var q = L("q", IrType.Struct(plain));
    var counter = new IrGlobal("Counter", IrType.I32, I(5));
    var table = new IrModuleConst("Table", IrType.Array(IrType.U32), [1, 2, 3]);
    var prime = new IrModuleConst("Prime", IrType.U32, [16777619]);
    var module = new IrModule("Shapes", [
      Function("make", IrType.Struct(point), [], new IrReturn(new IrStructNew(IrType.Struct(point), [I(1), F64(2.5)]))),
      Function("same", IrType.Bool, [p], new IrReturn(new IrStructEquals(R(p), R(p)))),
      Function("pair", IrType.Bool, [q], new IrReturn(new IrStructEquals(R(q), new IrStructDefault(IrType.Struct(plain))))),
      Function("move", IrType.Struct(point), [p], new IrFieldStore(R(p), point.Fields[0], I(3)), new IrReturn(R(p))),
      Function("count", IrType.I32, [], new IrGlobalAssign(counter, Bin(IrBinaryOp.Add, new IrGlobalRef(counter), I(1))), new IrReturn(new IrGlobalRef(counter))),
      Function("look", IrType.U32, [_i], new IrReturn(Bin(IrBinaryOp.Multiply, new IrArrayLoad(new IrConstRef(table), R(_i)), new IrConstRef(prime))))
    ], [table, prime]) { Types = [point, plain], Globals = [counter] };
    var text = Emit(module);
    Assert.That(text, Does.Contain("type Point struct {\n\tX      int32\n\tWeight float64\n}")
      .And.Contain("return Point{X: 1, Weight: 2.5}")
      .And.Contain("return plyEqualPoint(p, p)")
      .And.Contain("return q == Pair{}")
      .And.Contain("p.X = 3")
      .And.Contain("var counter int32 = 5")
      .And.Contain("counter++")
      .And.Contain("var table = []uint32{\n\t1, 2, 3,\n}")
      .And.Contain("const prime uint32 = 0x1000193")
      .And.Contain("return table[i] * prime")
      .And.Contain("func plyEqualPoint(a, b Point) bool {\n\treturn a.X == b.X && (a.Weight == b.Weight || a.Weight != a.Weight && b.Weight != b.Weight)\n}"));
  }

  [Test]
  public void TheModule_IsGoModThePackageAndTheHelpers() {
    var module = new IrModule("Checksums.Adler32", [Function("f", IrType.I32, [_a, _b], new IrReturn(Bin(IrBinaryOp.Divide, R(_a), R(_b))))]);
    var files = GoEmitter.Emit(module, GoProfile.Parse("go1.22"));
    Assert.That(files.Select(file => file.Path), Is.EqualTo(new[] { "go.mod", "adler32.go", "polyrt.go" }));
    Assert.That(files[0].Content, Is.EqualTo("module adler32\n\ngo 1.22\n"));
    Assert.That(files[1].Content, Does.StartWith("// Code generated by polypiler. DO NOT EDIT.\n//\n// Checksums.Adler32: change the source, not this file.\n// Go profile: go1.22.\n\npackage adler32\n"));
    Assert.That(files[2].Content, Does.StartWith("// Code generated by polypiler. DO NOT EDIT.\n").And.Contain("Helpers added by polypiler: MIT"));
    Assert.That(files[2].Helpers.Single().Symbol, Is.EqualTo("plyDivInt32"));
    var options = new GoEmitOptions { ModulePath = "example.test/polychecksums/v2" };
    var placed = GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, Polypiler.Core.Optimize.Target.TargetPassOptions.None, options).Files;
    Assert.That(placed[0].Content, Does.StartWith("module example.test/polychecksums/v2\n"));
    Assert.That(placed[1].Content, Does.Contain("package polychecksums\n"));
    Assert.That(GoEmitter.PackageName(module, options), Is.EqualTo("polychecksums"));
    Assert.That(GoEmitter.ModulePath(module, null), Is.EqualTo("adler32"));
    Assert.That(Problems(module, null, new GoEmitOptions { ModulePath = "Example Test/x" }), Has.Some.Contains("PLY2173"));
    Assert.That(() => GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, Polypiler.Core.Optimize.Target.TargetPassOptions.None, new GoEmitOptions { ModulePath = "" }), Throws.ArgumentException);
    var first = GoEmitter.Emit(module, GoProfile.Default).Select(file => file.Content).ToList();
    Assert.That(GoEmitter.Emit(module, GoProfile.Default).Select(file => file.Content), Is.EqualTo(first));
  }

  [Test]
  public void Names_AreGoNames_AndCollisionsAreRefused() {
    var module = new IrModule("M", [Function("get_id", IrType.I32, [L("len", IrType.I32), L("func", IrType.I32)], new IrReturn(R(L("len", IrType.I32)))),
      new IrFunction("plyHidden", false, IrType.Void, [], [], Block())]);
    var names = GoEmitter.FunctionNames(module);
    Assert.That(names["get_id"], Is.EqualTo("GetID"));
    Assert.That(names["plyHidden"], Is.EqualTo("xPlyHidden"));
    Assert.That(Emit(module), Does.Contain("func GetID(len_, func_ int32) int32 {"));
    var collision = new IrModule("M", [Function("get_id", IrType.I32, [], new IrReturn(I(1))), Function("getId", IrType.I32, [], new IrReturn(I(2)))]);
    Assert.That(Problems(collision), Has.Some.Contains("PLY2172").And.Some.Contains("'GetID'"));
    collision = collision with { Functions = [Function("get_id_", IrType.I32, [], new IrReturn(I(3))), .. collision.Functions] };
    Assert.That(Problems(collision), Has.Some.Contains("PLY2172"), "a third one that is the source's own");
  }

  /// <summary>Of exported functions with one Go name the one the source calls so keeps it, or of names that differ in underscores at their end the shortest (#4923); the others are numbered as they are declared (#3096).</summary>
  [TestCase("fFunc FFunc", "FFunc2 FFunc")]
  [TestCase("FFunc fFunc", "FFunc FFunc2")]
  [TestCase("fFunc FFunc FFunc2", "FFunc3 FFunc FFunc2")]
  [TestCase("get_id getId GetID", "GetID2 GetID3 GetID")]
  [TestCase("fFunc FFunc aFunc AFunc", "FFunc2 FFunc AFunc2 AFunc")]
  [TestCase("fFunc other", "FFunc Other")]
  [TestCase("get_id get_id_", "GetID GetID2")]
  [TestCase("get_id__ get_id_ get_id", "GetID2 GetID3 GetID")]
  [TestCase("get_id_ GetID get_id", "GetID2 GetID GetID3")]
  public void OfFunctionsWithOneGoName_TheOneCalledSoKeepsIt(string functions, string names) {
    var module = new IrModule("M", [.. functions.Split(' ').Select((name, index) => Function(name, IrType.I32, [], new IrReturn(I(index))))]);
    Assert.That(Problems(module), Is.Empty);
    var given = GoEmitter.FunctionNames(module);
    Assert.That(functions.Split(' ').Select(name => given[name]), Is.EqualTo(names.Split(' ')));
    var text = Emit(module);
    foreach (var (name, index) in names.Split(' ').Select((name, index) => (name, index)))
      Assert.That(text, Does.Contain($"func {name}() int32 {{\n\treturn {index}\n}}"));
  }

  /// <summary>An unexported function is written with a lower-case letter and meets no exported one (#3096).</summary>
  [Test]
  public void AnUnexportedFunction_MeetsNoExportedOne() {
    var names = GoEmitter.FunctionNames(new IrModule("M", [Function("fFunc", IrType.I32, [], new IrReturn(I(1))) with { IsPublic = false }, Function("FFunc", IrType.I32, [], new IrReturn(I(2)))]));
    Assert.That((names["fFunc"], names["FFunc"]), Is.EqualTo(("fFunc", "FFunc")));
  }

  [Test]
  public void Closures_AreFunctionLiterals_ThatCaptureTheVariable() {
    var acc = L("acc", IrType.I32);
    var delta = L("delta", IrType.I32);
    var bump = L("bump", IrType.Function(IrType.I32, IrType.I32));
    var lambda = new IrLambda(bump.Type, [acc], [delta], [], Block(new IrAssign(acc, Bin(IrBinaryOp.Add, R(acc), R(delta))), new IrReturn(R(acc))));
    var text = Text(IrType.I32, [_a],
      new IrDeclare(acc, R(_a)),
      new IrDeclare(bump, lambda),
      new IrReturn(new IrInvoke(IrType.I32, R(bump), [I(2)])));
    Assert.That(text, Does.Contain("\tacc := a\n\tbump := func(delta int32) int32 {\n\t\tacc += delta\n\t\treturn acc\n\t}\n\treturn bump(2)\n"));
    var open = new IrLambda(IrType.Function(IrType.I32), [_c], [], [], Block(new IrIf(R(_c), Block(new IrReturn(I(1))), null)));
    Assert.That(Text(IrType.Function(IrType.I32), [_c], new IrReturn(open)), Does.Contain("return func() int32 {\n\t\tif c {\n\t\t\treturn 1\n\t\t}\n\t\tpanic(\"unreachable\")\n\t}"));
    var none = new IrLambda(IrType.Function(IrType.Void), [], [], [], Block(new IrReturn(null)));
    Assert.That(Text(IrType.Function(IrType.Void), [], new IrReturn(none)), Does.Contain("return func() {\n\t}"));
    Assert.That(Text(IrType.Function(IrType.Void), [], new IrReturn(new IrNull(IrType.Function(IrType.Void)))), Does.Contain("return nil"));
    var module = new IrModule("M", [Function("f", IrType.Function(IrType.I32, IrType.I32), [], new IrReturn(new IrFunctionRef(IrType.Function(IrType.I32, IrType.I32), "g"))),
      Function("g", IrType.I32, [_a], new IrReturn(R(_a)))]);
    Assert.That(Emit(module), Does.Contain("func F() func(int32) int32 {\n\treturn G\n}"));
  }

  [Test]
  public void AnAssignmentAsAValue_IsTheAssignmentBeforeTheUse() {
    Assert.That(Text(IrType.I32, [_a, _b], new IrReturn(Bin(IrBinaryOp.Add, new IrBind(_b, Bin(IrBinaryOp.Multiply, R(_a), I(2))), R(_b)))), Does.Contain("\tb = a * 2\n\treturn b + b\n"));
    var unread = L("unread", IrType.I32);
    Assert.That(new IrModule("M", [new IrFunction("f", true, IrType.I32, [_a], [unread], Block(new IrDeclare(unread, null), new IrReturn(new IrBind(unread, R(_a)))))]) is var module ? Emit(module) : "", Does.Contain("\treturn a\n"));
  }

  [Test]
  public void LoopVariables_CapturedByClosures_KeepTheIrsVariables() {
    var hold = L("hold", IrType.Function(IrType.I32));
    IrLambda Capture() => new(IrType.Function(IrType.I32), [_i], [], [], Block(new IrReturn(R(_i))));
    IrStmt[] Loop(IrLocal[] own) => [
      new IrDeclare(hold, new IrNull(hold.Type)),
      new IrDeclare(_i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), I(3)), Block(new IrAssign(hold, Capture())), Block(Inc(_i))) { PerIteration = own },
      new IrReturn(new IrInvoke(IrType.I32, R(hold), []))];
    var shared = Text(IrType.I32, [], Loop([]));
    Assert.That(shared, Does.Contain("\tvar hold func() int32\n\tvar i int32\n\tfor ; i < 3; i++ {"));
    var own = Emit(new IrModule("M", [Function("f", IrType.I32, [], Loop([_i]))]), "go1.22");
    Assert.That(own, Does.Contain("\tfor i := int32(0); i < 3; i++ {"));
    var before = Emit(new IrModule("M", [Function("f", IrType.I32, [], Loop([_i]))]), "go1.21");
    Assert.That(before, Does.Contain("\tfor i := int32(0); i < 3; i++ {\n\t\ti := i\n\t\thold = func() int32 {"));
  }

  [Test]
  public void ConstructsOutsideTheSubset_AreRefusedByName() {
    var async = new IrFunction("run", true, IrType.Async(IrType.I32), [], [], Block(new IrReturn(I(1))));
    Assert.That(Problems(new IrModule("M", [async])), Has.Some.Contains("PLY2170"));
  }

}
