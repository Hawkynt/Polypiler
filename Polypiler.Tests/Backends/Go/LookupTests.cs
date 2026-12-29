using System;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A test for a key and the reads of its value behind it as one lookup of Go (#3854): <c>value, ok := m[k]</c>, as
/// long as nothing in between may change the map, its place or the key. <c>GoLookupSteps</c> builds and runs them.
/// </summary>
[TestFixture]
public sealed class LookupTests {

  private static readonly IrType Table = IrType.Map(IrType.I32, IrType.I32, MapOrder.SlotReuse);

  private static readonly IrType Members = IrType.Set(IrType.I32, MapOrder.SlotReuse);

  private static readonly IrLocal Map = L("d", Table);

  private static readonly IrLocal Set = L("s", Members);

  private static readonly IrLocal Key = L("k", IrType.I32);

  private static readonly IrLocal Value = L("v", IrType.I32);

  private static readonly IrLocal Result = L("r", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExpr Has(IrLocal? map = null, IrExpr? key = null) => Op(IrCollectionOp.MapContainsKey, IrType.Bool, R(map ?? Map), key ?? R(Key));

  private static IrExpr Get(IrLocal? map = null, IrExpr? key = null) => Op(IrCollectionOp.MapGet, (map ?? Map).Type.Element!, R(map ?? Map), key ?? R(Key));

  private static IrExprStmt Put(IrExpr value) => new(Op(IrCollectionOp.MapPut, IrType.Void, R(Map), R(Key), value));

  private static IrExprStmt Add(IrExpr key) => new(Op(IrCollectionOp.MapAdd, IrType.Void, R(Map), key, I(3)));

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);

  private static IrIf If(IrExpr condition, IrStmt[] then, IrStmt[]? otherwise = null) => new(condition, Block(then), otherwise is null ? null : Block(otherwise));

  private static string Text(IrType result, IrLocal[] parameters, params IrStmt[] statements) => Text(new IrModule("M", [Function("f", result, parameters, statements)]));

  private static string Text(IrModule module) {
    var text = Emit(module);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string Number(params IrStmt[] statements) => Text(IrType.I32, [Map, Key], statements);

  [Test]
  public void ATest_IsTheClauseOfTheIf() => Assert.Multiple(() => {
    Assert.That(Number(If(Has(), [new IrReturn(I(1))]), new IrReturn(I(2))), Is.EqualTo("if _, ok := d[k]; ok {\n\treturn 1\n}\nreturn 2"));
    Assert.That(Number(If(Not(Has()), [new IrReturn(I(1))]), new IrReturn(I(2))), Is.EqualTo("if _, ok := d[k]; !ok {\n\treturn 1\n}\nreturn 2"));
    Assert.That(Number(If(Not(Not(Has())), [new IrReturn(I(1))]), new IrReturn(I(2))), Is.EqualTo("if _, ok := d[k]; ok {\n\treturn 1\n}\nreturn 2"));
    Assert.That(Text(IrType.I32, [Set, Key], If(Op(IrCollectionOp.SetContains, IrType.Bool, R(Set), R(Key)), [new IrReturn(I(1))]), new IrReturn(I(2))), Is.EqualTo("if _, ok := s[k]; ok {\n\treturn 1\n}\nreturn 2"));
    Assert.That(Number(If(Has(), [], [new IrReturn(I(1))]), new IrReturn(I(2))), Is.EqualTo("if _, ok := d[k]; !ok {\n\treturn 1\n}\nreturn 2"), "nothing to do where it is present");
  });

  [Test]
  public void TheReadsBehindIt_AreTheValueFound() => Assert.Multiple(() => {
    Assert.That(Number(If(Has(), [new IrReturn(Bin(IrBinaryOp.Add, Get(), Get()))]), new IrReturn(I(2))), Is.EqualTo("if value, ok := d[k]; ok {\n\treturn value + value\n}\nreturn 2"));
    Assert.That(Number(If(Not(Has()), [new IrReturn(I(2))], [new IrReturn(Get())])), Is.EqualTo("if value, ok := d[k]; !ok {\n\treturn 2\n} else {\n\treturn value\n}"), "the clause ends with the if");
    Assert.That(Number(If(Has(), [new IrDeclare(Value, Get()), new IrReturn(Bin(IrBinaryOp.Multiply, R(Value), Get()))]), new IrReturn(I(2))), Is.EqualTo("if v, ok := d[k]; ok {\n\treturn v * v\n}\nreturn 2"), "a variable made for the value");
    Assert.That(Number(If(Has(key: I(7)), [new IrReturn(Get(key: I(7)))]), new IrReturn(Get(key: I(7)))), Is.EqualTo("if value, ok := d[7]; ok {\n\treturn value\n}\nreturn plyMapGet(d, 7)"), "a constant key");
    Assert.That(Number(If(Has(), [new IrReturn(new IrUnwrap(Op(IrCollectionOp.MapTryGet, IrType.Optional(IrType.I32), R(Map), R(Key))))]), new IrReturn(I(2))), Is.EqualTo("if value, ok := d[k]; ok {\n\treturn value\n}\nreturn 2"), "the read of JavaScript");
    Assert.That(Number(If(Has(), [If(Bin(IrBinaryOp.Greater, Get(), I(3)), [Put(Get())], [Block(new IrReturn(Get()))])]), new IrReturn(I(2))), Is.EqualTo("if value, ok := d[k]; ok {\n\tif value > 3 {\n\t\td[k] = value\n\t} else {\n\t\treturn value\n\t}\n}\nreturn 2"), "in branches");
  });

  [Test]
  public void AConvertedKey_IsTheSameKey_WhereItsConversionIs() {
    var small = L("b", IrType.U8);
    IrExpr Of(IrType narrow) => new IrConvert(IrType.I32, narrow == IrType.U8 ? R(small) : new IrConvert(narrow, R(small)));
    string Counted(IrExpr read, params IrStmt[] before) => Text(IrType.I32, [Map, small], If(Has(key: Of(IrType.U8)), [.. before, new IrReturn(Get(key: read))]), new IrReturn(I(2)));
    Assert.Multiple(() => {
      Assert.That(Counted(Of(IrType.U8)), Is.EqualTo("if value, ok := d[int32(b)]; ok {\n\treturn value\n}\nreturn 2"));
      Assert.That(Counted(Of(IrType.I8)), Does.Contain("return plyMapGet(d, int32(int8(b)))"), "another conversion");
      Assert.That(Counted(Of(IrType.U8), new IrAssign(small, new IrConst(IrType.U8, 1))), Does.Contain("return plyMapGet(d, int32(b))"), "the variable converted changes");
    });
  }

  [Test]
  public void AVariableDeclaredForTheValue_IsTheOneOfTheLookup() {
    IrStmt[] Tried(IrStmt[] found, IrStmt[] missed) => [new IrDeclare(Value, null), If(Has(), [new IrAssign(Value, Get()), .. found], [new IrAssign(Value, I(0)), .. missed])];
    Assert.Multiple(() => {
      Assert.That(Number([.. Tried([Put(Bin(IrBinaryOp.Add, R(Value), I(1)))], [Add(R(Key))]), new IrReturn(I(1))]), Is.EqualTo("if v, ok := d[k]; ok {\n\td[k] = v + 1\n} else {\n\td[k] = 3\n}\nreturn 1"));
      Assert.That(Number([.. Tried([], [new IrReturn(I(9))]), new IrReturn(R(Value))]), Is.EqualTo("v, ok := d[k]\nif !ok {\n\treturn 9\n}\nreturn v"), "read behind the if");
      Assert.That(Number([.. Tried([], []), new IrReturn(R(Value))]), Is.EqualTo("v := d[k]\nreturn v"), "zero where the key is missing");
      Assert.That(Number(Tried([new IrReturn(I(1))], [new IrReturn(R(Value))])), Is.EqualTo("if v, ok := d[k]; ok {\n\treturn 1\n} else {\n\treturn v\n}"), "read where the key is missing");
      Assert.That(Number(new IrDeclare(Value, null), If(Not(Has()), [new IrAssign(Value, I(0)), new IrReturn(I(9))], [new IrAssign(Value, Get())]), new IrReturn(R(Value))), Is.EqualTo("v, ok := d[k]\nif !ok {\n\treturn 9\n}\nreturn v"), "negated");
      Assert.That(Number(new IrDeclare(Value, null), If(Has(), [new IrAssign(Value, Get())], [new IrAssign(Value, I(4))]), new IrReturn(R(Value))), Is.EqualTo("v, ok := d[k]\nif !ok {\n\tv = 4\n}\nreturn v"), "another value than zero");
      Assert.That(Number([.. Tried([new IrAssign(Value, I(5)), new IrReturn(Bin(IrBinaryOp.Add, R(Value), Get()))], []), new IrReturn(I(1))]), Is.EqualTo("if v, ok := d[k]; ok {\n\tv = 5\n\treturn v + plyMapGet(d, k)\n}\nreturn 1"), "the variable changes, the map does not");
    });
  }

  [Test]
  public void AVariableThatIsNotTheLookups_IsAssigned() => Assert.Multiple(() => {
    Assert.That(Number(new IrDeclare(Value, I(5)), If(Has(), [new IrAssign(Value, Get())], [new IrAssign(Value, I(0))]), new IrReturn(R(Value))),
      Is.EqualTo("var v int32 = 5\nif value, ok := d[k]; ok {\n\tv = value\n} else {\n\tv = 0\n}\nreturn v"));
    Assert.That(Number(new IrDeclare(Value, null), If(Has(), [new IrAssign(Value, Get(key: I(1)))]), new IrReturn(R(Value))), Is.EqualTo("var v int32\nif _, ok := d[k]; ok {\n\tv = plyMapGet(d, 1)\n}\nreturn v"), "another key");
    Assert.That(Number(new IrDeclare(Value, null), If(Has(), [new IrAssign(Value, Get())]), new IrReturn(I(1))), Is.EqualTo("if _, ok := d[k]; ok {\n}\nreturn 1"), "nothing reads the variable");
  });

  /// <summary>Go gives <c>nil</c> for a missing integer of any size, and a zero is a pointer to one.</summary>
  [Test]
  public void ABigInteger_HasAZeroOfItsOwn() {
    var map = L("d", IrType.Map(IrType.I32, IrType.BigInt, MapOrder.SlotReuse));
    var value = L("v", IrType.BigInt);
    var text = Text(IrType.BigInt, [map, Key], new IrDeclare(value, null), If(Has(map), [new IrAssign(value, Get(map))]), new IrReturn(R(value)));
    Assert.That(text, Does.Contain("if value, ok := d[k]; ok {\n\tv = value\n}"));
    Assert.That(Text(IrType.BigInt, [map, Key], new IrReturn(new IrConditional(Has(map), Get(map), new IrBigConst(0)))), Does.StartWith("if value, ok := d[k]; ok {\n\treturn value\n}\n"));
  }

  [Test]
  public void AChoice_LooksUpOnce() {
    IrConditional Choice(IrExpr otherwise) => new(Has(), Bin(IrBinaryOp.Multiply, Get(), I(3)), otherwise);
    Assert.Multiple(() => {
      Assert.That(Number(new IrReturn(Choice(I(4)))), Is.EqualTo("if value, ok := d[k]; ok {\n\treturn value * 3\n}\nreturn 4"));
      Assert.That(Number(new IrDeclare(Result, Choice(I(4))), new IrReturn(R(Result))), Is.EqualTo("var r int32\nif value, ok := d[k]; ok {\n\tr = value * 3\n} else {\n\tr = 4\n}\nreturn r"));
      Assert.That(Number(new IrReturn(Bin(IrBinaryOp.Add, Choice(I(4)), I(1)))), Is.EqualTo("var t int32 = 4\nif value, ok := d[k]; ok {\n\tt = value * 3\n}\nreturn t + 1"), "inside an expression");
      Assert.That(Number(new IrReturn(Bin(IrBinaryOp.Add, new IrConditional(Not(Has()), R(Key), Get()), I(1)))), Is.EqualTo("var t int32\nif value, ok := d[k]; !ok {\n\tt = k\n} else {\n\tt = value\n}\nreturn t + 1"), "negated");
      Assert.That(Number(new IrReturn(new IrConditional(Has(), I(1), I(2)))), Is.EqualTo("if _, ok := d[k]; ok {\n\treturn 1\n}\nreturn 2"), "no read");
    });
  }

  [Test]
  public void ZeroForAMissingKey_IsGosOwnValue() => Assert.Multiple(() => {
    Assert.That(Number(new IrReturn(new IrConditional(Has(), Get(), I(0)))), Is.EqualTo("return d[k]"));
    Assert.That(Number(new IrReturn(new IrConditional(Not(Has()), I(0), Get()))), Is.EqualTo("return d[k]"));
    Assert.That(Number(new IrDeclare(Result, new IrConditional(Has(), Get(), I(0))), new IrReturn(R(Result))), Is.EqualTo("r := d[k]\nreturn r"));
    Assert.That(Number(new IrDeclare(Result, I(1)), new IrAssign(Result, new IrConditional(Has(), Get(), I(0))), new IrReturn(R(Result))), Does.EndWith("r = d[k]\nreturn r"));
    Assert.That(Number(new IrReturn(new IrConditional(Has(), Get(key: I(1)), I(0)))), Is.EqualTo("if _, ok := d[k]; ok {\n\treturn plyMapGet(d, 1)\n}\nreturn 0"), "another key");
  });

  [Test]
  public void AReadBehindAChange_LooksAgain() {
    var wipe = new IrFunction("wipe", false, IrType.Void, [Map], [], Block(new IrExprStmt(Op(IrCollectionOp.MapClear, IrType.Void, R(Map)))));
    var fresh = new IrAssign(Map, Op(IrCollectionOp.MapNew, Table));
    string Behind(params IrStmt[] change) => Text(new IrModule("M", [Function("f", IrType.I32, [Map, Key], If(Has(), [.. change, new IrReturn(Get())]), new IrReturn(I(2))), wipe]));
    Assert.Multiple(() => {
      Assert.That(Behind(Put(I(1))), Does.StartWith("if _, ok := d[k]; ok {\n").And.Contain("return plyMapGet(d, k)"), "put");
      Assert.That(Behind(new IrExprStmt(Op(IrCollectionOp.MapRemove, IrType.Bool, R(Map), R(Key)))), Does.Contain("return plyMapGet(d, k)"), "removed");
      Assert.That(Behind(new IrExprStmt(new IrCall("wipe", IrType.Void, [R(Map)]))), Does.Contain("return plyMapGet(d, k)"), "a call");
      Assert.That(Behind(fresh), Does.Contain("return plyMapGet(d, k)"), "another map");
      Assert.That(Behind(new IrAssign(Key, Get())), Does.StartWith("if value, ok := d[k]; ok {\n\tk = value\n").And.Contain("return plyMapGet(d, k)"), "another key, made of the value");
      Assert.That(Behind(new IrExprStmt(new IrStep(R(Key), true, true, false))), Does.Contain("return plyMapGet(d, k)"), "a step of the key");
      Assert.That(Behind(new IrWhile(Bin(IrBinaryOp.Less, Get(), I(9)), Block(Put(Bin(IrBinaryOp.Add, Get(), I(1)))))), Does.Contain("for plyMapGet(d, k) < 9 {"), "a loop");
      Assert.That(Behind(new IrWriteLine(new IrStrConst("x"))), Does.Contain("return value"), "nothing that changes it");
    });
  }

  [Test]
  public void AKeyKnownToBeAbsent_IsPut() => Assert.Multiple(() => {
    Assert.That(Number(If(Not(Has()), [Add(R(Key))]), new IrReturn(I(1))), Is.EqualTo("if _, ok := d[k]; !ok {\n\td[k] = 3\n}\nreturn 1"));
    Assert.That(Number(If(Not(Has()), [Add(I(4)), Add(R(Key))]), new IrReturn(I(1))), Is.EqualTo("if _, ok := d[k]; !ok {\n\tplyMapAdd(d, 4, 3)\n\tplyMapAdd(d, k, 3)\n}\nreturn 1"), "another key first, which may be the same");
    Assert.That(Number(If(Has(), [Add(R(Key))]), new IrReturn(I(1))), Does.Contain("plyMapAdd(d, k, 3)"), "present");
  });

  [Test]
  public void AnElementASetTakes_IsAddedWhereItIsMissing() {
    var added = Op(IrCollectionOp.SetAdd, IrType.Bool, R(Set), R(Key));
    string Of(params IrStmt[] statements) => Text(IrType.I32, [Set, Key], statements);
    Assert.Multiple(() => {
      Assert.That(Of(If(added, [new IrReturn(I(1))]), new IrReturn(I(2))), Is.EqualTo("if _, ok := s[k]; !ok {\n\ts[k] = struct{}{}\n\treturn 1\n}\nreturn 2"));
      Assert.That(Of(If(Not(added), [new IrReturn(I(1))]), new IrReturn(I(2))), Is.EqualTo("if _, ok := s[k]; ok {\n\treturn 1\n}\ns[k] = struct{}{}\nreturn 2"));
      Assert.That(Of(If(Op(IrCollectionOp.SetAdd, IrType.Bool, R(Set), Bin(IrBinaryOp.Add, R(Key), I(1))), [new IrReturn(I(1))]), new IrReturn(I(2))), Does.StartWith("t := k + 1\nif _, ok := s[t]; !ok {\n\ts[t] = struct{}{}\n"), "the element is computed once");
    });
  }

  [Test]
  public void AnElseIf_StaysOne_WhereItsKeyNeedsNoStatement() {
    var inner = L("x", IrType.I32);
    string Of(IrExpr second) => Number(If(Bin(IrBinaryOp.Equal, R(Key), I(0)), [Put(I(1))], [If(second, [Put(I(2))], [Put(I(3))])]), new IrReturn(I(1)));
    Assert.Multiple(() => {
      Assert.That(Of(Has()), Is.EqualTo("if k == 0 {\n\td[k] = 1\n} else if _, ok := d[k]; ok {\n\td[k] = 2\n} else {\n\td[k] = 3\n}\nreturn 1"));
      Assert.That(Of(Has(key: new IrConditional(Bin(IrBinaryOp.Less, R(Key), I(0)), I(1), R(Key)))), Does.Contain("} else {\n\tvar t"));
      Assert.That(Number(If(Has(), [Put(I(2))], [If(Has(key: I(1)), [new IrDeclare(inner, Get(key: I(1))), Put(R(inner))])]), new IrReturn(I(1))), Does.Contain("} else if x, ok := d[1]; ok {\n\td[k] = x\n}"), "behind a lookup");
    });
  }

  /// <summary>The source may have a variable of the name, and one a closure writes may change at any call.</summary>
  [Test]
  public void Names_AreFree_AndSharedVariables_AreReadAgain() {
    var ok = L("ok", IrType.I32);
    Assert.That(Text(IrType.I32, [Map, ok], If(Has(key: R(ok)), [new IrReturn(R(ok))]), new IrReturn(I(1))), Does.StartWith("if _, ok2 := d[ok]; ok2 {\n\treturn ok\n}"));
    var writes = new IrLambda(IrType.Function(IrType.Void), [Key], [], [], Block(new IrAssign(Key, I(1))));
    var action = L("g", writes.Type);
    Assert.That(Number(new IrDeclare(action, writes), If(Has(), [new IrExprStmt(new IrInvoke(IrType.Void, R(action), [])), new IrReturn(Get())]), new IrReturn(I(1))), Does.Contain("return plyMapGet(d, k)"));
  }

  [Test]
  public void AMapThatKeepsItsOrder_HasItsMethods() {
    var walked = new IrForEachCollection(R(Map), EnumerationMode.Live, Value, null, Block());
    Assert.That(Number(walked, If(Has(), [new IrReturn(Get())]), new IrReturn(I(1))), Does.Contain("if d.has(k) {\n\treturn d.get(k)\n}"));
  }

  [Test]
  public void AMapInAField_IsLookedUpOnce_UnlessTheFieldChanges() {
    var box = new IrClassType("Box");
    var field = new IrField("Map", Table, false);
    box.Define([field]);
    box.DefineMembers([], [], [], []);
    var holder = L("b", IrType.Object(box));
    IrExpr Place() => new IrFieldLoad(R(holder), field);
    IrExpr Held(IrCollectionOp op, IrType type) => Op(op, type, Place(), R(Key));
    string Of(params IrStmt[] before) => Text(new IrModule("M", [Function("f", IrType.I32, [holder, Key], If(Held(IrCollectionOp.MapContainsKey, IrType.Bool), [.. before, new IrReturn(Held(IrCollectionOp.MapGet, IrType.I32))]), new IrReturn(I(1)))]) { Types = [box] });
    Assert.Multiple(() => {
      Assert.That(Of(), Is.EqualTo("if value, ok := b.Map[k]; ok {\n\treturn value\n}\nreturn 1"));
      Assert.That(Of(new IrFieldStore(R(holder), field, Op(IrCollectionOp.MapNew, Table))), Does.Contain("return plyMapGet(b.Map, k)"));
    });
  }

}
