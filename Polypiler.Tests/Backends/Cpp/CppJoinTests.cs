using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Arrays put together with one allocation (#4334). Every module is run by the interpreter before and after. The C++ is
/// compiled and run in <c>tests/features/lang/cpp/be-cpp-joined-arrays.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppJoinTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _view = IrType.ReadOnlySpan(IrType.U8);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", _bytes);
  private static readonly IrLocal _y = L("y", _bytes);
  private static readonly IrGlobal _calls = new("calls", IrType.I32, I(0));

  private static IrIntrinsic Of(params IrExpr[] elements) => new(IrIntrinsicOp.ArrayOf, _bytes, elements);

  private static IrIntrinsic Bytes(params long[] values) => Of([.. values.Select(value => C(IrType.U8, value))]);

  private static IrIntrinsic View(IrExpr array, bool isRead = false, params IrExpr[] part) => new(IrIntrinsicOp.ViewOf, isRead ? _view : IrType.Span(IrType.U8), [array, .. part]);

  private static IrCall Join(IrExpr left, IrExpr right) => new("join", _bytes, [left, right]);

  private static IrCall Call(string name, IrType type, params IrExpr[] arguments) => new(name, type, arguments);

  private static IrStmt Copy(IrExpr source, IrExpr target) => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [source, target]));

  private static IrIntrinsic From(IrLocal array, IrExpr start) => new(IrIntrinsicOp.Slice, IrType.Span(IrType.U8), [View(R(array)), start]);

  private static IrArrayLength Length(IrLocal array) => new(R(array));

  /// <summary>The function a frontend writes for <c>[...a, ...b]</c>, with other parts where they are given.</summary>
  private static IrFunction Joining(bool isPublic = false, IrExpr? length = null, IrStmt? first = null, IrStmt? second = null, IrExpr? result = null, IrType? type = null) {
    var array = type ?? _bytes;
    var (a, b, r) = (L("a", array), L("b", array), L("r", array));
    return Function("join", isPublic, array, [a, b],
      new IrDeclare(r, new IrNewArray(array, length ?? Bin(IrBinaryOp.Add, Length(a), Length(b)))),
      first ?? Copy(View(R(a)), View(R(r))),
      second ?? Copy(View(R(b)), From(r, Length(a))),
      new IrReturn(result ?? R(r)));
  }

  private static IrModule Module(IrExpr value, IrFunction? join = null) => new("M", [
    Function("f", _bytes, [_n], new IrDeclare(_x, Of(new IrConvert(IrType.U8, R(_n)), C(IrType.U8, 2))), new IrDeclare(_y, Bytes(3, 4, 5)), new IrReturn(value)),
    join ?? Joining(),
    Function("change", false, _bytes, [_x], new IrStore(R(_x), I(0), C(IrType.U8, 9)), new IrReturn(Bytes(6))),
    Function("count", false, _bytes, [_n], new IrGlobalAssign(_calls, R(_n)), new IrReturn(Bytes(7))),
    Function("made", false, _bytes, [_n], new IrDeclare(_y, new IrNewArray(_bytes, I(2))), Copy(View(Bytes(8, 9)), View(R(_y))), new IrReturn(R(_y)))
  ]) { Globals = [_calls] };

  private static string Ran(IrModule module, long n) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n)]);
    return ran.Trap is { } trap ? $"{trap}" : $"{ran.Value}";
  }

  /// <summary>The module afterwards, which is well typed, gives what it gave and is not changed again.</summary>
  private static IrModule After(IrModule module) {
    var joined = CppJoins.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(joined)), Is.Empty);
    foreach (var n in new long[] { 0, 1, 255 })
      Assert.That(Ran(joined, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    return joined;
  }

  /// <summary>The number of views each join takes, and of the calls of the function of two arrays that are left.</summary>
  private static string Shape(IrExpr value, IrFunction? join = null) {
    var module = After(Module(value, join));
    var calls = IrTree.Nodes(module.Functions[0].Body).OfType<IrCall>().ToList();
    var written = CppJoins.Written(module);
    return $"{string.Join(" ", calls.Where(call => written.Contains(call.Function)).Select(call => call.Arguments.Count))}; {calls.Count(call => call.Function == "join")}";
  }

  [Test]
  public void ATreeOfJoins_IsOneCall() => Assert.Multiple(() => {
    Assert.That(Shape(Join(R(_x), R(_y))), Is.EqualTo("2; 0"));
    Assert.That(Shape(Join(Join(R(_x), R(_y)), Bytes(6))), Is.EqualTo("3; 0"), "on the left");
    Assert.That(Shape(Join(Bytes(6), Join(R(_x), R(_y)))), Is.EqualTo("3; 0"), "on the right");
    Assert.That(Shape(Join(Join(R(_x), R(_y)), Join(R(_x), R(_x)))), Is.EqualTo("4; 0"), "on both sides");
    Assert.That(Shape(Join(new IrNewArray(_bytes, I(0)), Join(R(_x), new IrNewArray(_bytes, I(0))))), Is.EqualTo("3; 0"), "parts without elements");
    Assert.That(After(Module(Join(R(_x), R(_y)))).Functions.Select(function => function.Name), Has.No.Member("join"), "the function of two arrays has no call left");
  });

  [Test]
  public void EachJoin_HasAFunctionOfItsOwn() {
    var module = After(Module(Call("change", _bytes, Join(Join(R(_x), R(_y)), Call("change", _bytes, Join(R(_y), R(_x)))))));
    Assert.That(CppJoins.Written(module), Has.Count.EqualTo(2));
    var plain = After(Module(new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(1)), Join(R(_x), R(_y)), Join(R(_y), R(_x)))));
    Assert.That(CppJoins.Written(plain), Has.Count.EqualTo(2));
    Assert.That(CppJoins.Run(plain), Is.SameAs(plain), "a second run finds nothing");
  }

  [Test]
  public void ACopy_IsReadWhereItIs() {
    static string Text(IrExpr copied) => string.Join(" ", After(Module(Join(R(_x), new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [copied])))).Functions.Select(function => IrTree.Nodes(function.Body).OfType<IrIntrinsic>().Count(node => node.Op == IrIntrinsicOp.ViewToArray)));
    Assert.Multiple(() => {
      Assert.That(Text(View(R(_y), true)), Does.StartWith("0"), "a read-only view");
      Assert.That(Text(View(R(_y))), Does.StartWith("0"), "a writable view");
      Assert.That(Text(View(R(_y), true, I(1), I(2))), Does.StartWith("0"), "a part of an array");
    });
  }

  [Test]
  public void APartThatChangesSomething_EndsTheTree() => Assert.Multiple(() => {
    Assert.That(Shape(Join(Join(R(_x), R(_y)), Call("change", _bytes, R(_x)))), Is.EqualTo("2; 1"), "an array");
    Assert.That(Shape(Join(R(_x), Call("count", _bytes, R(_n)))), Is.EqualTo("; 1"), "a global");
    Assert.That(Shape(Join(R(_x), new IrBind(_y, R(_x)))), Is.EqualTo("; 1"), "a variable");
    Assert.That(Shape(Join(Join(Call("change", _bytes, R(_x)), R(_x)), R(_y))), Is.EqualTo("3; 0"), "the first one runs before all others are read");
    Assert.That(Shape(Join(R(_x), Call("made", _bytes, R(_n)))), Is.EqualTo("2; 0"), "a call that fills an array of its own");
  });

  [Test]
  public void NullForAPart_TrapsAsBefore() => Assert.Multiple(() => {
    Assert.That(Shape(Join(new IrNull(_bytes), R(_x))), Is.EqualTo("2; 0"));
    Assert.That(Shape(Join(Join(R(_x), R(_y)), new IrNull(_bytes))), Is.EqualTo("3; 0"));
  });

  private static IEnumerable<TestCaseData> Others() {
    var (a, b, r) = (L("a", _bytes), L("b", _bytes), L("r", _bytes));
    yield return new TestCaseData(Joining(isPublic: true)).SetArgDisplayNames("a public one");
    yield return new TestCaseData(Joining(length: Bin(IrBinaryOp.Add, Length(b), Length(a)))).SetArgDisplayNames("the lengths the other way round");
    yield return new TestCaseData(Joining(length: Bin(IrBinaryOp.Add, Length(a), Bin(IrBinaryOp.Add, Length(b), I(1))))).SetArgDisplayNames("one element more");
    yield return new TestCaseData(Joining(length: Bin(IrBinaryOp.Multiply, Bin(IrBinaryOp.Add, Length(a), Length(b)), I(2)))).SetArgDisplayNames("twice as long");
    yield return new TestCaseData(Joining(first: Copy(View(R(a)), From(r, I(0))))).SetArgDisplayNames("a slice for the first");
    yield return new TestCaseData(Joining(first: Copy(View(R(a), false, I(1)), View(R(r))))).SetArgDisplayNames("a part of the first");
    yield return new TestCaseData(Joining(first: new IrStore(R(r), I(0), C(IrType.U8, 1)))).SetArgDisplayNames("a store for a copy");
    yield return new TestCaseData(Joining(first: Copy(View(R(b)), View(R(r))))).SetArgDisplayNames("the second one twice");
    yield return new TestCaseData(Joining(second: Copy(View(R(b)), From(r, I(2))))).SetArgDisplayNames("another start");
    yield return new TestCaseData(Joining(second: Copy(View(R(a)), From(r, Length(a))))).SetArgDisplayNames("the first one twice");
    yield return new TestCaseData(Joining(second: Copy(View(R(b)), From(b, I(0))))).SetArgDisplayNames("a copy into a parameter");
    yield return new TestCaseData(Joining(second: Copy(View(R(b)), View(R(r))))).SetArgDisplayNames("one over the other");
    yield return new TestCaseData(Joining(result: R(a))).SetArgDisplayNames("another result");
  }

  [TestCaseSource(nameof(Others))]
  public void AnotherFunction_StaysACall(IrFunction function) => Assert.That(Shape(Join(R(_x), R(_y)), function), Is.EqualTo("; 1"));

  [Test]
  public void AFunctionThatIsAValue_IsWritten() {
    var module = After(Module(Join(R(_x), R(_y))));
    var name = CppJoins.Written(module).Single();
    var type = IrType.Function(_bytes, _view, _view);
    var held = module with { Functions = [.. module.Functions, Function("g", type, [], new IrReturn(new IrFunctionRef(type, name)))] };
    Assert.That(CppJoins.Written(held), Is.Empty);
  }

  [Test]
  public void TheJoin_IsAnOptionOfTheLegalization() {
    static bool Joins(TargetPassOptions? passes) => CppEmitter.Legalize(Module(Join(R(_x), R(_y))), () => throw new System.InvalidOperationException(), passes: passes).Functions.All(function => function.Name != "join");
    Assert.Multiple(() => {
      Assert.That(CppEmitter.Joins.Id, Is.EqualTo("O0451"));
      Assert.That(Joins(null), Is.True);
      Assert.That(Joins(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0451" } }), Is.False);
      Assert.That(Joins(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.False);
    });
  }

  private static string Source(IrExpr value) => CppEmitter.Emit(CppEmitter.Legalize(Module(value), () => throw new System.InvalidOperationException())).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;

  [Test]
  public void TheWriter_NamesEachPartItself() => Assert.Multiple(() => {
    var text = Source(Join(Join(R(_x), R(_y)), Bytes(6)));
    Assert.That(text, Does.Contain("return ply_join<std::uint8_t>(x, y, std::array<std::uint8_t, 1>{6u});"));
    Assert.That(text, Does.Contain("std::array<std::uint8_t, 2> x"), "a part stays in the frame");
    Assert.That(text, Does.Not.Contain("join0"), "the function is not written");
    Assert.That(Source(Join(R(_x), new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [View(R(_y), true, I(1), I(2))]))), Does.Contain("ply_join<std::uint8_t>(x, ply_view_of<std::span<const std::uint8_t>>(y, 1, 2))"));
  });

}
