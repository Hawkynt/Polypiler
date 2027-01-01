using System;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Lists that are the slice variable itself (#3853): declared once with a list made there and given no other. Their
/// address is the list to whoever else holds it. <c>GoLookupSteps</c> builds and runs them.
/// </summary>
[TestFixture]
public sealed class SliceListTests {

  private static readonly IrType Ints = IrType.List(IrType.I32);

  private static readonly IrType Array = IrType.Array(IrType.I32);

  private static readonly IrLocal List = L("l", Ints);

  private static readonly IrLocal Other = L("k", Ints);

  private static readonly IrLocal Items = L("a", Array);

  private static readonly IrLocal Index = L("i", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  private static IrDeclare Made(params IrExpr[] elements) => new(List, elements.Length == 0 ? Op(IrCollectionOp.ListNew, Ints) : Op(IrCollectionOp.ListOf, Ints, elements));

  private static IrExpr Count(IrLocal list) => Op(IrCollectionOp.ListCount, IrType.I32, R(list));

  private static IrReturn Copy(IrLocal list) => new(Op(IrCollectionOp.ListCopyToArray, Array, R(list)));

  private static string Text(IrType result, IrLocal[] parameters, string? profile, params IrStmt[] statements) => Text(new IrModule("M", [Function("f", result, parameters, statements)]), profile);

  private static string Text(IrModule module, string? profile = null) {
    var text = Emit(module, profile);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  [Test]
  public void TheDeclaration_MakesTheSlice() => Assert.Multiple(() => {
    Assert.That(Text(IrType.I32, [], null, Made(), new IrReturn(Count(List))), Is.EqualTo("l := []int32{}\nreturn int32(len(l))"));
    Assert.That(Text(IrType.I32, [], null, Made(I(1), I(2)), new IrReturn(Count(List))), Is.EqualTo("l := []int32{1, 2}\nreturn int32(len(l))"));
    var copied = new IrDeclare(List, Op(IrCollectionOp.ListFromArray, Ints, R(Items)));
    Assert.That(Text(IrType.I32, [Items], "go1.21", copied, new IrReturn(Count(List))), Is.EqualTo("l := slices.Clone(a)\nreturn int32(len(l))"));
    Assert.That(Text(IrType.I32, [Items], "go1.20", copied, new IrReturn(Count(List))), Is.EqualTo("l := append([]int32{}, a...)\nreturn int32(len(l))"));
    Assert.That(Text(IrType.I32, [Index], null, new IrDeclare(List, Op(IrCollectionOp.ListFromArray, Ints, new IrNewArray(Array, R(Index)))), new IrReturn(Count(List))), Is.EqualTo("l := make([]int32, i)\nreturn int32(len(l))"), "an array made in place");
  });

  [Test]
  public void EveryOperation_IsTheOneOnTheSlice() {
    string After(string? profile, params IrStmt[] statements) => Text(IrType.Void, [Index], profile, [Made(), .. statements])["l := []int32{}\n".Length..];
    Assert.Multiple(() => {
      Assert.That(After(null, Do(IrCollectionOp.ListAdd, R(List), R(Index))), Is.EqualTo("l = append(l, i)"));
      Assert.That(After(null, Do(IrCollectionOp.ListAdd, R(List), I(1)), Do(IrCollectionOp.ListAdd, R(List), I(2))), Is.EqualTo("l = append(l, 1, 2)"));
      Assert.That(After(null, Do(IrCollectionOp.ListSet, R(List), R(Index), I(7))), Is.EqualTo("l[i] = 7"));
      Assert.That(After("go1.21", Do(IrCollectionOp.ListInsert, R(List), R(Index), I(7))), Is.EqualTo("l = slices.Insert(l, int(i), 7)"));
      Assert.That(After("go1.20", Do(IrCollectionOp.ListInsert, R(List), R(Index), I(7))), Is.EqualTo("l = append(l[:i], append([]int32{7}, l[i:]...)...)"));
      Assert.That(After(null, Do(IrCollectionOp.ListRemoveAt, R(List), R(Index))), Is.EqualTo("l = append(l[:i], l[i+1:]...)"));
      Assert.That(After(null, Do(IrCollectionOp.ListClear, R(List))), Is.EqualTo("l = l[:0]"));
      Assert.That(After(null, new IrExprStmt(Op(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), R(List)))), Is.EqualTo("if n := len(l); n > 0 {\n\tl = l[:n-1]\n}"));
      Assert.That(After(null, new IrForEachCollection(R(List), EnumerationMode.Checked, L("e", IrType.I32), null, Block(new IrWriteLine(new IrStrConst("x"))))), Is.EqualTo("for range l {\n\tfmt.Println(\"x\")\n}"));
    });
  }

  /// <summary>The variable never holds another list, so its address is always the same pointer.</summary>
  [Test]
  public void TheListItself_IsTheAddress() {
    var fill = new IrFunction("fill", false, IrType.Void, [Other], [], Block(Do(IrCollectionOp.ListAdd, R(Other), I(1))));
    var passed = Function("f", Ints, [], Made(), new IrExprStmt(new IrCall("fill", IrType.Void, [R(List)])), Do(IrCollectionOp.ListAdd, R(List), Count(List)), new IrReturn(R(List)));
    Assert.That(Text(new IrModule("M", [passed, fill])), Is.EqualTo("l := []int32{}\nfill(&l)\nl = append(l, int32(len(l)))\nreturn &l"));
  }

  [Test]
  public void ACallThatMayChangeTheList_IsTakenFirst() {
    var grow = new IrFunction("grow", false, IrType.I32, [Other], [], Block(Do(IrCollectionOp.ListAdd, R(Other), I(1)), new IrReturn(I(2))));
    var added = Function("f", IrType.I32, [], Made(), Do(IrCollectionOp.ListAdd, R(List), new IrCall("grow", IrType.I32, [R(List)])), new IrReturn(Count(List)));
    Assert.That(Text(new IrModule("M", [added, grow])), Is.EqualTo("l := []int32{}\nt := grow(&l)\nl = append(l, t)\nreturn int32(len(l))"));
  }

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void TheArrayReturned_IsTheSlice_WhereNobodyElseHasTheList(string profile)
    => Assert.That(Text(Array, [Index], profile, Made(), Do(IrCollectionOp.ListAdd, R(List), R(Index)), Copy(List)), Is.EqualTo("l := []int32{}\nl = append(l, i)\nreturn l"));

  [Test]
  public void TheArrayReturned_IsACopy_WhereSomebodyMayHaveTheList() {
    var held = new IrGlobal("held", Ints, Op(IrCollectionOp.ListNew, Ints));
    var keep = new IrFunction("keep", false, IrType.Void, [Other], [], Block(new IrGlobalAssign(held, R(Other))));
    var passed = Function("f", Array, [], Made(), Do(IrCollectionOp.ListAdd, R(List), I(1)), new IrExprStmt(new IrCall("keep", IrType.Void, [R(List)])), Copy(List));
    var handled = Function("f", Array, [], Made(), new IrTry(Block(Do(IrCollectionOp.ListAdd, R(List), I(1)), Copy(List)), [], Block(Do(IrCollectionOp.ListClear, R(List)))));
    var stored = L("r", Array);
    Assert.Multiple(() => {
      Assert.That(Text(new IrModule("M", [passed, keep]) { Globals = [held] }), Does.EndWith("return slices.Clone(l)"));
      Assert.That(Text(new IrModule("M", [passed, keep with { Body = Block() }])), Does.EndWith("return l"), "a function that does not keep it");
      Assert.That(Text(new IrModule("M", [handled])), Does.Contain("slices.Clone(l)"), "a handler runs behind the return");
      Assert.That(Text(Array, [], null, Made(), new IrDeclare(stored, Copy(List).Value), Do(IrCollectionOp.ListAdd, R(List), I(1)), new IrReturn(R(stored))), Does.Contain("r := slices.Clone(l)"), "the list goes on");
      Assert.That(Text(Array, [Other], null, Copy(Other)), Is.EqualTo("return slices.Clone(*k)"), "a parameter");
    });
  }

  /// <summary>Two arrays without elements the module compares are different ones, which slices of the same list would not tell.</summary>
  [Test]
  public void AComparedArray_IsACopy() {
    var same = Function("same", IrType.Bool, [Items, L("b", Array)], new IrReturn(new IrReferenceEquals(R(Items), R(L("b", Array)))));
    Assert.That(Text(new IrModule("M", [Function("f", Array, [], Made(), Do(IrCollectionOp.ListAdd, R(List), I(1)), Copy(List)), same])), Does.Not.Contain("return l\n").And.Not.EndWith("return l"));
  }

  [Test]
  public void AVariableOfMoreThanOneList_StaysAPointer() {
    var again = new IrAssign(List, Op(IrCollectionOp.ListNew, Ints));
    var add = Do(IrCollectionOp.ListAdd, R(List), I(1));
    Assert.Multiple(() => {
      Assert.That(Text(IrType.Void, [], null, Made(), again, add), Does.StartWith("l := &[]int32{}\n"), "assigned");
      Assert.That(Text(IrType.Void, [], null, Block(Made(), add), Block(Made(), add)), Does.Contain("l := &[]int32{}\n"), "declared twice");
      Assert.That(Text(IrType.Void, [Other], null, new IrDeclare(List, R(Other)), add), Is.EqualTo("*k = append(*k, 1)"), "the list of another");
      Assert.That(Text(Ints, [], null, Made(), new IrReturn(R(List))), Is.EqualTo("l := []int32{}\nreturn &l"), "one nothing works on, a slice by GoListValues");
      Assert.That(Text(IrType.I32, [], null, Made(), new IrReturn(Bin(IrBinaryOp.Add, Op(IrCollectionOp.ListCount, IrType.I32, new IrBind(List, Op(IrCollectionOp.ListNew, Ints))), Count(List)))), Does.StartWith("l := &[]int32{}\n"), "bound");
    });
  }

  [Test]
  public void TheElementOfALoop_StaysAPointer() {
    var rows = L("rows", IrType.List(Ints));
    var function = new IrFunction("f", true, IrType.Void, [rows], [List, Other], Block(Made(), Do(IrCollectionOp.ListAdd, R(List), I(1)),
      new IrForEachCollection(R(rows), EnumerationMode.Live, Other, null, Block(Do(IrCollectionOp.ListAdd, R(Other), I(1))))));
    Assert.That(Text(new IrModule("M", [function])), Does.StartWith("l := []int32{}\nl = append(l, 1)\n").And.Contain("*k = append(*k, 1)"));
  }

}
