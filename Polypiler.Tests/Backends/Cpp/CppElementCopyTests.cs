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
/// Elements converted from where they are (#4365). Every module is run by the interpreter before and after. The C++ is
/// compiled and run in <c>tests/features/lang/cpp/be-cpp-element-copies.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppElementCopyTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _list = IrType.List(IrType.U8);
  private static readonly IrType _doubles = IrType.Array(IrType.F64);
  private static readonly IrType _numbers = IrType.List(IrType.F64);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", _list);
  private static readonly IrLocal _s = L("s", _list);
  private static readonly IrLocal _t = L("t", _bytes);
  private static readonly IrLocal _r = L("r", _doubles);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrGlobal _kept = new("kept", _numbers, null);

  private static IrIntrinsic Bytes(params long[] values) => new(IrIntrinsicOp.ArrayOf, _bytes, [.. values.Select(value => C(IrType.U8, value))]);

  private static IrExpr Listed(params long[] values) => new IrCollection(IrCollectionOp.ListFromArray, _list, [Bytes(values)]);

  private static IrCollection Copied(IrExpr list) => new(IrCollectionOp.ListCopyToArray, IrType.Array(list.Type.Element!), [list]);

  private static IrCollection AsList(IrExpr array) => new(IrCollectionOp.ListFromArray, IrType.List(array.Type.Element!), [array]);

  private static IrExpr Length(IrLocal source) => source.Type.IsList ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(source)]) : source.Type.IsArray ? new IrArrayLength(R(source)) : new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(source)]);

  private static IrExpr Element(IrLocal source, IrExpr index) => source.Type.IsList ? new IrCollection(IrCollectionOp.ListGet, source.Type.Element!, [R(source), index]) : new IrArrayLoad(R(source), index);

  private static IrAssign Next(IrLocal at, long step = 1) => new(at, Bin(IrBinaryOp.Add, R(at), I(step)));

  /// <summary>The loop that converts, with another part where one is given.</summary>
  private static IrStmt[] Loop(IrLocal source, IrLocal copy, IrExpr? value = null, IrExpr? length = null, IrExpr? end = null, IrExpr? start = null, IrBinaryOp test = IrBinaryOp.Less, IrStmt? step = null, IrExpr? index = null, IrLocal? target = null, bool isFor = false) {
    var (condition, store, next) = (Bin(test, R(_i), end ?? Length(source)), new IrStore(R(target ?? copy), index ?? R(_i), value ?? new IrConvert(copy.Type.Element!, Element(source, R(_i)))), step ?? Next(_i));
    return [
      new IrDeclare(copy, new IrNewArray(copy.Type, length ?? Length(source))),
      new IrDeclare(_i, start ?? I(0)),
      isFor ? new IrFor(condition, new([store]), new([next])) : new IrWhile(condition, new([store, next]))
    ];
  }

  private static IrFunction Widening(IrLocal source, IrLocal copy, bool isPublic = false, IrStmt[]? loop = null, IrExpr? result = null)
    => Function("widen", isPublic, copy.Type, [source], [.. loop ?? Loop(source, copy), new IrReturn(result ?? R(copy))]);

  private static IrModule Module(IrType result, IrStmt[] statements, params IrFunction[] others) => new("M", [
    Function("f", result, [_n], [new IrDeclare(_x, Listed(1, 2, 200)), .. statements]),
    Function("made", false, _list, [_n], new IrReturn(new IrCollection(IrCollectionOp.ListOf, _list, [new IrConvert(IrType.U8, R(_n)), C(IrType.U8, 7)]))),
    .. others
  ]) { Globals = [_kept] };

  private static IrStmt[] Body(IrExpr copied, params IrStmt[] rest) => [new IrDeclare(_t, copied), .. Loop(_t, _r), .. rest];

  private static string Ran(IrModule module, long n) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n)]);
    return ran.Trap is { } trap ? $"{trap}" : ran.Value?.ToString() ?? "";
  }

  /// <summary>The module afterwards, which is well typed, gives what it gave and is not changed again.</summary>
  private static IrModule After(IrModule module) {
    var copied = CppElementCopies.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(copied)), Is.Empty);
    foreach (var n in new long[] { 0, 1, 255 })
      Assert.That(Ran(copied, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    Assert.That(CppElementCopies.Run(copied), Is.SameAs(copied), "a second run");
    return copied;
  }

  /// <summary>The statements of the function afterwards and how many copies of a range they make.</summary>
  private static string Shape(IrModule module) {
    var after = After(module);
    var (written, body) = (CppElementCopies.Written(after), after.Functions[0].Body);
    return $"{body.Statements.Count - 1} {IrTree.Nodes(body).OfType<IrCall>().Count(call => written.Contains(call.Function))}{(ReferenceEquals(after, module) ? " same" : "")}";
  }

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrExpr Sum(IrLocal array) => Bin(IrBinaryOp.Add, new IrArrayLoad(R(array), I(0)), new IrArrayLoad(R(array), I(1)));

  [Test]
  public void ALoopThatOnlyConverts_IsOneCopy() => Assert.Multiple(() => {
    Assert.That(Shape(Module(IrType.F64, Body(Copied(R(_x)), Return(Sum(_r))))), Is.EqualTo("2 1"), "a list");
    Assert.That(Shape(Module(IrType.F64, Body(Copied(new IrCall("made", _list, [R(_n)])), Return(Sum(_r))))), Is.EqualTo("2 1"), "a list a call gives");
    Assert.That(Shape(Module(IrType.F64, Body(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [Bytes(3, 4, 5), I(1)])]), Return(Sum(_r))))), Is.EqualTo("2 1"), "a part of an array");
    Assert.That(Shape(Module(IrType.F64, [new IrDeclare(_t, Copied(R(_x))), .. Loop(_t, _r, isFor: true), Return(Sum(_r))])), Is.EqualTo("2 1"), "with a head");
  });

  [Test]
  public void TheElementsAsTheyAre_AreTheFirstCopy() {
    var copy = L("c", _bytes);
    Assert.That(Shape(Module(IrType.U8, [new IrDeclare(_t, Copied(R(_x))), .. Loop(_t, copy, Element(_t, R(_i))), Return(new IrArrayLoad(R(copy), I(2)))])), Is.EqualTo("2 0"));
  }

  [Test]
  public void WhatTheNextStatementAloneTakes_HasNoName() {
    var (list, view) = (L("l", _numbers), new IrIntrinsic(IrIntrinsicOp.ViewToArray, _doubles, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.F64), [R(_r)])]));
    IrExpr First() => new IrCollection(IrCollectionOp.ListGet, IrType.F64, [R(list), I(0)]);
    Assert.Multiple(() => {
      Assert.That(Shape(Module(_doubles, Body(Copied(R(_x)), Return(R(_r))))), Is.EqualTo("1 1"), "given back");
      Assert.That(Shape(Module(_doubles, Body(Copied(R(_x)), Return(view)))), Is.EqualTo("1 1"), "a copy given back");
      Assert.That(Shape(Module(IrType.F64, Body(Copied(R(_x)), new IrDeclare(list, AsList(R(_r))), Return(First())))), Is.EqualTo("2 1"), "a new list");
      Assert.That(Shape(Module(IrType.F64, [new IrDeclare(list, AsList(new IrNewArray(_doubles, I(1)))), .. Body(Copied(R(_x)), new IrAssign(list, AsList(R(_r))), Return(First()))])), Is.EqualTo("3 1"), "a variable");
      Assert.That(Shape(Module(IrType.F64, Body(Copied(R(_x)), new IrGlobalAssign(_kept, AsList(R(_r))), Return(new IrCollection(IrCollectionOp.ListGet, IrType.F64, [new IrGlobalRef(_kept), I(0)]))))), Is.EqualTo("2 1"), "a global");
      Assert.That(Shape(Module(IrType.F64, Body(Copied(R(_x)), new IrDeclare(list, AsList(R(_r))), Return(Bin(IrBinaryOp.Add, First(), Sum(_r)))))), Is.EqualTo("3 1"), "read again");
      Assert.That(Shape(Module(IrType.F64, Body(Copied(R(_x)), new IrDeclare(list, AsList(new IrNewArray(_doubles, I(1)))), Return(Bin(IrBinaryOp.Add, First(), new IrArrayLoad(R(_r), I(0))))))), Is.EqualTo("3 1"), "another list");
    });
  }

  [Test]
  public void AFieldTakesTheCopy_AndNothingElseDoes() {
    var type = new IrStructType("Box", [new IrField("items", _numbers, false), new IrField("first", IrType.F64, false)]);
    var (box, part) = (L("b", IrType.Struct(type)), L("p", _doubles));
    string Of(params IrStmt[] rest) => Shape(Module(IrType.F64, [new IrDeclare(box, new IrStructDefault(box.Type)), .. Body(Copied(R(_x)), rest)]) with { Types = [type] });
    IrExpr View(params IrExpr[] range) => new IrIntrinsic(IrIntrinsicOp.ViewToArray, _doubles, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.F64), [R(_r), .. range])]);
    var stored = Return(new IrCollection(IrCollectionOp.ListGet, IrType.F64, [new IrFieldLoad(R(box), type.Fields[0]), I(1)]));
    Assert.Multiple(() => {
      Assert.That(Of(new IrFieldStore(R(box), type.Fields[0], AsList(R(_r))), stored), Is.EqualTo("3 1"), "a field");
      Assert.That(Of(new IrFieldStore(R(box), type.Fields[1], new IrArrayLoad(R(_r), I(0))), Return(new IrFieldLoad(R(box), type.Fields[1]))), Is.EqualTo("4 1"), "an element for a field");
      Assert.That(Of(new IrDeclare(part, View(I(1))), Return(new IrArrayLoad(R(part), I(0)))), Is.EqualTo("4 1"), "a part of it");
      Assert.That(Of(new IrExprStmt(new IrArrayLoad(R(_r), I(0))), Return(F64(1))), Is.EqualTo("4 1"), "a statement that gives it to nothing");
    });
  }

  [Test]
  public void TheOrigin_IsTheFirstContainer() {
    var (array, view) = (Bytes(1, 2), new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [Bytes(1, 2), I(1)]));
    static IrExpr Taken(IrExpr view) => new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [view]);
    Assert.Multiple(() => {
      Assert.That(CppElementCopies.Origin(array), Is.SameAs(array), "no copy");
      Assert.That(CppElementCopies.Origin(Copied(R(_x))), Is.EqualTo(R(_x)), "of a list");
      Assert.That(CppElementCopies.Origin(Taken(view)), Is.SameAs(view), "of a part");
      Assert.That(CppElementCopies.Origin(Taken(new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [Copied(R(_x))]))), Is.EqualTo(R(_x)), "a copy of a copy");
    });
  }

  [Test]
  public void AFunctionThatCopies_IsTheCopy() {
    static string Of(IrLocal source, IrExpr given, IrLocal? copy = null) => Shape(Module(IrType.F64, [Return(new IrArrayLoad(new IrCall("widen", (copy ?? _r).Type, [given]), I(0)))], Widening(source, copy ?? _r)));
    Assert.Multiple(() => {
      Assert.That(Of(L("a", _bytes), Bytes(4, 5)), Is.EqualTo("1 1"), "an array");
      Assert.That(Of(L("a", _bytes), Copied(R(_x))), Is.EqualTo("1 1"), "a copy of a list");
      Assert.That(Of(L("a", _list), R(_x)), Is.EqualTo("1 1"), "a list");
      Assert.That(Of(L("a", _bytes), new IrNull(_bytes)), Is.EqualTo("1 1"), "null traps as before");
      Assert.That(Shape(Module(IrType.F64, [Return(new IrArrayLoad(new IrCall("widen", _doubles, [Bytes(4)]), I(0)))], Widening(L("a", _bytes), _r, isPublic: true))), Is.EqualTo("1 0"), "a public one stays called");
    });
  }

  [Test]
  public void AFunctionNoCallIsLeftOf_IsGone() {
    var after = After(Module(IrType.F64, [Return(new IrArrayLoad(new IrCall("widen", _doubles, [Bytes(4)]), I(0)))], Widening(L("a", _bytes), _r)));
    Assert.That(after.Functions.Select(function => function.Name), Has.No.Member("widen"));
  }

  /// <summary>Each node is rebuilt once: twice would double the work with every level.</summary>
  [Test]
  public void ACopyDeepInAnExpression_IsOneCopy() {
    IrExpr value = new IrArrayLoad(new IrCall("widen", _doubles, [Bytes(4)]), I(0));
    for (var level = 0; level < 60; ++level)
      value = Bin(IrBinaryOp.Add, value, F64(1));
    Assert.That(Shape(Module(IrType.F64, [Return(value)], Widening(L("a", _bytes), _r))), Is.EqualTo("1 1"));
  }

  [Test]
  public void EachCopy_HasAFunctionOfItsOwn() {
    var type = IrType.Function(_doubles, IrType.ReadOnlySpan(IrType.U8));
    IrExpr Call() => new IrArrayLoad(new IrCall("widen", _doubles, [Copied(R(_x))]), I(0));
    var after = After(Module(IrType.F64, [Return(Bin(IrBinaryOp.Add, Call(), Call()))], Widening(L("a", _bytes), _r)));
    var names = CppElementCopies.Written(after);
    Assert.That(names, Has.Count.EqualTo(2));
    var held = after with { Functions = [.. after.Functions, Function("g", type, [], new IrReturn(new IrFunctionRef(type, names.First())))] };
    Assert.That(CppElementCopies.Written(held), Has.Count.EqualTo(1), "one that is a value is written");
  }

  private static IEnumerable<TestCaseData> Types() {
    static TestCaseData Of(IrType from, IrType to, bool isRange, IrConversion contract = IrConversion.Wrap) => new TestCaseData(from, to, contract, isRange).SetArgDisplayNames($"{from} to {to}, {contract}");
    yield return Of(IrType.U8, IrType.U32, true);
    yield return Of(IrType.I32, IrType.U32, true);
    yield return Of(IrType.U32, IrType.U8, true);
    yield return Of(IrType.I64, IrType.F64, true);
    yield return Of(IrType.F64, IrType.F32, true);
    yield return Of(IrType.F32, IrType.F64, true);
    yield return Of(IrType.F64, IrType.I32, false, IrConversion.Saturate);
    yield return Of(IrType.I32, IrType.U8, false, IrConversion.Trap);
  }

  [TestCaseSource(nameof(Types))]
  public void AConversion_IsTheOneOfARangeOrStaysALoop(IrType from, IrType to, IrConversion contract, bool isRange) {
    var (source, copied, copy) = (L("s", IrType.List(from)), L("t", IrType.Array(from)), L("c", IrType.Array(to)));
    var value = new IrConvert(from, new IrConvert(IrType.I32, Element(_x, I(1))));
    var module = Module(to, [new IrDeclare(source, new IrCollection(IrCollectionOp.ListOf, source.Type, [value, value])), new IrDeclare(copied, Copied(R(source))),
      .. Loop(copied, copy, new IrConvert(to, Element(copied, R(_i)), contract)), Return(new IrArrayLoad(R(copy), I(1)))]);
    Assert.That(Shape(module), Is.EqualTo(isRange ? "3 1" : "6 0 same"));
  }

  [Test]
  public void ConversionsInARow_AreOneWhereTheFirstKeepsTheValue() {
    static string Of(params IrType[] steps) => Shape(Module(IrType.F64, [new IrDeclare(_t, Copied(R(_x))), .. Loop(_t, _r, steps.Append(IrType.F64).Aggregate(Element(_t, R(_i)), (value, type) => new IrConvert(type, value))), Return(Sum(_r))]));
    Assert.Multiple(() => {
      Assert.That(Of(IrType.I32), Is.EqualTo("2 1"), "200 as an int");
      Assert.That(Of(IrType.U32, IrType.I64), Is.EqualTo("2 1"), "two steps");
      Assert.That(Of(IrType.I8), Is.EqualTo("5 0 same"), "200 as a signed byte is -56");
      Assert.That(Of(IrType.I8, IrType.I32), Is.EqualTo("5 0 same"), "a signed byte as an int");
    });
  }

  private static IEnumerable<TestCaseData> Others() {
    var other = L("o", _doubles);
    static TestCaseData Of(string name, IrStmt[] loop, params IrStmt[] rest) => new TestCaseData(loop, rest).SetArgDisplayNames(name);
    yield return Of("a copy that is longer", Loop(_t, _r, length: Bin(IrBinaryOp.Add, Length(_t), I(1))));
    yield return Of("a loop that ends earlier", Loop(_t, _r, end: I(2)));
    yield return Of("a loop that starts later", Loop(_t, _r, start: I(1)));
    yield return Of("every second element", Loop(_t, _r, step: Next(_i, 2)));
    yield return Of("one element for all", Loop(_t, _r, new IrConvert(IrType.F64, Element(_t, I(0)))));
    yield return Of("all into one", Loop(_t, _r, index: I(0)));
    yield return Of("a sum", Loop(_t, _r, Bin(IrBinaryOp.Add, new IrConvert(IrType.F64, Element(_t, R(_i))), F64(1))));
    yield return Of("into another array", [new IrDeclare(other, new IrNewArray(_doubles, I(9))), .. Loop(_t, _r, target: other)]);
    yield return Of("a counter that is read again", Loop(_t, _r), new IrStore(R(_r), I(0), new IrConvert(IrType.F64, R(_i))));
    yield return Of("a loop with an end only", [.. Loop(_t, _r).Take(2), new IrWhile(Bin(IrBinaryOp.Less, R(_i), Length(_t)), new([Next(_i)]))]);
    yield return Of("no loop", [.. Loop(_t, _r).Take(2), new IrExprStmt(R(_i))]);
  }

  [TestCaseSource(nameof(Others))]
  public void AnotherLoop_StaysOne(IrStmt[] loop, IrStmt[] rest) {
    var module = Module(IrType.F64, [new IrDeclare(_t, Copied(R(_x))), .. loop, .. rest, Return(Sum(_r))]);
    Assert.That(CppElementCopies.Run(module), Is.SameAs(module));
  }

  /// <summary>The loop reads the variable then, and the copy it was made as stays (#4765).</summary>
  [Test]
  public void ACopySomethingElseNames_StaysAndIsRead() {
    string Of(IrStmt[] before, params IrStmt[] rest) => Shape(Module(IrType.F64, [new IrDeclare(_t, Copied(R(_x))), .. before, .. Loop(_t, _r), .. rest, Return(Sum(_r))]));
    Assert.Multiple(() => {
      Assert.That(Of([new IrDeclare(L("m", IrType.I32), I(0))]), Is.EqualTo("4 1"), "a statement between the two");
      Assert.That(Of([], new IrStore(R(_r), I(0), new IrConvert(IrType.F64, Element(_t, I(1))))), Is.EqualTo("4 1"), "read again");
      Assert.That(Of([], new IrAssign(_t, Bytes(1))), Is.EqualTo("4 1"), "replaced");
      Assert.That(Shape(Module(IrType.F64, Body(Bytes(3, 4), Return(Sum(_r))))), Is.EqualTo("3 1"), "an array of a known length");
    });
  }

  /// <summary>A module whose function makes a copy of a variable that is read behind it as well (#4765).</summary>
  private static IrModule Plain(IrLocal source, IrExpr given, IrLocal copy, IrStmt[] loop, params IrStmt[] rest)
    => Module(IrType.F64, [new IrDeclare(source, given), .. loop, .. rest.Length > 0 ? rest : [ReadBoth(source, copy)]]);

  private static IrStmt ReadBoth(IrLocal source, IrLocal copy) {
    IrExpr first = new IrArrayLoad(R(copy), I(0));
    return Return(Bin(IrBinaryOp.Add, first.Type == IrType.F64 ? first : new IrConvert(IrType.F64, first), new IrConvert(IrType.F64, Length(source))));
  }

  private static IrExpr Viewed(IrType view, IrExpr array) => new IrIntrinsic(IrIntrinsicOp.ViewOf, view, [array]);

  private static IEnumerable<TestCaseData> Sources() {
    static TestCaseData Of(string name, IrType type, IrExpr given) => new TestCaseData(type, given).SetArgDisplayNames(name);
    yield return Of("an array", _bytes, Copied(R(_x)));
    yield return Of("a list", _list, R(_x));
    yield return Of("a read-only view", IrType.ReadOnlySpan(IrType.U8), Viewed(IrType.ReadOnlySpan(IrType.U8), Copied(R(_x))));
    yield return Of("a view", IrType.Span(IrType.U8), Viewed(IrType.Span(IrType.U8), Copied(R(_x))));
    yield return Of("one element", _list, Listed(7));
    yield return Of("no element", _list, new IrCollection(IrCollectionOp.ListNew, _list, []));
    yield return Of("null", _list, new IrNull(_list));
  }

  [TestCaseSource(nameof(Sources))]
  public void ALoopOverAVariable_IsOneCopy(IrType type, IrExpr given) {
    var (source, same) = (L("s", type), L("c", _bytes));
    Assert.Multiple(() => {
      foreach (var isFor in new[] { false, true }) {
        Assert.That(Shape(Plain(source, given, _r, Loop(source, _r, isFor: isFor))), Is.EqualTo("3 1"), "converted");
        Assert.That(Shape(Plain(source, given, same, Loop(source, same, Element(source, R(_i)), isFor: isFor))), Is.EqualTo("3 0"), "as they are");
      }
    });
  }

  [Test]
  public void TheCopyOfAVariable_IsTakenByTheNextStatement() {
    var (source, next) = (L("s", _list), L("c", _doubles));
    Assert.Multiple(() => {
      Assert.That(Shape(Plain(source, R(_x), _r, Loop(source, _r), new IrDeclare(next, R(_r)), ReadBoth(source, next))), Is.EqualTo("3 1"), "declared");
      Assert.That(Shape(Plain(source, R(_x), _r, Loop(source, _r), new IrDeclare(next, R(_r)), new IrStore(R(_r), I(0), F64(9)), ReadBoth(source, next))), Is.EqualTo("5 1"), "two names of one array");
      Assert.That(Shape(Plain(source, R(_x), _r, Loop(source, _r), new IrStore(R(_r), I(0), F64(9)), ReadBoth(source, _r))), Is.EqualTo("4 1"), "written");
    });
  }

  private static IEnumerable<TestCaseData> OtherPlain() {
    var source = _s;
    static TestCaseData Of(string name, params IrStmt[] loop) => new TestCaseData((object)loop).SetArgDisplayNames(name);
    yield return Of("a loop that starts later", Loop(source, _r, start: I(1)));
    yield return Of("every second element", Loop(source, _r, step: Next(_i, 2)));
    yield return Of("a loop that ends earlier", Loop(source, _r, end: I(2)));
    yield return Of("a copy that is longer", Loop(source, _r, length: Bin(IrBinaryOp.Add, Length(source), I(1))));
    yield return Of("a conversion that traps", Loop(source, _r, new IrConvert(IrType.F64, new IrConvert(IrType.I8, Element(source, R(_i)), IrConversion.Trap))));
    yield return Of("a sum", Loop(source, _r, Bin(IrBinaryOp.Add, new IrConvert(IrType.F64, Element(source, R(_i))), F64(1))));
    yield return Of("a counter that is read again", [.. Loop(source, _r), new IrStore(R(_r), I(0), new IrConvert(IrType.F64, R(_i)))]);
  }

  [TestCaseSource(nameof(OtherPlain))]
  public void AnotherLoopOverAVariable_StaysOne(IrStmt[] loop) {
    var module = Plain(_s, R(_x), _r, loop);
    Assert.That(After(module), Is.SameAs(module));
  }

  private static readonly IrLocal _m = L("m", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.Array(IrType.U16));

  private static IrExpr Text(IrExpr units) => new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [units]);

  /// <summary>A loop to the length a variable in front of it holds (#4774).</summary>
  private static IrStmt[] Named(IrLocal source, IrLocal copy, IrExpr? value = null, bool isFor = false) => [new IrDeclare(_m, Length(source)), .. Loop(source, copy, value, R(_m), R(_m), isFor: isFor)];

  [TestCaseSource(nameof(Sources))]
  public void ALoopToALengthInAVariable_IsOneCopy(IrType type, IrExpr given) {
    var (source, same) = (L("s", type), L("c", _bytes));
    Assert.Multiple(() => {
      foreach (var isFor in new[] { false, true }) {
        Assert.That(Shape(Plain(source, given, _r, Named(source, _r, isFor: isFor))), Is.EqualTo("3 1"), "converted");
        Assert.That(Shape(Plain(source, given, same, Named(source, same, Element(source, R(_i)), isFor))), Is.EqualTo("3 0"), "as they are");
      }
    });
  }

  [Test]
  public void TheLengthInAVariable_StaysWhereItIsReadAgain() {
    IrStmt[] Of(IrExpr? length, IrExpr? end) => [new IrDeclare(_m, Length(_s)), .. Loop(_s, _r, length: length, end: end)];
    Assert.Multiple(() => {
      Assert.That(Shape(Plain(_s, R(_x), _r, Named(_s, _r), Return(new IrConvert(IrType.F64, R(_m))))), Is.EqualTo("4 1"), "behind the loop");
      Assert.That(Shape(Plain(_s, R(_x), _r, Named(_s, _r), new IrAssign(_m, I(7)), Return(new IrConvert(IrType.F64, R(_m))))), Is.EqualTo("5 1"), "written behind the loop");
      Assert.That(Shape(Plain(_s, R(_x), _r, Of(R(_m), null))), Is.EqualTo("3 1"), "the array alone");
      Assert.That(Shape(Plain(_s, R(_x), _r, Of(null, R(_m)))), Is.EqualTo("3 1"), "the end alone");
      Assert.That(Shape(Plain(_s, R(_x), _r, Of(null, null))), Is.EqualTo("3 1"), "a variable nothing reads");
    });
  }

  private static IEnumerable<TestCaseData> OtherLengths() {
    static TestCaseData Of(string name, IrStmt[] loop) => new TestCaseData((object)loop).SetArgDisplayNames(name);
    var loop = Loop(_s, _r, length: R(_m), end: R(_m));
    yield return Of("of another list", [new IrDeclare(_m, Length(_x)), .. loop]);
    yield return Of("a number", [new IrDeclare(_m, I(2)), .. loop]);
    yield return Of("the list grows behind it", [new IrDeclare(_m, Length(_s)), new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(_s), C(IrType.U8, 5)])), .. loop]);
    yield return Of("no value", [new IrDeclare(_m, null), new IrAssign(_m, Length(_s)), .. loop]);
  }

  [TestCaseSource(nameof(OtherLengths))]
  public void ALoopToAnotherLength_StaysOne(IrStmt[] loop) {
    var module = Plain(_s, Listed(3, 4, 5), _r, loop);
    Assert.That(After(module), Is.SameAs(module));
  }

  [Test]
  public void ATextOfUnits_TakesTheCopy() {
    string Of(IrStmt[] loop, params IrStmt[] rest) => Shape(Module(IrType.String, [.. loop, .. rest]));
    Assert.Multiple(() => {
      Assert.That(Of(Named(_x, _u), Return(Text(R(_u)))), Is.EqualTo("1 1"), "alone");
      Assert.That(Of(Named(_x, _u), new IrStore(R(_u), I(0), C(IrType.U16, 65)), Return(Text(R(_u)))), Is.EqualTo("3 1"), "a unit is written");
      Assert.That(Of(Named(_x, _u), Return(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [R(_u), I(0), I(2)]))), Is.EqualTo("2 1"), "a part of it");
    });
  }

  [Test]
  public void ATextOfUnits_IsTheConstructorOfARange() {
    string Of(params IrStmt[] statements) => CppEmitter.Emit(CppEmitter.Legalize(Module(IrType.String, statements), () => throw new System.InvalidOperationException())).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;
    IrExpr units = new IrIntrinsic(IrIntrinsicOp.ArrayOf, _u.Type, [C(IrType.U16, 65), new IrConvert(IrType.U16, R(_n))]);
    Assert.Multiple(() => {
      Assert.That(Of([.. Named(_x, _u), Return(Text(R(_u)))]), Does.Contain("string(x.begin(), x.end());").And.Not.Contain("for (").And.Not.Contain("ply_str_of_units").And.Not.Contain("m = "), "of bytes");
      Assert.That(Of([new IrDeclare(_u, units), new IrStore(R(_u), I(0), new IrArrayLoad(R(_u), I(1))), Return(Text(R(_u)))]), Does.Contain("string(u.begin(), u.end());").And.Not.Contain("ply_str_of_units"), "of a variable");
      Assert.That(Of([Return(Text(units))]), Does.Contain("return ply_str_of_units(std::vector<std::uint16_t>{"), "without a name");
    });
  }

  /// <summary>The IR has views of numbers only; a list of anything is copied.</summary>
  [Test]
  public void TruthsOfAList_AreCopied_AndThoseOfAnArrayAreNot() {
    string Of(IrType type, IrExpr given) {
      var (source, copy) = (L("s", type), L("c", IrType.Array(IrType.Bool)));
      return Shape(Module(IrType.Bool, [new IrDeclare(source, given), .. Loop(source, copy, Element(source, R(_i))), Return(new IrConditional(Bin(IrBinaryOp.Equal, Length(source), I(1)), new IrArrayLoad(R(copy), I(0)), new IrConst(IrType.Bool, 0)))]));
    }

    var made = new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.Bool), [new IrConst(IrType.Bool, 1)]);
    Assert.Multiple(() => {
      Assert.That(Of(made.Type, made), Is.EqualTo("3 0"), "a list");
      Assert.That(Of(IrType.Array(IrType.Bool), Copied(made)), Is.EqualTo("5 0 same"), "an array");
    });
  }

  [Test]
  public void AFunctionThatIsACopy_StaysWhatItsCallersRead() {
    string Of(bool isPublic) {
      var after = After(Module(IrType.F64, [Return(F64(1))], Widening(L("a", _list), _r, isPublic)));
      return $"{after.Functions.Single(function => function.Name == "widen").Body.Statements.Count}";
    }

    Assert.Multiple(() => {
      Assert.That(Of(true), Is.EqualTo("1"), "an exported one");
      Assert.That(Of(false), Is.EqualTo("4"), "a private one");
    });
  }

  [Test]
  public void TheCopies_AreAnOptionOfTheLegalization() {
    static bool Copies(TargetPassOptions? passes) => CppEmitter.Legalize(Module(IrType.F64, Body(Copied(R(_x)), Return(Sum(_r)))), () => throw new System.InvalidOperationException(), passes: passes).Functions.Any(function => function.Name == "$copy0");
    Assert.Multiple(() => {
      Assert.That(CppEmitter.ElementCopies.Id, Is.EqualTo("O0010"));
      Assert.That(Copies(null), Is.True);
      Assert.That(Copies(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0010" } }), Is.False);
      Assert.That(Copies(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.False);
    });
  }

  private static string Source(IrType result, params IrStmt[] statements)
    => CppEmitter.Emit(CppEmitter.Legalize(Module(result, statements, Widening(L("a", _bytes), _r)), () => throw new System.InvalidOperationException())).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;

  [Test]
  public void ACopy_IsTheConstructorOfARange() => Assert.Multiple(() => {
    Assert.That(Source(IrType.F64, Body(Copied(R(_x)), Return(Sum(_r)))), Does.Contain("std::vector<std::int32_t> r = std::vector<std::int32_t>(x.begin(), x.end());"), "a name");
    Assert.That(Source(IrType.F64, Body(Copied(new IrCall("made", _list, [R(_n)])), Return(Sum(_r)))), Does.Contain("r = ply_to_vector<std::int32_t>(made(n));"), "a call");
    Assert.That(Source(IrType.F64, Body(Copied(R(_x)), Return(Sum(_r)))), Does.Not.Contain("copy0"), "the function");
  });

  [Test]
  public void ALoopOverAVariable_IsWrittenAsACopy() {
    var (source, same) = (L("s", _list), L("c", _bytes));
    string Of(IrLocal copy, IrExpr? value) => CppEmitter.Emit(CppEmitter.Legalize(Plain(source, new IrCall("made", _list, [R(_n)]), copy, Loop(source, copy, value)), () => throw new System.InvalidOperationException()))
      .Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;
    Assert.Multiple(() => {
      Assert.That(Of(_r, null), Does.Contain("std::vector<std::int32_t>(s.begin(), s.end())").And.Not.Contain("for ("), "converted");
      Assert.That(Of(same, Element(source, R(_i))), Does.Contain("std::vector<std::uint8_t> c = std::vector<std::uint8_t>(s);").And.Not.Contain("for ("), "as they are");
    });
  }

  /// <summary>Two lists put together, the second one given by a call, each part a copy.</summary>
  private static string Joined(string second) {
    var (a, b, r) = (L("a", _bytes), L("b", _bytes), L("r", _bytes));
    IrExpr View(IrLocal array) => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [R(array)]);
    IrStmt Copy(IrLocal source, IrExpr target) => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(source), target]));
    var join = Function("join", false, _bytes, [a, b], new IrDeclare(r, new IrNewArray(_bytes, Bin(IrBinaryOp.Add, Length(a), Length(b)))),
      Copy(a, View(r)), Copy(b, new IrIntrinsic(IrIntrinsicOp.Slice, IrType.Span(IrType.U8), [View(r), Length(a)])), new IrReturn(R(r)));
    var change = Function("change", false, _list, [_x], new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(_x), C(IrType.U8, 5)])), new IrReturn(R(_x)));
    var module = Module(_bytes, [new IrReturn(new IrCall("join", _bytes, [Copied(R(_x)), Copied(new IrCall(second, _list, [second == "made" ? R(_n) : R(_x)]))]))], join, change);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return CppEmitter.Emit(CppEmitter.Legalize(module, () => throw new System.InvalidOperationException())).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;
  }

  [Test]
  public void APartOfAJoin_IsReadWhereItIs() => Assert.Multiple(() => {
    Assert.That(Joined("made"), Does.Contain("ply_join<std::uint8_t>(x, made(n))"), "copies of lists");
    Assert.That(Joined("change"), Does.Not.Contain("ply_join<std::uint8_t>(x"), "a list the other part changes");
  });

}
