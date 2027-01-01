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
/// Lists put together with one allocation (#4385). Every module is run by the interpreter before and after. The C++ is
/// compiled and run in <c>tests/features/lang/cpp/be-cpp-joined-arrays.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppListJoinTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _list = IrType.List(IrType.U8);
  private static readonly IrType _words = IrType.List(IrType.U32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _a = L("a", _list);
  private static readonly IrLocal _b = L("b", _bytes);
  private static readonly IrGlobal _calls = new("calls", IrType.I32, I(0));

  private static IrIntrinsic Bytes(params long[] values) => new(IrIntrinsicOp.ArrayOf, _bytes, [.. values.Select(value => C(IrType.U8, value))]);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrCollection New(IrType? type = null) => Op(IrCollectionOp.ListNew, type ?? _list);

  private static IrCollection Listed(IrExpr array) => Op(IrCollectionOp.ListFromArray, _list, array);

  private static IrCollection Copied(IrExpr list) => Op(IrCollectionOp.ListCopyToArray, IrType.Array(list.Type.Element!), list);

  private static IrCall Call(string name, IrType type, params IrExpr[] arguments) => new(name, type, arguments);

  /// <summary>The appends of a chain, one behind the other: each part to the list the ones before it are in.</summary>
  private static IrExpr Chain(IrExpr start, params IrExpr[] parts)
    => parts.Aggregate(start, (list, part) => Call($"{(list.Type == _words ? "words" : "append")}{(part.Type.IsList ? "" : "Array")}", list.Type, list, part));

  /// <summary>The function a frontend writes for a part, with others where they are given.</summary>
  private static IrFunction Append(string name, IrType list, IrType part, bool isPublic = false, long start = 0, long step = 1, IrExpr? value = null, IrExpr? end = null, IrStmt? before = null, IrExpr? result = null) {
    var (r, p, i) = (L("r", list), L("p", part), L("i", IrType.I32));
    var length = part.IsList ? (IrExpr)Op(IrCollectionOp.ListCount, IrType.I32, R(p)) : new IrArrayLength(R(p));
    var element = part.IsList ? (IrExpr)Op(IrCollectionOp.ListGet, part.Element!, R(p), R(i)) : new IrArrayLoad(R(p), R(i));
    var added = value ?? (part.Element == list.Element ? element : new IrConvert(list.Element!, element));
    return Function(name, isPublic, list, [r, p], [
      .. before is null ? System.Array.Empty<IrStmt>() : [before],
      new IrDeclare(i, I(start)),
      new IrWhile(Bin(IrBinaryOp.Less, R(i), end ?? length), new([new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(r), added)), new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(step)))])),
      new IrReturn(result ?? R(r))
    ]);
  }

  private static IrModule Module(IrExpr value, IrFunction? append = null) => new("M", [
    Function("f", value.Type, [_n], new IrDeclare(_a, Listed(new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, [new IrConvert(IrType.U8, R(_n)), C(IrType.U8, 2)]))), new IrDeclare(_b, Bytes(3, 4, 5)), new IrReturn(value)),
    append ?? Append("append", _list, _list), Append("appendArray", _list, _bytes), Append("words", _words, _list), Append("wordsArray", _words, _bytes),
    Function("change", false, _bytes, [_a], new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(_a), C(IrType.U8, 9))), new IrReturn(Bytes(6))),
    Function("count", false, _bytes, [_n], new IrGlobalAssign(_calls, R(_n)), new IrReturn(Bytes(7)))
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
    Assert.That(CppJoins.Run(joined), Is.SameAs(joined), "a second run finds nothing");
    return joined;
  }

  /// <summary>The number of parts of each join in the function, and of the appends that are left in it.</summary>
  private static string Shape(IrExpr value, IrFunction? append = null) {
    var module = After(Module(value, append));
    var calls = IrTree.Nodes(module.Functions[0].Body).OfType<IrCall>().ToList();
    var written = CppJoins.Written(module);
    return $"{string.Join(" ", calls.Where(call => written.Contains(call.Function)).Select(call => call.Arguments.Count))}; {calls.Count(call => call.Function.StartsWith("append", System.StringComparison.Ordinal) || call.Function.StartsWith("words", System.StringComparison.Ordinal))}";
  }

  [Test]
  public void AChainOfAppends_IsOneJoin() => Assert.Multiple(() => {
    Assert.That(Shape(Copied(Chain(New(), R(_a), R(_b)))), Is.EqualTo("2; 0"), "an array");
    Assert.That(Shape(Chain(New(), R(_a), R(_b))), Is.EqualTo("2; 0"), "a list");
    Assert.That(Shape(Copied(Chain(New(), R(_a), R(_b), R(_a), Bytes()))), Is.EqualTo("4; 0"), "a part without elements");
    Assert.That(Shape(Copied(Chain(New(), R(_a)))), Is.EqualTo("; 0"), "one part is a copy");
    Assert.That(Shape(Copied(New())), Is.EqualTo("; 0"), "no part");
    Assert.That(After(Module(Copied(Chain(New(), R(_a), R(_b))))).Functions.Select(function => function.Name), Has.No.Member("append"), "nothing calls the function");
  });

  [Test]
  public void AChainInAChain_IsOneJoin() => Assert.Multiple(() => {
    Assert.That(Shape(Copied(Chain(New(), Copied(Chain(New(), R(_a), R(_b))), R(_a)))), Is.EqualTo("3; 0"), "an array of one");
    Assert.That(Shape(Copied(Chain(New(), R(_a), Chain(New(), R(_b), R(_a))))), Is.EqualTo("3; 0"), "a list");
    Assert.That(Shape(Copied(Chain(New(_words), Chain(New(), R(_a), R(_b)), R(_a)))), Is.EqualTo("2 2; 0"), "one of narrower numbers is a part");
  });

  [Test]
  public void AJoinOfTwoArrays_TakesTheListsInIt() {
    var (a, b, r) = (L("a", _bytes), L("b", _bytes), L("r", _bytes));
    IrExpr View(IrLocal array) => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [R(array)]);
    IrStmt Copy(IrLocal part, IrExpr target) => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(part), target]));
    var pair = Function("append2", false, _bytes, [a, b], new IrDeclare(r, new IrNewArray(_bytes, Bin(IrBinaryOp.Add, new IrArrayLength(R(a)), new IrArrayLength(R(b))))),
      Copy(a, View(r)), Copy(b, new IrIntrinsic(IrIntrinsicOp.Slice, IrType.Span(IrType.U8), [View(r), new IrArrayLength(R(a))])), new IrReturn(R(r)));
    string Shape(IrExpr left, IrExpr right) {
      var module = Module(Call("append2", _bytes, left, right));
      var after = After(module with { Functions = [.. module.Functions, pair] });
      return string.Join(" ", IrTree.Nodes(after.Functions[0].Body).OfType<IrCall>().Select(call => $"{call.Function}:{call.Arguments.Count}"));
    }

    Assert.Multiple(() => {
      Assert.That(Shape(Copied(Chain(New(), R(_a), R(_b))), R(_b)), Is.EqualTo("$join0:3"));
      Assert.That(Shape(Copied(New()), R(_b)), Is.Empty, "one part is left, which is copied");
      Assert.That(Shape(Copied(New()), Copied(New())), Is.EqualTo("append2:2"), "no part is left");
    });
  }

  [Test]
  public void NarrowerNumbers_AreConverted() {
    var module = After(Module(Copied(Chain(New(_words), R(_a), R(_b)))));
    Assert.Multiple(() => {
      Assert.That(CppJoins.Written(module), Has.Count.EqualTo(1));
      Assert.That(CppElementCopies.Written(module), Has.Count.EqualTo(2), "each part has its conversion");
    });
  }

  [Test]
  public void AListThatIsThere_IsAppendedTo() => Assert.That(Shape(Copied(Chain(R(_a), R(_b)))), Is.EqualTo("; 1"));

  [Test]
  public void APartThatChangesSomething_EndsTheJoin() => Assert.Multiple(() => {
    Assert.That(Shape(Copied(Chain(New(), R(_a), R(_b), Call("change", _bytes, R(_a))))), Is.EqualTo("2; 1"), "a list");
    Assert.That(Shape(Copied(Chain(New(), R(_a), Call("count", _bytes, R(_n)), R(_b)))), Is.EqualTo("; 2"), "a global");
    Assert.That(Shape(Copied(Chain(New(), Call("change", _bytes, R(_a)), R(_a)))), Is.EqualTo("2; 0"), "the first one runs before the others are read");
  });

  [Test]
  public void NullForAPart_TrapsAsBefore() => Assert.Multiple(() => {
    Assert.That(Shape(Copied(Chain(New(), new IrNull(_list), R(_b)))), Is.EqualTo("2; 0"));
    Assert.That(Shape(Copied(Chain(New(), R(_b), new IrNull(_list)))), Is.EqualTo("2; 0"));
    Assert.That(Shape(Copied(Chain(New(), new IrNull(_list)))), Is.EqualTo("; 0"));
  });

  private static IEnumerable<TestCaseData> Others() {
    var (p, i) = (L("p", _list), L("i", IrType.I32));
    yield return new TestCaseData(Append("append", _list, _list, isPublic: true)).SetArgDisplayNames("a public one");
    yield return new TestCaseData(Append("append", _list, _list, start: 1)).SetArgDisplayNames("another start");
    yield return new TestCaseData(Append("append", _list, _list, step: 2)).SetArgDisplayNames("every second element");
    yield return new TestCaseData(Append("append", _list, _list, end: I(1))).SetArgDisplayNames("the first element alone");
    yield return new TestCaseData(Append("append", _list, _list, value: C(IrType.U8, 1))).SetArgDisplayNames("another value");
    yield return new TestCaseData(Append("append", _list, _list, result: New())).SetArgDisplayNames("another result");
    yield return new TestCaseData(Append("append", _list, _list, before: new IrGlobalAssign(_calls, I(1)))).SetArgDisplayNames("a statement more");
  }

  [TestCaseSource(nameof(Others))]
  public void AnotherFunction_StaysACall(IrFunction function) => Assert.That(Shape(Copied(Chain(New(), R(_a), R(_a))), function), Is.EqualTo("; 2"));

  [Test]
  public void AConversionThatMayChangeANumber_StaysACall() {
    var narrowed = Append("append", _list, _words);
    var module = Module(Copied(Chain(New(), Chain(New(_words), R(_a)))), narrowed);
    var after = After(module);
    Assert.That(IrTree.Nodes(after.Functions[0].Body).OfType<IrCall>().Select(call => call.Function), Does.Contain("append"));
  }

  [Test]
  public void TheJoin_IsAnOptionOfTheLegalization() {
    static bool Joins(TargetPassOptions? passes) => CppEmitter.Legalize(Module(Copied(Chain(New(), R(_a), R(_b)))), () => throw new System.InvalidOperationException(), passes: passes).Functions.All(function => function.Name != "append");
    Assert.Multiple(() => {
      Assert.That(Joins(null), Is.True);
      Assert.That(Joins(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0451" } }), Is.False);
      Assert.That(Joins(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.False);
    });
  }

  private static string Source(IrExpr value) => Text(Module(value));

  private static string Text(IrModule module) => CppEmitter.Emit(CppEmitter.Legalize(module, () => throw new System.InvalidOperationException())).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;

  [Test]
  public void AJoin_IsKnownToBeThere() {
    var made = L("m", _list);
    var module = Module(Chain(New(), R(_a), R(_b)));
    var function = Function("f", _list, [_n], new IrDeclare(_a, Listed(Bytes(1, 2))), new IrDeclare(_b, Bytes(3)), new IrDeclare(made, Chain(New(), R(_a), R(_b))),
      new IrIf(Bin(IrBinaryOp.Less, R(_n), I(1)), new([new IrAssign(made, R(_a))]), null),
      new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(made), C(IrType.U8, 1))), new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(_a), C(IrType.U8, 2))), new IrReturn(R(made)));
    var text = Text(module with { Functions = [function, .. module.Functions.Skip(1)] });
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("std::make_shared<std::vector<std::uint8_t>>(ply_join<std::uint8_t>("));
      Assert.That(text, Does.Not.Contain("ply_deref("), "neither the join nor the list is tested for null");
    });
  }

  [Test]
  public void TheWriter_ReadsEachListWhereItIs() => Assert.Multiple(() => {
    var text = Source(Copied(Chain(New(), R(_a), R(_b), R(_a))));
    Assert.That(text, Does.Contain("return ply_join<std::uint8_t>(a, b, a);"));
    Assert.That(text, Does.Not.Contain("append"), "no function is written");
    Assert.That(Source(Copied(Chain(New(_words), R(_a), R(_b)))), Does.Contain("return ply_join<std::uint32_t>(a, b);"), "the join converts");
  });

}
