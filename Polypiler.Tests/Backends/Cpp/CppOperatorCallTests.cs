using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Calls of functions that are one operator on integers, as that operator (#3510). Every module is run by the interpreter
/// before and after. The C++ is built and run in <c>tests/features/lang/cpp/be-cpp-operator-calls.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppOperatorCallTests {

  private static readonly IrLocal _x = L("x", IrType.U32);
  private static readonly IrLocal _y = L("y", IrType.U32);
  private static readonly IrLocal _a = L("a", IrType.U32);
  private static readonly IrLocal _b = L("b", IrType.U32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _t = L("t", IrType.U32);

  private static readonly uint[] _edges = [0, 1, 2, 31, 32, 33, 0x7FFFFFFF, 0x80000000, 0x80000001, 0xFFFFFFFE, uint.MaxValue];

  private static IrExpr Int(IrExpr value) => new IrConvert(IrType.I32, value);

  private static IrExpr Word(IrExpr value) => new IrConvert(IrType.U32, value);

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.BitNot, value);

  private static IrExpr Rotate(IrExpr value, IrExpr count) => new IrIntrinsic(IrIntrinsicOp.RotateRight, IrType.U32, [value, count]);

  private static IrExpr Call(string name, params IrExpr[] arguments) => new IrCall(name, IrType.U32, arguments);

  private static IrFunction Private(string name, IrLocal[] parameters, params IrStmt[] body) => Function(name, IrType.U32, parameters, body) with { IsPublic = false };

  private static IrFunction Private(string name, IrLocal[] parameters, IrExpr value) => Private(name, parameters, new IrReturn(value));

  /// <summary>An operator on two words.</summary>
  private static IrFunction Op(string name, IrBinaryOp op) => Private(name, [_a, _b], Bin(op, R(_a), R(_b)));

  /// <summary>What traps for <c>x</c> of 0.</summary>
  private static IrExpr Trap(IrLocal by) => Bin(IrBinaryOp.Divide, U(100), R(by));

  /// <summary><c>f(x, y)</c>, which returns a value, with the functions it calls.</summary>
  private static IrModule Module(IrExpr value, params IrFunction[] functions) => new("M", [Function("f", value.Type, [_x, _y], new IrReturn(value)), .. functions]);

  private static string Ran(IrModule module, uint x, uint y) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.U32, x), IrValue.Of(IrType.U32, y)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>How many calls <c>f</c> has left, the module well typed and its results and traps those of before.</summary>
  private static int Left(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var written = CppOperatorCalls.Run(module);
    Assert.That(IrVerifier.Verify(written), Is.Empty);
    foreach (var x in _edges)
      foreach (var y in _edges)
        Assert.That(Ran(written, x, y), Is.EqualTo(Ran(module, x, y)), $"f({x}, {y})");

    return IrTree.Nodes(written.Functions[0].Body).OfType<IrCall>().Count();
  }

  private static string Text(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static int Left(IrExpr value, params IrFunction[] functions) => Left(Module(value, functions));

  [Test]
  public void TheRoundOfAHash_HasNoCall() {
    IrFunction[] functions = [
      Op("add32", IrBinaryOp.Add),
      Private("xor32", [_n, _t], Word(Bin(IrBinaryOp.Xor, R(_n), Int(R(_t))))),
      Private("not32", [_n], Word(Not(R(_n)))),
      Private("rotR32", [_a, _n], new IrAssign(_n, Bin(IrBinaryOp.And, R(_n), I(31))), new IrReturn(Rotate(R(_a), R(_n))))
    ];
    var value = Call("add32", Call("xor32", Int(Call("rotR32", R(_x), I(6))), Call("rotR32", R(_x), I(25))), Call("not32", Int(R(_y))));
    var module = Module(value, functions);
    Assert.That(Left(module), Is.Zero);
    Assert.That(Text(module), Does.Contain("return (std::rotr(x, 6) ^ std::rotr(x, 25)) + (~y);"));
  }

  [Test]
  public void NoneAndOneOperator_AreWritten_TwoStayACall() {
    Assert.That(Left(Call("g", Int(R(_x))), Private("g", [_n], Word(R(_n)))), Is.Zero);
    Assert.That(Left(Call("g", R(_x)), Private("g", [_a], Bin(IrBinaryOp.And, R(_a), U(255)))), Is.Zero);
    Assert.That(Left(Call("g", R(_x), R(_y)), Private("g", [_a, _b], Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Xor, R(_a), R(_b)), U(1)))), Is.EqualTo(1));
  }

  [TestCase(IrBinaryOp.ShiftLeft)]
  [TestCase(IrBinaryOp.ShiftRight)]
  [TestCase(IrBinaryOp.ShiftRightLogical)]
  public void ACountsMaskSignAndConversion_AreNoOperators(IrBinaryOp op) {
    var count = Bin(IrBinaryOp.And, new IrUnary(IrUnaryOp.Negate, Int(R(_b))), I(31));
    Assert.That(Left(Call("g", R(_x), R(_y)), Private("g", [_a, _b], Bin(op, R(_a), count))), Is.Zero);
    Assert.That(Left(Call("g", R(_x), R(_y)), Private("g", [_a, _b], Bin(op, R(_a), Bin(IrBinaryOp.Add, count, I(1))))), Is.EqualTo(1));
    foreach (var constant in new[] { -1, 0, 1, 31, 32, 33 })
      Assert.That(Left(Call("g", R(_x), I(constant)), Private("g", [_a, _n], Bin(op, R(_a), Bin(IrBinaryOp.And, R(_n), I(31))))), Is.Zero);
  }

  [Test]
  public void ARotationByAnyCount_IsWritten() {
    Assert.That(Left(Call("g", R(_x), Int(R(_y))), Private("g", [_a, _n], Rotate(R(_a), Bin(IrBinaryOp.And, R(_n), I(31))))), Is.Zero);
    foreach (var constant in new[] { -1, 0, 1, 31, 32, 33 })
      Assert.That(Left(Call("g", R(_x), I(constant)), Private("g", [_a, _n], Rotate(R(_a), Bin(IrBinaryOp.And, R(_n), I(31))))), Is.Zero);
  }

  [Test]
  public void AnArgumentThatTraps_IsWrittenOnlyInItsPlace() {
    var minus = Op("g", IrBinaryOp.Subtract);
    var swapped = Private("g", [_a, _b], Bin(IrBinaryOp.Subtract, R(_b), R(_a)));
    Assert.That(Left(Call("g", Trap(_x), Trap(_y)), minus), Is.Zero);
    Assert.That(Left(Call("g", Trap(_x), Trap(_y)), swapped), Is.EqualTo(1));
    Assert.That(Left(Call("g", Trap(_x), U(7)), swapped), Is.Zero, "a constant has no place");
    Assert.That(Left(Call("g", R(_x), Not(R(_y))), swapped), Is.Zero, "nothing to observe");
    Assert.That(Left(Call("g", Trap(_x), R(_y)), Private("g", [_a, _b], Not(R(_b)))), Is.EqualTo(1), "never read");
    Assert.That(Left(Call("g", R(_x), R(_y)), Private("g", [_a, _b], Not(R(_b)))), Is.Zero);
    Assert.That(Left(Call("g", Trap(_x)), Private("g", [_a], Bin(IrBinaryOp.Multiply, R(_a), R(_a)))), Is.EqualTo(1), "read twice");
  }

  [Test]
  public void AnArgumentReadTwice_IsAVariableOrAConstant() {
    var square = Private("g", [_a], Bin(IrBinaryOp.Multiply, R(_a), R(_a)));
    Assert.That(Left(Call("g", R(_x)), square), Is.Zero);
    Assert.That(Left(Call("g", U(3)), square), Is.Zero);
    Assert.That(Left(Call("g", Bin(IrBinaryOp.Add, R(_x), U(1))), square), Is.EqualTo(1));
  }

  private static IEnumerable<TestCaseData> Others() {
    static TestCaseData Of(string name, IrFunction function, params IrExpr[] arguments) => new TestCaseData(function, arguments).SetArgDisplayNames(name);
    var p = L("p", IrType.F64);
    var q = L("q", IrType.Bool);
    yield return Of("division", Op("g", IrBinaryOp.Divide), R(_x), R(_y));
    yield return Of("remainder", Op("g", IrBinaryOp.Remainder), R(_x), R(_y));
    yield return Of("checked sum", Op("g", IrBinaryOp.AddChecked), R(_x), R(_y));
    yield return Of("checked conversion", Private("g", [_a], Word(new IrConvert(IrType.I32, R(_a), IrConversion.Trap))), R(_x));
    yield return Of("checked negation", Private("g", [_n], Word(new IrUnary(IrUnaryOp.NegateChecked, R(_n)))), Int(R(_x)));
    yield return Of("choice", Private("g", [_a, _b], new IrConditional(Bin(IrBinaryOp.Less, R(_a), R(_b)), R(_a), R(_b))), R(_x), R(_y));
    yield return Of("least", Private("g", [_a, _b], new IrIntrinsic(IrIntrinsicOp.Min, IrType.U32, [R(_a), R(_b)])), R(_x), R(_y));
    yield return Of("loop", Private("g", [_a], new IrWhile(Bin(IrBinaryOp.Greater, R(_a), U(9)), Block(new IrAssign(_a, Bin(IrBinaryOp.ShiftRightLogical, R(_a), I(1))))), new IrReturn(R(_a))), R(_x));
    yield return Of("branch", Private("g", [_a], new IrIf(Bin(IrBinaryOp.Greater, R(_a), U(9)), Block(new IrReturn(U(9))), null), new IrReturn(R(_a))), R(_x));
    yield return Of("float", Private("g", [p], new IrConvert(IrType.U32, R(p), IrConversion.Trap)), new IrConvert(IrType.F64, Bin(IrBinaryOp.And, R(_x), U(255))));
    yield return Of("truth value", Private("g", [q], new IrConditional(R(q), U(1), U(0))), Bin(IrBinaryOp.Less, R(_x), R(_y)));
    yield return Of("a variable of its own two operators", Private("g", [_a], new IrDeclare(_t, Bin(IrBinaryOp.Add, Not(R(_a)), U(1))), new IrReturn(R(_t))), R(_x));
    yield return Of("a variable without a value", Private("g", [_a], new IrDeclare(_t, null), new IrAssign(_t, R(_a)), new IrReturn(R(_t))), R(_x));
  }

  [TestCaseSource(nameof(Others))]
  public void AnyOtherBody_StaysACall(IrFunction function, IrExpr[] arguments) => Assert.That(Left(Call("g", arguments), function), Is.EqualTo(1));

  [Test]
  public void AComparison_AndNoParameter_StayCalls() {
    var less = Function("g", IrType.Bool, [_a, _b], new IrReturn(Bin(IrBinaryOp.Less, R(_a), R(_b))));
    Assert.That(Left(new IrConditional(new IrCall("g", IrType.Bool, [R(_x), R(_y)]), U(1), U(0)), less), Is.EqualTo(1));
    Assert.That(Left(Call("g"), Private("g", [], U(7))), Is.EqualTo(1));
  }

  [Test]
  public void AFunctionThatCallsItself_StaysACall() {
    var module = Module(Call("g", R(_x)), Private("g", [_a], Call("h", R(_a))), Private("h", [_a], Call("g", Not(R(_a)))));
    Assert.That(IrTree.Nodes(CppOperatorCalls.Run(module).Functions[0].Body).OfType<IrCall>().Count(), Is.EqualTo(1));
  }

  [Test]
  public void AReference_StaysACall() {
    var reference = _a with { Mode = IrLocalMode.In };
    var module = new IrModule("M", [Function("f", IrType.U32, [_x], new IrReturn(Call("g", new IrRef(R(_x))))), Private("g", [reference], new IrReturn(new IrRefLoad(reference)))]);
    Assert.That(CppOperatorCalls.Run(module), Is.SameAs(module));
  }

  [Test]
  public void Variables_AreReadThrough() {
    var u = L("u", IrType.U32);
    Assert.That(Left(Call("g", R(_x), R(_y)), Private("g", [_a, _b], new IrDeclare(_t, R(_a)), new IrDeclare(u, Bin(IrBinaryOp.Xor, R(_t), R(_b))), new IrReturn(R(u)))), Is.Zero);
    Assert.That(Left(Call("g", R(_x)), Private("g", [_a], new IrAssign(_a, Bin(IrBinaryOp.Add, R(_a), U(1))), new IrReturn(R(_a)))), Is.Zero);
    Assert.That(Left(Call("g", R(_x), R(_y)), Private("g", [_a, _b], new IrDeclare(_t, R(_a)), new IrAssign(_t, R(_b)), new IrReturn(Not(R(_t))))), Is.Zero, "the last value written");
  }

  [TestCase("i8"), TestCase("u8"), TestCase("i16"), TestCase("u16"), TestCase("i32"), TestCase("u32"), TestCase("i64"), TestCase("u64")]
  public void EveryWidth_IsWritten(string name) {
    var type = name switch { "i8" => IrType.I8, "u8" => IrType.U8, "i16" => IrType.I16, "u16" => IrType.U16, "i32" => IrType.I32, "u32" => IrType.U32, "i64" => IrType.I64, _ => IrType.U64 };
    var wide = type.IsWideInteger ? type : IrType.I32;
    var (a, b) = (L("a", type), L("b", type));
    IrExpr Wide(IrLocal local) => type == wide ? R(local) : new IrConvert(wide, R(local));
    IrExpr Sum() => Bin(IrBinaryOp.Add, Wide(a), Wide(b));
    var sum = Function("g", type, [a, b], new IrReturn(type == wide ? Sum() : new IrConvert(type, Sum())));
    IrExpr As(IrLocal local) => type == IrType.U32 ? R(local) : new IrConvert(type, R(local));
    Assert.That(Left(new IrCall("g", type, [As(_x), As(_y)]), sum), Is.Zero);
  }

  [Test]
  public void AChainOfFunctions_IsFollowed() {
    var functions = new[] { Private("g", [_a, _n], Call("h", R(_a), new IrUnary(IrUnaryOp.Negate, R(_n)))), Private("h", [_a, _n], Rotate(R(_a), Bin(IrBinaryOp.And, R(_n), I(31)))) };
    Assert.That(Left(Call("g", R(_x), I(5)), functions), Is.Zero);
  }

  [Test]
  public void CallsAreWritten_InLoopsClosuresBlockValuesAndGlobals() {
    var add = Op("g", IrBinaryOp.Add);
    var next = new IrAssign(_t, Call("g", R(_t), R(_x)));
    var loop = new IrFor(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(next), Block(new IrAssign(_n, Bin(IrBinaryOp.Add, R(_n), I(1)))));
    var value = new IrBlockValue(Block(new IrDeclare(L("v", IrType.U32), Call("g", R(_t), U(1)))), R(L("v", IrType.U32)));
    var function = Function("f", IrType.U32, [_x, _y], new IrDeclare(_t, U(0)), new IrDeclare(_n, I(0)), loop, Block(next), new IrReturn(value));
    var module = new IrModule("M", [function with { Locals = [.. function.Locals, L("v", IrType.U32)] }, add]) { Globals = [new("total", IrType.U32, Call("g", U(2), U(3))), new("other", IrType.U32, null)] };
    Assert.That(Left(module), Is.Zero);
    Assert.That(CppOperatorCalls.Run(module).Globals[0].Initializer, Is.EqualTo(U(5)));

    var size = new IrGlobal("size", IrType.U32, Call("g", U(2), U(3)));
    var twice = new IrGlobal("twice", IrType.U32, Bin(IrBinaryOp.Add, new IrGlobalRef(size), new IrGlobalRef(size)));
    var read = Function("f", IrType.U32, [_x, _y], new IrGlobalAssign(size, Bin(IrBinaryOp.Add, new IrGlobalRef(size), R(_x))), new IrReturn(Bin(IrBinaryOp.Add, new IrGlobalRef(size), new IrGlobalRef(twice))));
    Assert.That(Left(new IrModule("M", [read, add]) { Globals = [size, twice] }), Is.Zero, "what reads a global names the new one");

    var lambda = new IrLambda(IrType.Function(IrType.U32, IrType.U32), [], [_a], [], Block(new IrReturn(Call("g", R(_a), R(_a)))));
    var closed = CppOperatorCalls.Run(new("M", [Function("f", lambda.Type, [], new IrReturn(lambda)), add]));
    Assert.That(IrTree.Nodes(closed.Functions[0].Body).OfType<IrCall>(), Is.Empty);
  }

  [Test]
  public void APlaceStoredToItself_IsNoStatement_OrKeepsTheCallWhereItMayTrap() {
    var word = Private("g", [_n], Word(R(_n)));
    var g = Call("g", Int(R(_x)));
    int Statements(IrStmt statement, IrModule? more = null) {
      var module = (more ?? new IrModule("M", [])) with { Functions = [Function("f", IrType.U32, [_x, _y], statement, new IrReturn(R(_x))), word] };
      var calls = Left(module);
      return 10 * CppOperatorCalls.Run(module).Functions[0].Body.Statements.Count + calls;
    }

    Assert.That(Statements(new IrAssign(_x, g)), Is.EqualTo(10));
    Assert.That(Statements(new IrAssign(_y, g)), Is.EqualTo(20));
    var total = new IrGlobal("total", IrType.U32, null);
    var other = new IrGlobal("other", IrType.U32, null);
    var globals = new IrModule("M", []) { Globals = [total, other] };
    Assert.That(Statements(new IrGlobalAssign(total, Call("g", Int(new IrGlobalRef(total)))), globals), Is.EqualTo(10));
    Assert.That(Statements(new IrGlobalAssign(total, Call("g", Int(new IrGlobalRef(other)))), globals), Is.EqualTo(20));

    var words = L("words", IrType.Array(IrType.U32));
    IrModule Element(IrExpr from) => new("M", [
      Function("f", IrType.U32, [_x, _y], new IrDeclare(words, new IrNewArray(words.Type, I(4))), new IrStore(R(words), Int(R(_x)), Call("g", Int(new IrArrayLoad(R(words), from)))), new IrReturn(R(_y))), word]);
    Assert.That(Left(Element(Int(R(_x)))), Is.EqualTo(1), "a[i] = a[i] traps for its index");
    Assert.That(Left(Element(Int(R(_y)))), Is.Zero);
    Assert.That(Left(Element(I(0))), Is.Zero);
  }

  [Test]
  public void AFieldStoredToItself_KeepsTheCallThatTestsTheObject() {
    var type = new IrClassType("Box");
    var (state, count) = (new IrField("state", IrType.U32, false), new IrField("count", IrType.U32, false));
    type.Define([state, count]);
    type.DefineMembers([], [], [], []);
    var box = L("box", IrType.Object(type));
    int Calls(IrField from) {
      var module = new IrModule("M", [Function("f", IrType.Void, [box], new IrFieldStore(R(box), state, Call("g", Int(new IrFieldLoad(R(box), from))))), Private("g", [_n], Word(R(_n)))]) { Types = [type] };
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      return IrTree.Nodes(CppOperatorCalls.Run(module).Functions[0].Body).OfType<IrCall>().Count();
    }

    Assert.That(Calls(state), Is.EqualTo(1));
    Assert.That(Calls(count), Is.Zero);
  }

  [Test]
  public void AStaticFieldOfAClass_KeepsTheInitializers() {
    var size = new IrGlobal("size", IrType.U32, Call("g", U(2), U(3)));
    var limit = new IrGlobal("limit", IrType.U32, Bin(IrBinaryOp.Add, new IrGlobalRef(size), U(1)));
    var type = new IrClassType("Box");
    type.Define([]);
    type.DefineMembers([], [], [], [limit]);
    var module = Module(Call("g", new IrGlobalRef(limit), R(_x)), Op("g", IrBinaryOp.Add)) with { Globals = [size, limit], Types = [type] };
    Assert.That(Left(module), Is.Zero);
    Assert.That(CppOperatorCalls.Run(module).Globals, Is.SameAs(module.Globals).Or.EqualTo(module.Globals));
  }

  [Test]
  public void ACallForNothing_AndAModuleWithoutSuchCalls_StayAsTheyAre() {
    var add = Op("g", IrBinaryOp.Add);
    var nothing = new IrModule("M", [Function("f", IrType.U32, [_x, _y], new IrExprStmt(Call("g", R(_x), R(_y))), new IrReturn(R(_x))), add]);
    Assert.That(CppOperatorCalls.Run(nothing), Is.SameAs(nothing));
    var none = Module(Not(R(_x)));
    Assert.That(CppOperatorCalls.Run(none with { Functions = [Function("f", IrType.F64, [], new IrReturn(F64(1)))] }).Functions, Has.Count.EqualTo(1));
    var closure = new IrLambda(IrType.Function(IrType.U32, IrType.U32), [], [_a], [], Block(new IrReturn(R(_a))));
    var kept = new IrModule("M", [Function("f", closure.Type, [], new IrReturn(closure)), add]);
    Assert.That(CppOperatorCalls.Run(kept), Is.SameAs(kept));
  }

  [Test]
  public void TheOperator_ComesFromTheCall_AnArgumentFromItsOwnPlace() {
    Origin[] here = [new Synthetic("call")];
    Origin[] there = [new Synthetic("argument")];
    var argument = R(_x) with { Origins = there };
    IrExpr Written(IrFunction function) => ((IrReturn)CppOperatorCalls.Run(Module(Call("g", argument) with { Origins = here }, function)).Functions[0].Body.Statements[0]).Value!;
    Assert.That(Written(Private("g", [_a], Not(R(_a)))).Origins, Is.EqualTo(here));
    Assert.That(Written(Private("g", [_a], R(_a))).Origins, Is.EqualTo(there));
  }

  [Test]
  public void AFunctionOfALibrary_IsLeftToTheInliner() {
    var module = Module(Call("g", R(_x), R(_y)), Op("g", IrBinaryOp.Add)) with { Implementations = [("g", "Add")] };
    Assert.That(CppOperatorCalls.Run(module), Is.SameAs(module));
  }

  /// <summary>g++ reports a function with internal linkage that nothing calls.</summary>
  [Test]
  public void AFunctionThatLosesItsLastCall_Goes_AnyOtherStays() {
    string[] Names(IrModule module) => [.. CppOperatorCalls.Run(module).Functions.Select(function => function.Name)];
    var add = Op("g", IrBinaryOp.Add);
    var chain = new[] { Private("g", [_a], Call("h", R(_a), U(1))), Op("h", IrBinaryOp.Xor) };
    var idle = Private("idle", [_a, _b], Call("k", Trap(_a), Trap(_b)));
    var swapped = Private("k", [_a, _b], Bin(IrBinaryOp.Subtract, R(_b), R(_a)));
    var taken = new IrFunctionRef(IrType.Function(IrType.U32, IrType.U32, IrType.U32), "g");
    Assert.Multiple(() => {
      Assert.That(Names(Module(Call("g", R(_x), R(_y)), add)), Is.EqualTo(new[] { "f" }));
      Assert.That(Names(Module(Call("g", R(_x)), chain)), Is.EqualTo(new[] { "f" }), "a chain");
      Assert.That(Names(Module(Call("g", R(_x), R(_y)), add with { IsPublic = true })), Is.EqualTo(new[] { "f", "g" }), "public");
      Assert.That(Names(Module(Call("k", R(_x), R(_y)), idle, swapped)), Is.EqualTo(new[] { "f", "idle", "k" }), "still called by what nothing called before");
      Assert.That(Names(new("M", [Function("f", taken.Type, [_x], new IrExprStmt(Call("g", R(_x), R(_x))), new IrReturn(taken)), Function("e", IrType.U32, [_x], new IrReturn(Call("g", R(_x), R(_x)))), add])), Is.EqualTo(new[] { "f", "e", "g" }), "taken as a value");
    });
  }

  [Test]
  public void TheOptions_SwitchItOff() {
    var module = Module(Call("g", R(_x), R(_y)), Op("g", IrBinaryOp.Add));
    bool Calls(TargetPassOptions? passes) => IrTree.Nodes(CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes).Functions[0].Body).OfType<IrCall>().Any();
    Assert.That(Calls(null), Is.False);
    Assert.That(Calls(TargetPassOptions.None), Is.True);
    Assert.That(Calls(new() { Disabled = new HashSet<string> { "O0006" } }), Is.True);
    Assert.That(CppEmitter.OperatorCalls.Id, Is.EqualTo("O0006"));
  }

}
