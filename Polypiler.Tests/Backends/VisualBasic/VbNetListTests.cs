using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Lists as <c>List(Of T)</c> (#3220) and optional values as <c>T?</c> (#3221) in Visual Basic .NET: the
/// generated file, compiled by Roslyn with the options of its project, computes what the IR interpreter
/// computes, and each row of the lowering tables of <c>docs/architecture/VISUALBASIC-BACKEND.md</c> has its form.
/// </summary>
[TestFixture]
public sealed class VbNetListTests {

  private static readonly IrType Ints = IrType.List(IrType.I32);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrConst I(long value) => new(IrType.I32, value);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  private static IrModule Imported(string source) => PrototypeFixture.Import("S.cs", "using System; using System.Collections.Generic; " + source);

  private static IrModule Snippet(string methods) => Imported("public struct P { public int X; public double Y; public P(int x, double y) { this.X = x; this.Y = y; } } public class C { public int V; public C(int v) { this.V = v; } } "
    + "public record T(int A, double B); public static class S { " + methods + " }");

  private static IrModule Module(IrType result, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] statements)
    => new("M", [new IrFunction("F", true, result, [.. parameters], [.. locals], new IrBlock(statements))]);

  /// <summary>The file of a module exactly as given, without the passes that would rewrite the form under test.</summary>
  private static string Written(IrModule module, string profile = "vbnet/vb16.9") {
    var parsed = VisualBasicProfile.Parse(profile);
    Assert.That(VisualBasicEmitter.Check(module, parsed), Is.Empty);
    return VisualBasicEmitter.Emit(module, parsed)[0].Content;
  }

  private static void Compare(IrModule module, IEnumerable<PrototypeCall> calls, bool removeIntegerChecks = true) {
    var translation = VbNetFixtures.Translate(module, VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks });
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    var assembly = VbNetFixtures.Load(translation.Source!, null, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var call in calls)
        Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call}\n{translation.Source}");
    });
  }

  /// <summary>Lists, test design 1 and 6: every operation, the searches by each equality, both loops.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void TheListModule_ComputesWhatTheInterpreterComputes(bool removeIntegerChecks) => Compare(CollectionModules.Lists(), CollectionModules.ListCalls(), removeIntegerChecks);

  /// <summary>Lists, test design 1: the forms as built, before a pass rewrites them.</summary>
  [Test]
  public void TheListModule_AsBuilt_ComputesWhatTheInterpreterComputes() {
    var module = CollectionModules.Lists();
    var assembly = VbNetFixtures.Load(Written(module));
    Assert.Multiple(() => {
      foreach (var call in CollectionModules.ListCalls())
        Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), call.Method);
    });
  }

  /// <summary>Lists, test design 2, 3, 5 and 6: elements of every kind, the indices around the bounds, empty lists, lists changed in a loop, <c>null</c>.</summary>
  [TestCase("static int F(int i) { var l = new List<int> { 1, 2, 4 }; return l[i]; }", TestName = "Visual Basic list: an index")]
  [TestCase("static int F(int i) { var l = new List<int> { 1, 2, 4 }; l[i] = 7; return l[0] * 100 + l[1] * 10 + l[2]; }", TestName = "Visual Basic list: an element written")]
  [TestCase("static int F(int i) { var l = new List<int> { 1, 2 }; l.Insert(i, 5); var s = 0; foreach (var x in l) s = s * 10 + x; return s; }", TestName = "Visual Basic list: inserted at an index")]
  [TestCase("static int F(int i) { var l = new List<int> { 1, 2 }; l.RemoveAt(i); return l.Count * 10 + l[0]; }", TestName = "Visual Basic list: removed at an index")]
  [TestCase("static int F(int i) { var l = new List<int>(); foreach (var x in l) i += x; return i + l.Count + l.ToArray().Length; }", TestName = "Visual Basic list: empty")]
  [TestCase("static int F(int i) { var l = new List<List<int>>(); l.Add(new List<int>()); l[0].Add(i); l[0].Add(2); return l[0].Count * 10 + l[0][0]; }", TestName = "Visual Basic list: of lists")]
  [TestCase("static int F(int i) { var l = new List<int[]>(); l.Add(new int[] { i, 3 }); l[0][1] += 4; return l[0][0] * 10 + l[0][1]; }", TestName = "Visual Basic list: of arrays")]
  [TestCase("static int F(int i) { var l = new List<string> { \"a\", \"b\" }; l.Add(\"c\" + i); return l.IndexOf(\"b\") * 10 + (l.Contains(\"B\") ? 1 : 0) + l[2].Length; }", TestName = "Visual Basic list: of strings")]
  [TestCase("static int F(int i) { var l = new List<P> { new P(1, 0.5), new P(2, 1.5) }; var p = l[1]; p.X = 9; return l.IndexOf(new P(i, 1.5)) * 10 + (l.Contains(p) ? 1 : 0) + l[1].X; }", TestName = "Visual Basic list: of structs")]
  [TestCase("static int F(int i) { var c = new C(i); var l = new List<C> { new C(i), c }; l[0].V += 5; return l.IndexOf(c) * 100 + l[0].V + (l.Contains(new C(i)) ? 1000 : 0); }", TestName = "Visual Basic list: of objects")]
  [TestCase("static int F(int i) { var l = new List<T> { new T(1, 0.5), new T(2, 1.5) }; return l.IndexOf(new T(i, 1.5)) * 10 + (l.Contains(new T(1, 0.5)) ? 1 : 0); }", TestName = "Visual Basic list: of records")]
  [TestCase("static int F(int i) { var l = new List<double> { double.NaN, -0.0, 2 }; return l.IndexOf(double.NaN) * 100 + l.IndexOf(0.0) * 10 + (l.Contains(i) ? 1 : 0); }", TestName = "Visual Basic list: of floating-point numbers")]
  [TestCase("static int F(int i) { var l = new List<int> { 1, 2, 3 }; var s = 0; foreach (var x in l) { if (x == i) l.Add(9); s += x; } return s; }", TestName = "Visual Basic list: changed in its loop")]
  [TestCase("static int F(int i) { var s = 0; var l = new List<int> { 1, 2, 3, 4 }; foreach (var x in l) { switch (x) { case 1: continue; case 3: break; default: s += x; break; } if (x > i) break; while (true) { ++s; if (s > 2) break; } } return s; }", TestName = "Visual Basic list: jumps out of its loop")]
  [TestCase("static List<int> G(int i) { var l = new List<int>(); l.Add(i); return l; } static int F(int i) { G(i).Add(3); G(i).Clear(); new List<int>().Add(1); return G(i)[0]; }", TestName = "Visual Basic list: made, passed and given")]
  public void AList_ComputesWhatTheInterpreterComputes(string methods)
    => Compare(Snippet(methods.Replace("static int F", "public static int F", StringComparison.Ordinal)), Enumerable.Range(-1, 6).Select(i => new PrototypeCall("F", [i])));

  /// <summary>Lists, test design 2 and 3: an array of lists, whose bound is no part of the type, and an absent list, whose use throws.</summary>
  [TestCase(0, typeof(NullReferenceException))]
  [TestCase(1, null)]
  public void AnArrayOfLists_HoldsListsAndNothing(int index, Type? thrown) {
    var rows = new IrLocal("rows", IrType.Array(Ints));
    var at = new IrLocal("at", IrType.I32);
    var module = Module(IrType.I32, [at], [rows],
      new IrDeclare(rows, new IrNewArray(rows.Type, I(2))),
      new IrStore(R(rows), I(1), Op(IrCollectionOp.ListOf, Ints, I(8), I(9))),
      Do(IrCollectionOp.ListSet, new IrArrayLoad(R(rows), R(at)), I(1), I(7)),
      new IrReturn(Op(IrCollectionOp.ListGet, IrType.I32, new IrConditional(new IrIsNull(new IrArrayLoad(R(rows), R(at))), new IrNull(Ints), new IrArrayLoad(R(rows), R(at))), I(1))));
    var text = Written(module);
    var function = VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F");
    Assert.That(text, Does.Contain("New System.Collections.Generic.List(Of Integer)(1) {}"));
    if (thrown is null)
      Assert.That(function.Invoke(null, [index]), Is.EqualTo(7), text);
    else
      Assert.That(() => function.Invoke(null, [index]), Throws.InnerException.TypeOf(thrown));
  }

  /// <summary>Lists, test design 7: what a live loop is written as by what its body does.</summary>
  [TestCase("nothing", true)]
  [TestCase("add", false)]
  [TestCase("call", false)]
  [TestCase("assign", true)]
  public void ALiveLoop_IsAForEachWhereItsBodyCannotChangeAList(string body, bool isForEach) {
    var (list, item, sum) = (new IrLocal("list", Ints), new IrLocal("item", IrType.I32), new IrLocal("sum", IrType.I32));
    var added = new IrLocal("added", Ints);
    var change = body switch {
      "add" => [Do(IrCollectionOp.ListAdd, R(list), I(3))],
      "call" => [new IrExprStmt(new IrCall("Append", IrType.Void, [R(list)]))],
      "assign" => new IrStmt[] { new IrAssign(list, Op(IrCollectionOp.ListNew, Ints)) },
      _ => []
    };
    var module = Module(IrType.I32, [], [list, item, sum],
      new IrDeclare(list, Op(IrCollectionOp.ListOf, Ints, I(4), I(5))),
      new IrDeclare(sum, I(0)),
      new IrForEachCollection(R(list), EnumerationMode.Live, item, null, new IrBlock([
        new IrAssign(sum, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, R(sum), I(10)), R(item))),
        new IrIf(new IrBinary(IrBinaryOp.Less, R(sum), I(40)), new IrBlock([.. change, new IrContinue()]), null)])),
      new IrReturn(R(sum)));
    module = module with { Functions = [.. module.Functions, new IrFunction("Append", false, IrType.Void, [added], [], new IrBlock([Do(IrCollectionOp.ListAdd, R(added), I(3))]))] };
    var text = Written(module);
    Assert.That(text, isForEach ? Does.Contain("For Each item As Integer In list\n").And.Contain("Continue For\n") : Does.Contain("Do While index < list.Count\n").And.Contain("Continue Do\n"));
    var call = new PrototypeCall("F", []) { Returns = typeof(int) };
    Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F"), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Lists, test design 7: each kind of operation that reads or computes keeps the <c>For Each</c>; an object made or a method called, which run code of the module, do not.</summary>
  [Test]
  public void ALiveLoop_IsAForEachOverEveryOperationThatOnlyComputes([Values("const", "text", "global", "table", "unary", "convert", "conditional", "step", "bind", "load", "length", "array", "field", "struct",
    "default", "equals", "intrinsic", "null", "isnull", "same", "none", "some", "isnone", "unwrap", "coalesce", "test", "cast", "as", "count", "new", "call")] string kind) {
    var module = Snippet("public static int G() { var p = new P(1, 2); return p.X + new C(3).V; }");
    var (c, p) = (module.Types.OfType<IrClassType>().Single(type => type.Name == "C"), module.Types.OfType<IrStructType>().Single());
    var (reference, structure, optional) = (IrType.Object(c), IrType.Struct(p), IrType.Optional(IrType.I32));
    var (item, x, o, a, h) = (new IrLocal("item", IrType.I32), new IrLocal("x", IrType.I32), new IrLocal("o", reference), new IrLocal("a", IrType.Array(IrType.I32)), new IrLocal("h", optional));
    var global = new IrGlobal("count", IrType.I32, I(1));
    var table = new IrModuleConst("Table", IrType.Array(IrType.I32), [1, 2]);
    IrExpr value = kind switch {
      "const" => I(1),
      "text" => new IrStrConst("t"),
      "global" => new IrGlobalRef(global),
      "table" => new IrArrayLoad(new IrConstRef(table), I(1)),
      "unary" => new IrUnary(IrUnaryOp.Negate, R(x)),
      "convert" => new IrConvert(IrType.I64, R(x), IrConversion.Wrap),
      "conditional" => new IrConditional(new IrConst(IrType.Bool, 1), R(x), I(2)),
      "step" => new IrStep(R(x), true, false, false),
      "bind" => new IrBind(x, I(3)),
      "load" => new IrArrayLoad(R(a), I(0)),
      "length" => new IrArrayLength(R(a)),
      "array" => new IrNewArray(a.Type, I(1)),
      "field" => new IrFieldLoad(R(o), c.Fields[0]),
      "struct" => new IrStructNew(structure, [I(1), new IrConst(IrType.F64, 0)]),
      "default" => new IrStructDefault(structure),
      "equals" => new IrStructEquals(new IrStructDefault(structure), new IrStructDefault(structure)),
      "intrinsic" => new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [R(x), I(2)]),
      "null" => new IrReferenceEquals(R(o), new IrNull(reference)),
      "isnull" => new IrIsNull(R(o)),
      "same" => new IrReferenceEquals(R(o), R(o)),
      "none" => new IrNone(optional),
      "some" => new IrSome(I(1)),
      "isnone" => new IrIsNone(R(h)),
      "unwrap" => new IrUnwrap(R(h)),
      "coalesce" => new IrCoalesce(R(h), I(1)),
      "test" => new IrTypeTest(R(o), reference),
      "cast" => new IrCast(reference, R(o)),
      "as" => new IrAsCast(reference, R(o)),
      "count" => Op(IrCollectionOp.ListCount, IrType.I32, Op(IrCollectionOp.ListNew, Ints)),
      "new" => new IrNew(reference, c.Constructors[0], [I(1)]),
      _ => new IrCall("G", IrType.I32, [])
    };
    module = module with {
      Constants = [table],
      Globals = [global],
      Functions = [.. module.Functions, new IrFunction("F", true, IrType.Void, [o, a, h, x], [item], new IrBlock([
        new IrForEachCollection(Op(IrCollectionOp.ListOf, Ints, I(4)), EnumerationMode.Live, item, null, new IrBlock([new IrExprStmt(value)]))]))]
    };
    var text = Written(module);
    Assert.That(text, kind is "new" or "call" ? Does.Contain("Dim list As ").And.Contain("Do While index < list.Count\n") : Does.Contain("For Each item As Integer In New "));
    Assert.That(VbNetFixtures.Complaints(text, VisualBasicProfile.VbNetLatest), Is.Empty, text);
  }

  /// <summary>A live loop whose body gives the variable another list and changes that goes on over the first one.</summary>
  [Test]
  public void ALiveLoop_GoesOnOverTheListItBeganWith() {
    var (list, item, sum) = (new IrLocal("list", Ints), new IrLocal("item", IrType.I32), new IrLocal("sum", IrType.I32));
    var module = Module(IrType.I32, [], [list, item, sum],
      new IrDeclare(list, Op(IrCollectionOp.ListOf, Ints, I(4), I(5))),
      new IrDeclare(sum, I(0)),
      new IrForEachCollection(R(list), EnumerationMode.Live, item, null, new IrBlock([
        new IrAssign(sum, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, R(sum), I(10)), R(item))),
        new IrAssign(list, Op(IrCollectionOp.ListNew, Ints)),
        Do(IrCollectionOp.ListAdd, R(list), I(9))])),
      new IrReturn(R(sum)));
    var text = Written(module);
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F").Invoke(null, []), Is.EqualTo(45), text);
  }

  /// <summary>Lists, the lowering table: each operation has its form.</summary>
  [TestCase("ByVal l As System.Collections.Generic.List(Of Integer)", TestName = "Visual Basic list form: the type")]
  [TestCase("= New System.Collections.Generic.List(Of Integer)()\n", TestName = "Visual Basic list form: a new list")]
  [TestCase("l.Add(4)\n", TestName = "Visual Basic list form: add")]
  [TestCase("l(0) = l(1)\n", TestName = "Visual Basic list form: get and set")]
  [TestCase("Dim last As Integer? = PlyPopValue(l)\n", TestName = "Visual Basic list form: the last element")]
  [TestCase("        PlyPopValue(l)\n", TestName = "Visual Basic list form: the last element dropped")]
  [TestCase("PlyDiscard(l.Count)\n", TestName = "Visual Basic list form: a count dropped")]
  [TestCase("        l.IndexOf(3)\n", TestName = "Visual Basic list form: a search dropped")]
  [TestCase("Private Function PlyPopValue(Of T As Structure)(ByVal list As System.Collections.Generic.List(Of T)) As T?\n", TestName = "Visual Basic list form: the helper")]
  public void AnOperation_HasItsForm(string form) {
    var (list, made, last) = (new IrLocal("l", Ints), new IrLocal("made", Ints), new IrLocal("last", IrType.Optional(IrType.I32)));
    var pop = Op(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), R(list));
    Assert.That(Written(Module(IrType.Void, [list], [made, last],
      new IrDeclare(made, Op(IrCollectionOp.ListNew, Ints)),
      Do(IrCollectionOp.ListAdd, R(list), I(4)),
      Do(IrCollectionOp.ListSet, R(list), I(0), Op(IrCollectionOp.ListGet, IrType.I32, R(list), I(1))),
      new IrDeclare(last, pop),
      new IrExprStmt(pop),
      new IrExprStmt(Op(IrCollectionOp.ListCount, IrType.I32, R(list))),
      new IrExprStmt(Op(IrCollectionOp.ListIndexOfEquals, IrType.I32, R(list), I(3))))), Does.Contain(form));
  }

  /// <summary>Lists, test design 4: maps, sets and the strict search of optional numbers are refused by name.</summary>
  [TestCase("map", "PLY2656")]
  [TestCase("map", "'MapCount'")]
  [TestCase("set", "'SetCount'")]
  [TestCase("strict", "'ListIndexOfStrict of f64?'")]
  [TestCase("loop", "'ForEachCollection'")]
  public void WhatNoListIs_IsRefused(string kind, string text) {
    var map = IrType.Map(IrType.I32, IrType.I32, MapOrder.SlotReuse);
    var set = IrType.Set(IrType.I32, MapOrder.SlotReuse);
    var doubles = IrType.List(IrType.Optional(IrType.F64));
    var (key, walked) = (new IrLocal("key", IrType.I32), new IrLocal("walked", kind == "strict" ? doubles : set));
    IrStmt statement = kind switch {
      "map" => new IrExprStmt(Op(IrCollectionOp.MapCount, IrType.I32, Op(IrCollectionOp.MapNew, map))),
      "set" => new IrExprStmt(Op(IrCollectionOp.SetCount, IrType.I32, Op(IrCollectionOp.SetNew, set))),
      "strict" => new IrExprStmt(Op(IrCollectionOp.ListIndexOfStrict, IrType.I32, R(walked), new IrNone(doubles.Element!))),
      _ => new IrForEachCollection(R(walked), EnumerationMode.Live, key, null, new IrBlock([]))
    };
    var module = Module(IrType.Void, kind == "map" ? [new IrLocal("m", map)] : [walked], kind == "loop" ? [key] : [], statement);
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest).Select(problem => problem.ToString()), Has.Some.Contains(text));
  }

  /// <summary>Lists and optional values, test design 8 and 7: every language version and framework compiles them.</summary>
  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.NetAll)), Category("Slow")]
  public void EveryProfile_Compiles(VisualBasicProfile profile) {
    ArgumentNullException.ThrowIfNull(profile);
    Assert.Multiple(() => {
      foreach (var module in new[] { CollectionModules.Lists(), Snippet(Optionals) }) {
        var translation = VbNetFixtures.Translate(module, profile);
        Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
        Assert.That(VbNetFixtures.Complaints(translation.Source!, profile), Is.Empty, translation.Source);
      }
    });
  }

  private const string Optionals = "static int? Half(int a) { if (a % 2 != 0) return null; return a / 2; } static bool? Sign(int a) { return a == 0 ? null : a > 0; } "
    + "public static int F(int a) { var h = Half(a); var s = Sign(a); return (h ?? -7) * 10 + (s == null ? 2 : s.Value ? 1 : 0); }";

  /// <summary>Optional values, test design 1 to 4 and 6: each type and position, none in a conditional, a present zero, the value of none.</summary>
  [TestCase(Optionals, TestName = "Visual Basic optional: results")]
  [TestCase("public static int F(int a) { int? x = a > 0 ? a : null; return x ?? -1; }", TestName = "Visual Basic optional: none in a conditional")]
  [TestCase("public static int F(int a) { int? x = a > 0 ? null : a; return x ?? 99; }", TestName = "Visual Basic optional: none in the first branch")]
  [TestCase("public static int F(int a) { int? x = a > 0 ? a : null; return x.Value; }", TestName = "Visual Basic optional: the value of none")]
  [TestCase("public static int F(int a) { long? x = null; if (a > 1) x = 0L; return x == null ? 1 : 2; }", TestName = "Visual Basic optional: a present zero")]
  [TestCase("public static int F(int a) { byte? x = null; x = (byte)a; double? d = a; if (a > 2) d = null; return x.Value + (d == null ? 1000 : (int)d.Value); }", TestName = "Visual Basic optional: a byte and a double")]
  [TestCase("static int G(int? x, bool? b) => x == null ? (b == null ? 1 : 2) : x.Value; public static int F(int a) { return G(null, a > 1 ? false : null) * 100 + G(a, null); }", TestName = "Visual Basic optional: parameters")]
  [TestCase("public static int F(int a) { P? p = null; if (a > 0) p = new P(a, 2); return p == null ? -5 : p.Value.X; }", TestName = "Visual Basic optional: a struct")]
  public void AnOptional_ComputesWhatTheInterpreterComputes(string methods) => Compare(Snippet(methods), Enumerable.Range(-1, 5).Select(a => new PrototypeCall("F", [a])));

  /// <summary>Optional values, test design 5: structures with optional fields compare field by field: none only with none, a NaN with a NaN.</summary>
  [Test]
  public void AStructure_ComparesItsOptionalFields([Values("i32", "f64", "bool")] string kind, [Values(0, 1, 2, 3)] int left, [Values(0, 1, 2, 3)] int right) {
    var held = kind switch { "i32" => IrType.I32, "f64" => IrType.F64, _ => IrType.Bool };
    var type = IrType.Optional(held);
    IrExpr Of(int choice) => (kind, choice) switch {
      (_, 0) => new IrNone(type),
      ("f64", _) => new IrSome(new IrConst(held, IrOperators.Bits(held, choice == 3 ? double.NaN : choice / 2))),
      _ => new IrSome(new IrConst(held, choice / 2))
    };
    var outer = new IrStructType("Outer");
    outer.Define([new IrField("H", type, false)]);
    var record = IrType.Struct(outer);
    var module = Module(IrType.Bool, [], [], new IrReturn(new IrStructEquals(new IrStructNew(record, [Of(left)]), new IrStructNew(record, [Of(right)])))) with { Types = [outer] };
    var call = new PrototypeCall("F", []) { Returns = typeof(bool) };
    var text = Written(module);
    Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F"), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Optional values, test design 1 and 3: a list of them, in which none is found by a search.</summary>
  [TestCase(0, 41)]
  [TestCase(1, 1)]
  public void AListOfOptionals_HoldsNone(int index, int expected) {
    var optional = IrType.Optional(IrType.I32);
    var (list, at) = (new IrLocal("list", IrType.List(optional)), new IrLocal("at", IrType.I32));
    var module = Module(IrType.I32, [at], [list],
      new IrDeclare(list, Op(IrCollectionOp.ListOf, list.Type, new IrSome(I(4)), new IrNone(optional))),
      Do(IrCollectionOp.ListAdd, R(list), new IrNone(optional)),
      new IrReturn(new IrBinary(IrBinaryOp.Add,
        new IrBinary(IrBinaryOp.Multiply, new IrCoalesce(Op(IrCollectionOp.ListGet, optional, R(list), R(at)), I(0)), I(10)),
        Op(IrCollectionOp.ListIndexOfEquals, IrType.I32, R(list), new IrNone(optional)))));
    var text = Written(module);
    Assert.That(text, Does.Contain("New Integer?() {4, Nothing}").And.Contain("list.Add(Nothing)"));
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F").Invoke(null, [index]), Is.EqualTo(expected), text);
  }

  /// <summary>Optional values, the lowering table: none and some by what states their type.</summary>
  [TestCase("Dim x As Integer? = Nothing\n", TestName = "Visual Basic optional form: none declared")]
  [TestCase("x = 4\n", TestName = "Visual Basic optional form: a value assigned")]
  [TestCase("x = If(x Is Nothing, New Integer?(), New Integer?(5))\n", TestName = "Visual Basic optional form: none in a conditional")]
  [TestCase("x = If(x, New Integer?(6))\n", TestName = "Visual Basic optional form: a fallback that may be missing")]
  [TestCase("Return If(x, x.Value)\n", TestName = "Visual Basic optional form: a fallback and the value")]
  public void AnOptional_HasItsForm(string form) {
    var optional = IrType.Optional(IrType.I32);
    var x = new IrLocal("x", optional);
    Assert.That(Written(Module(IrType.I32, [], [x],
      new IrDeclare(x, new IrNone(optional)),
      new IrAssign(x, new IrSome(I(4))),
      new IrAssign(x, new IrConditional(new IrIsNone(R(x)), new IrNone(optional), new IrSome(I(5)))),
      new IrAssign(x, new IrCoalesce(R(x), new IrSome(I(6)))),
      new IrReturn(new IrCoalesce(R(x), new IrUnwrap(R(x)))))), Does.Contain(form));
  }

}
