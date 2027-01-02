using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Lists in Go (#2890): a list is a pointer to a slice, so that every holder sees it grow; each
/// operation is Go's own on the slice, with the package <c>slices</c> from 1.21 and a loop or
/// <c>append</c> before; a value whose evaluation may change the length of the list is taken first; a
/// loop is a <c>range</c> where its body changes no such list. <c>GoListSteps</c> builds and runs them.
/// </summary>
[TestFixture]
public sealed class ListTests {

  private static readonly IrType Ints = IrType.List(IrType.I32);

  private static readonly IrType Doubles = IrType.List(IrType.F64);

  private static readonly IrLocal List = L("l", Ints);

  private static readonly IrLocal Index = L("i", IrType.I32);

  private static readonly IrLocal Value = L("v", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  /// <summary>The body of <c>F</c>, a function of <paramref name="parameters"/> that runs statements, without its braces and first tabs.</summary>
  private static string Text(IrLocal[] parameters, string? profile, params IrStmt[] statements) => BodyOf(new IrModule("M", [Function("f", IrType.Void, parameters, statements)]), profile);

  private static string BodyOf(IrModule module, string? profile = null) {
    var text = Emit(module, profile);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..(text.IndexOf("\n}\n", start, StringComparison.Ordinal))].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string Returned(IrExpr value, string? profile, params IrLocal[] parameters)
    => BodyOf(new IrModule("M", [Function("f", value.Type, parameters, new IrReturn(value))]), profile);

  [Test]
  public void AListIsAPointerToASlice_AndTheAbsentOneIsNil() {
    var none = new IrNull(Ints);
    var text = Emit(new IrModule("M", [Function("f", Ints, [L("x", Ints), L("y", Ints)], new IrReturn(R(L("x", Ints))))]));
    Assert.Multiple(() => {
      Assert.That(Emit(new IrModule("M", [Function("f", Ints, [List], new IrReturn(R(List)))])), Does.Contain("func F(l *[]int32) *[]int32 {"));
      Assert.That(text, Does.Contain("func F(x, y *[]int32) *[]int32 {"));
      Assert.That(Returned(none, null), Is.EqualTo("return nil"));
      Assert.That(Returned(new IrIsNull(R(List)), null, List), Is.EqualTo("return l == nil"));
    });
  }

  [Test]
  public void NewLists_AreAddressesOfLiterals() => Assert.Multiple(() => {
    Assert.That(Returned(Op(IrCollectionOp.ListNew, Ints), null), Is.EqualTo("return &[]int32{}"));
    Assert.That(Returned(Op(IrCollectionOp.ListOf, Ints, I(1), I(2)), null), Is.EqualTo("return &[]int32{1, 2}"));
    Assert.That(Returned(Op(IrCollectionOp.ListOf, IrType.List(Ints), R(List), Op(IrCollectionOp.ListNew, Ints)), null, List), Is.EqualTo("return &[]*[]int32{l, {}}"));
    Assert.That(Returned(Op(IrCollectionOp.ListOf, Ints, [.. Enumerable.Range(0, 9).Select(value => I(value))]), null), Is.EqualTo("return &[]int32{\n\t0, 1, 2, 3, 4, 5, 6, 7,\n\t8,\n}"));
  });

  [TestCase("go1.18", "append([]int32{}, a...)")]
  [TestCase("go1.20", "append([]int32{}, a...)")]
  [TestCase("go1.21", "slices.Clone(a)")]
  [TestCase("go1.27", "slices.Clone(a)")]
  public void AListOfAnArray_HoldsACopy(string profile, string copy)
    => Assert.That(Returned(Op(IrCollectionOp.ListFromArray, Ints, R(L("a", IrType.Array(IrType.I32)))), profile, L("a", IrType.Array(IrType.I32))), Is.EqualTo(profile == "go1.27" ? $"return new({copy})" : $"t := {copy}\nreturn &t"));

  [Test]
  public void AListOfAnArrayMadeInPlace_HoldsThatArray() => Assert.Multiple(() => {
    var array = IrType.Array(IrType.I32);
    Assert.That(Returned(Op(IrCollectionOp.ListFromArray, Ints, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [I(1), I(2)])), null), Is.EqualTo("return &[]int32{1, 2}"));
    Assert.That(Returned(Op(IrCollectionOp.ListFromArray, Ints, new IrNewArray(array, R(Index))), null, Index), Is.EqualTo("return new(make([]int32, i))"));
  });

  /// <summary>A slice the statement itself makes has no other holder (#3114): <c>[...a]</c> of an array.</summary>
  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void AListOfASliceJustMade_IsNotCopiedAgain(string profile) => Assert.Multiple(() => {
    var array = IrType.Array(IrType.I32);
    var view = L("v", IrType.Span(IrType.I32));
    Assert.That(Returned(Op(IrCollectionOp.ListFromArray, Ints, new IrIntrinsic(IrIntrinsicOp.ViewToArray, array, [R(view)])), profile, view), Is.EqualTo(profile == "go1.27" ? "return new(append([]int32{}, v...))" : "t := append([]int32{}, v...)\nreturn &t"));
    Assert.That(Returned(Op(IrCollectionOp.ListCopyToArray, array, Op(IrCollectionOp.ListOf, Ints, I(1))), profile), Is.EqualTo("return []int32{1}"), "a literal");
    Assert.That(Returned(Op(IrCollectionOp.ListCopyToArray, array, Op(IrCollectionOp.ListNew, Ints)), profile), Is.EqualTo("return []int32{}"), "an empty one, not nil");
  });

  [TestCase("go1.20", "append([]int32{}, *l...)")]
  [TestCase("go1.21", "slices.Clone(*l)")]
  public void AnArrayOfAList_IsACopy(string profile, string copy)
    => Assert.That(Returned(Op(IrCollectionOp.ListCopyToArray, IrType.Array(IrType.I32), R(List)), profile, List), Is.EqualTo("return " + copy));

  [Test]
  public void ReadsAndWrites_AreGosOnTheSlice() {
    IrExpr Get(IrExpr index) => Op(IrCollectionOp.ListGet, IrType.I32, R(List), index);
    var other = L("k", IrType.I32);
    Assert.Multiple(() => {
      Assert.That(Returned(Op(IrCollectionOp.ListCount, IrType.I32, R(List)), null, List), Is.EqualTo("return int32(len(*l))"));
      Assert.That(Returned(Get(R(Index)), null, List, Index), Is.EqualTo("return (*l)[i]"));
      Assert.That(Text([List, Index, Value], null, Do(IrCollectionOp.ListSet, R(List), R(Index), R(Value))), Is.EqualTo("(*l)[i] = v"));
      Assert.That(Text([List, Index, Value], null, Do(IrCollectionOp.ListSet, R(List), R(Index), Bin(IrBinaryOp.Xor, Get(R(Index)), R(Value)))), Is.EqualTo("(*l)[i] ^= v"));
      Assert.That(Text([List, Index], null, Do(IrCollectionOp.ListSet, R(List), R(Index), Bin(IrBinaryOp.Add, Get(R(Index)), I(1)))), Is.EqualTo("(*l)[i]++"));
      Assert.That(Text([List], null, Do(IrCollectionOp.ListSet, R(List), I(0), Bin(IrBinaryOp.Subtract, Get(I(0)), I(1)))), Is.EqualTo("(*l)[0]--"));
      Assert.That(Text([List, Index, other], null, Do(IrCollectionOp.ListSet, R(List), R(Index), Bin(IrBinaryOp.Add, Get(R(other)), I(1)))), Is.EqualTo("(*l)[i] = (*l)[k] + 1"), "another element");
      Assert.That(Text([List, Index, Value], null, Do(IrCollectionOp.ListSet, R(List), R(Index), Bin(IrBinaryOp.ShiftLeft, Get(R(Index)), R(Value)))), Is.EqualTo("(*l)[i] <<= v & 31"));
      Assert.That(Text([List, Index], null, new IrExprStmt(Get(R(Index)))), Is.EqualTo("_ = (*l)[i]"), "a read that may panic");
    });
  }

  [Test]
  public void Changes_AssignTheSlice() => Assert.Multiple(() => {
    Assert.That(Text([List, Value], null, Do(IrCollectionOp.ListAdd, R(List), R(Value))), Is.EqualTo("*l = append(*l, v)"));
    Assert.That(Text([List, Index, Value], "go1.21", Do(IrCollectionOp.ListInsert, R(List), R(Index), R(Value))), Is.EqualTo("*l = slices.Insert(*l, int(i), v)"));
    Assert.That(Text([List, Value], "go1.21", Do(IrCollectionOp.ListInsert, R(List), I(0), R(Value))), Is.EqualTo("*l = slices.Insert(*l, 0, v)"));
    Assert.That(Text([List, Index, Value], "go1.20", Do(IrCollectionOp.ListInsert, R(List), R(Index), R(Value))), Is.EqualTo("*l = append((*l)[:i], append([]int32{v}, (*l)[i:]...)...)"));
    Assert.That(Text([List, Index], null, Do(IrCollectionOp.ListRemoveAt, R(List), R(Index))), Is.EqualTo("*l = append((*l)[:i], (*l)[i+1:]...)"));
    Assert.That(Text([List], null, Do(IrCollectionOp.ListRemoveAt, R(List), I(2))), Is.EqualTo("*l = append((*l)[:2], (*l)[3:]...)"));
    Assert.That(Text([List], null, Do(IrCollectionOp.ListRemoveAt, R(List), I(0))), Is.EqualTo("*l = (*l)[1:]"));
    Assert.That(Text([List], null, Do(IrCollectionOp.ListRemoveAt, R(List), Bin(IrBinaryOp.Subtract, Op(IrCollectionOp.ListCount, IrType.I32, R(List)), I(1)))),
      Is.EqualTo("t := int32(len(*l)) - 1\n*l = append((*l)[:t], (*l)[t+1:]...)"), "an index read twice");
    Assert.That(Text([List], null, Do(IrCollectionOp.ListClear, R(List))), Is.EqualTo("*l = (*l)[:0]"));
  });

  [Test]
  public void TheLastElementRemoved_IsNoneOfAnEmptyList() {
    var names = IrType.List(Ints);
    var rows = L("l", names);
    Assert.Multiple(() => {
      Assert.That(Text([List], null, new IrExprStmt(Op(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), R(List)))), Is.EqualTo("if n := len(*l); n > 0 {\n\t*l = (*l)[:n-1]\n}"));
      Assert.That(Returned(Op(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), R(List)), null, List),
        Is.EqualTo("var t *int32\nif n := len(*l); n > 0 {\n\tt = new((*l)[n-1])\n\t*l = (*l)[:n-1]\n}\nreturn t"));
    });
  }

  [Test]
  public void TheLastObjectRemoved_IsTheObjectItself() {
    var box = new IrClassType("Box");
    box.Define([new IrField("Value", IrType.I32, false)]);
    box.DefineMembers([], [], [], []);
    var boxes = L("l", IrType.List(IrType.Object(box)));
    var text = Emit(new IrModule("M", [Function("f", IrType.Object(box), [boxes], new IrReturn(Op(IrCollectionOp.ListRemoveLast, IrType.Object(box), R(boxes))))]) { Types = [box] });
    Assert.That(text, Does.Contain("var t *Box\n").And.Contain("t = (*l)[n-1]\n"));
  }

  [TestCase(IrCollectionOp.ListContains, "return slices.Contains(*l, v)")]
  [TestCase(IrCollectionOp.ListIncludesSameValueZero, "return slices.Contains(*l, v)")]
  [TestCase(IrCollectionOp.ListIndexOfEquals, "return int32(slices.Index(*l, v))")]
  [TestCase(IrCollectionOp.ListIndexOfStrict, "return int32(slices.Index(*l, v))")]
  public void ASearchOfIntegers_IsThatOfSlices(IrCollectionOp op, string expected)
    => Assert.That(Returned(Op(op, op is IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero ? IrType.Bool : IrType.I32, R(List), R(Value)), "go1.21", List, Value), Is.EqualTo(expected));

  [Test]
  public void ASearchBeforeSlices_IsALoop() => Assert.Multiple(() => {
    Assert.That(Returned(Op(IrCollectionOp.ListContains, IrType.Bool, R(List), R(Value)), "go1.20", List, Value),
      Is.EqualTo("t := false\nfor _, x := range *l {\n\tif x == v {\n\t\tt = true\n\t\tbreak\n\t}\n}\nreturn t"));
    Assert.That(Returned(Op(IrCollectionOp.ListIndexOfStrict, IrType.I32, R(List), Bin(IrBinaryOp.Add, R(Value), I(1))), "go1.20", List, Value),
      Is.EqualTo("t := v + 1\nt2 := int32(-1)\nfor i, x := range *l {\n\tif x == t {\n\t\tt2 = int32(i)\n\t\tbreak\n\t}\n}\nreturn t2"));
  });

  [Test]
  public void ASearchOfDoubles_FindsANaNWhereTheEqualityDoes() {
    var (list, value) = (L("l", Doubles), L("v", IrType.F64));
    Assert.Multiple(() => {
      Assert.That(Returned(Op(IrCollectionOp.ListIndexOfStrict, IrType.I32, R(list), R(value)), null, list, value), Is.EqualTo("return int32(slices.Index(*l, v))"));
      foreach (var op in new[] { IrCollectionOp.ListContains, IrCollectionOp.ListIncludesSameValueZero })
        Assert.That(Returned(Op(op, IrType.Bool, R(list), R(value)), null, list, value), Does.Contain("if x == v || x != x && v != v {"));

      Assert.That(Returned(Op(IrCollectionOp.ListIndexOfEquals, IrType.I32, R(list), R(value)), null, list, value), Does.Contain("if x == v || x != x && v != v {"));
    });
  }

  /// <summary>Two functions beside <c>f</c>: <c>grow</c> appends to its list and gives 1, <c>first</c> only reads it.</summary>
  private static IrModule WithCallees(params IrStmt[] body) => new("M", [
    Function("f", IrType.Void, [List, Index], body),
    Function("grow", IrType.I32, [List], Do(IrCollectionOp.ListAdd, R(List), I(1)), new IrReturn(I(1))) with { IsPublic = false },
    Function("first", IrType.I32, [List], new IrReturn(Op(IrCollectionOp.ListGet, IrType.I32, R(List), I(0)))) with { IsPublic = false },
    Function("deep", IrType.I32, [List], new IrReturn(new IrCall("grow", IrType.I32, [R(List)]))) with { IsPublic = false }
  ]);

  private static IrCall Call(string name) => new(name, IrType.I32, [R(List)]);

  [Test]
  public void AValueThatMayChangeTheLength_IsTakenFirst() => Assert.Multiple(() => {
    Assert.That(BodyOf(WithCallees(Do(IrCollectionOp.ListAdd, R(List), Call("grow")))), Is.EqualTo("t := grow(l)\n*l = append(*l, t)"));
    Assert.That(BodyOf(WithCallees(Do(IrCollectionOp.ListSet, R(List), I(0), Call("deep")))), Is.EqualTo("t := deep(l)\n(*l)[0] = t"), "through a call of the callee");
    Assert.That(BodyOf(WithCallees(Do(IrCollectionOp.ListSet, R(List), Call("grow"), I(5)))), Is.EqualTo("t := grow(l)\n(*l)[t] = 5"), "the index");
    Assert.That(BodyOf(WithCallees(Do(IrCollectionOp.ListAdd, R(List), Call("first")))), Is.EqualTo("*l = append(*l, first(*l))"), "a callee that only reads");
    Assert.That(BodyOf(WithCallees(new IrExprStmt(Bin(IrBinaryOp.Add, Op(IrCollectionOp.ListGet, IrType.I32, R(List), I(0)), Call("grow"))))), Is.EqualTo("t := (*l)[0]\n_ = t + grow(l)"), "a read before a call");
  });

  private static string Loop(EnumerationMode mode, string? profile, params IrStmt[] body) {
    var (sum, element) = (L("sum", IrType.I32), L("x", IrType.I32));
    var module = WithCallees([new IrDeclare(sum, I(0)), new IrForEachCollection(R(List), mode, element, null, Block([new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), R(element))), .. body])), Do(IrCollectionOp.ListAdd, R(List), R(sum))]);
    return BodyOf(module with { Functions = [module.Functions[0] with { Locals = [.. module.Functions[0].Locals, element] }, .. module.Functions.Skip(1)] }, profile);
  }

  private const string Ranged = "for _, x := range *l {";

  private const string ByIndex = "for t := 0; t < len(*l); t++ {\n\tx := (*l)[t]\n";

  [Test]
  public void ALoop_RangesWhereItsBodyKeepsTheLength() => Assert.Multiple(() => {
    Assert.That(Loop(EnumerationMode.Live, null), Does.Contain(Ranged));
    Assert.That(Loop(EnumerationMode.Checked, null), Does.Contain(Ranged));
    Assert.That(Loop(EnumerationMode.Live, null, new IrExprStmt(Call("first"))), Does.Contain(Ranged), "a callee that only reads");
    Assert.That(Loop(EnumerationMode.Live, null, Do(IrCollectionOp.ListSet, R(List), I(0), I(1))), Does.Contain(Ranged), "an element written keeps the length");
    Assert.That(Loop(EnumerationMode.Live, null, Do(IrCollectionOp.ListAdd, R(List), I(1))), Does.Contain(ByIndex));
    Assert.That(Loop(EnumerationMode.Live, null, new IrExprStmt(Call("deep"))), Does.Contain(ByIndex), "through a call");
    Assert.That(Loop(EnumerationMode.Live, null, Do(IrCollectionOp.ListAdd, Op(IrCollectionOp.ListNew, Doubles), F64(1))), Does.Contain(Ranged), "a list of another type");
  });

  /// <summary>A throw makes an object of a library class, whose constructor is no function of the module and changes no list (#3025).</summary>
  [Test]
  public void ALoopThatThrows_Ranges() {
    var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst("negative")]));
    Assert.That(Loop(EnumerationMode.Live, null, new IrIf(Bin(IrBinaryOp.Equal, R(Index), I(0)), Block(thrown), null)), Does.Contain(Ranged).And.Contain("panic(\"negative\")"));
  }

  [Test]
  public void AListExpressionWalkedByIndex_IsEvaluatedOnce() {
    var (made, element) = (L("made", Ints), L("x", IrType.I32));
    IrModule Module(IrExpr walked, params IrStmt[] body) => new("M", [
      new IrFunction("f", true, IrType.Void, [List], [element, made], Block(new IrDeclare(made, R(List)),
        new IrForEachCollection(walked, EnumerationMode.Live, element, null, Block([Do(IrCollectionOp.ListAdd, R(List), R(element)), .. body])),
        Do(IrCollectionOp.ListClear, R(made)))),
      Function("give", Ints, [], new IrReturn(Op(IrCollectionOp.ListNew, Ints))) with { IsPublic = false },
      Function("same", Ints, [List], new IrReturn(R(List))) with { IsPublic = false }
    ]);
    Assert.Multiple(() => {
      Assert.That(BodyOf(Module(new IrCall("same", Ints, [R(List)]))), Does.Contain("t := same(l)\nfor t2 := 0; t2 < len(*t); t2++ {"));
      Assert.That(BodyOf(Module(new IrCall("give", Ints, []))), Does.Contain("for _, x := range give() {"), "a list nothing but the loop holds (#4899)");
      Assert.That(BodyOf(Module(R(made), new IrAssign(made, R(List)))), Does.Contain("t := made\nfor t2 := 0; t2 < len(*t); t2++ {"), "a variable the body gives another list");
      Assert.That(BodyOf(Module(R(made), Do(IrCollectionOp.ListAdd, R(List), I(0)))), Does.Contain("for t := 0; t < len(*made); t++ {"));
    });
  }

  [Test]
  public void ALoopThatReadsNoElement_NamesNone() {
    var element = L("x", IrType.I32);
    IrModule Module(params IrStmt[] body) => new("M", [new IrFunction("f", true, IrType.Void, [List], [element], Block(new IrForEachCollection(R(List), EnumerationMode.Live, element, null, Block(body))))]);
    Assert.Multiple(() => {
      Assert.That(BodyOf(Module(new IrWriteLine(new IrStrConst("a")))), Does.StartWith("for range *l {"));
      Assert.That(BodyOf(Module(Do(IrCollectionOp.ListClear, R(List)))), Is.EqualTo("for t := 0; t < len(*l); t++ {\n\t*l = (*l)[:0]\n}"));
    });
  }

  [TestCase("go1.21", "x := (*l)[t]")]
  [TestCase("go1.22", "for _, x := range *l {")]
  public void AnElementAClosureKeeps_IsAVariableOfItsPass(string profile, string expected) {
    var (element, function) = (L("x", IrType.I32), IrType.Function(IrType.I32));
    var keep = L("g", function);
    var loop = new IrForEachCollection(R(List), EnumerationMode.Live, element, null, Block(
      new IrAssign(keep, new IrLambda(function, [element], [], [], Block(new IrReturn(R(element)))))));
    var module = new IrModule("M", [new IrFunction("f", true, IrType.I32, [List], [element, keep], Block(new IrDeclare(keep, new IrNull(function)), loop, new IrReturn(new IrInvoke(IrType.I32, R(keep), []))))]);
    Assert.That(BodyOf(module, profile), Does.Contain(expected));
  }

  [Test]
  public void WhatGoHasNoFormOf_IsRefused() {
    var (element, box) = (L("x", IrType.I32), new IrStructType("P"));
    box.Define([new IrField("X", IrType.I32, false)]);
    IReadOnlyList<string> Checked(params IrStmt[] body) {
      var module = WithCallees(new IrForEachCollection(R(List), EnumerationMode.Checked, element, null, Block(body)));
      return Problems(module with { Functions = [module.Functions[0] with { Locals = [element] }, .. module.Functions.Skip(1)] });
    }

    var none = new IrStructType("None");
    none.Define([]);
    IReadOnlyList<string> Search(IrType type, params IrTypeDeclaration[] types) {
      var (list, value) = (L("l", IrType.List(type)), L("v", type));
      return Problems(new IrModule("M", [Function("f", IrType.Bool, [list, value], new IrReturn(Op(IrCollectionOp.ListContains, IrType.Bool, R(list), R(value))))]) { Types = types });
    }

    Assert.Multiple(() => {
      Assert.That(Checked(Do(IrCollectionOp.ListAdd, R(List), I(1))), Has.One.Contains("PLY2160"));
      Assert.That(Checked(Do(IrCollectionOp.ListSet, R(List), I(0), I(1))), Has.One.Contains("PLY2160"), ".NET counts a written element as a change");
      Assert.That(Checked(new IrExprStmt(Call("deep"))), Has.One.Contains("PLY2160"));
      Assert.That(Checked(new IrExprStmt(Call("first"))), Is.Empty);
      Assert.That(Search(IrType.BigInt), Has.One.Contains("PLY2151"));
      Assert.That(Search(IrType.Array(IrType.Struct(none)), none), Has.One.Contains("PLY2151"), "arrays of what has no size have no address");
      Assert.That(Search(IrType.Array(IrType.Struct(box)), box), Is.Empty);
    });
  }

  [Test]
  public void ASearchOfObjects_IsByIdentity_AndOfRecordsByEqualsOfTheirFields() {
    IrModule Module(bool isRecord, IrCollectionOp op) {
      var type = new IrClassType("Box") { IsRecord = isRecord };
      type.Define([new IrField("Value", IrType.I32, false)]);
      type.DefineMembers([], [], [], []);
      var (list, value) = (L("l", IrType.List(IrType.Object(type))), L("v", IrType.Object(type)));
      return new IrModule("M", [Function("f", IrType.Bool, [list, value], new IrReturn(Op(op, IrType.Bool, R(list), R(value))))]) { Types = [type] };
    }

    Assert.Multiple(() => {
      Assert.That(BodyOf(Module(false, IrCollectionOp.ListContains)), Is.EqualTo("return slices.Contains(*l, v)"));
      Assert.That(BodyOf(Module(true, IrCollectionOp.ListIncludesSameValueZero)), Is.EqualTo("return slices.Contains(*l, v)"));
      Assert.That(BodyOf(Module(true, IrCollectionOp.ListContains)), Is.EqualTo("t := false\nfor _, x := range *l {\n\tif plyEqualBox(x, v) {\n\t\tt = true\n\t\tbreak\n\t}\n}\nreturn t"));
    });
  }

  [Test]
  public void AFunctionValueCalledInALoop_MayChangeEveryList() {
    var (element, called) = (L("x", IrType.I32), L("g", IrType.Function(IrType.Void)));
    var module = new IrModule("M", [new IrFunction("f", true, IrType.Void, [List, called], [element], Block(
      new IrForEachCollection(R(List), EnumerationMode.Live, element, null, Block(new IrExprStmt(new IrInvoke(IrType.Void, R(called), []))))))]);
    Assert.That(BodyOf(module), Does.StartWith("for t2 := 0; t2 < len(*l); t2++ {"));
  }

}
