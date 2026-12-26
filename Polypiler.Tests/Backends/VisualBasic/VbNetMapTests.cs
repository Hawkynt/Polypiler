using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Maps and sets as <c>Dictionary</c> and <c>HashSet</c> (#3343) in Visual Basic .NET: the generated file,
/// compiled by Roslyn with the options of its project, computes what the IR interpreter computes, and a
/// loop the framework would walk in another order, or not at all, is refused by name.
/// </summary>
[TestFixture]
public sealed class VbNetMapTests {

  private static readonly IrType Slots = IrType.Map(IrType.I32, IrType.I32, MapOrder.SlotReuse);

  private static readonly IrType Inserted = IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion);

  private static readonly IrType Members = IrType.Set(IrType.I32, MapOrder.Insertion);

  /// <summary>The functions of <see cref="CollectionModules.Maps"/> that need slots of the backend's own.</summary>
  private static readonly string[] NeedSlots = ["InsertionRemoved", "InsertionLive", "InsertionSet", "SlotsLive"];

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrConst I(long value) => new(IrType.I32, value);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  private static IrModule Snippet(string methods) => PrototypeFixture.Import("S.cs",
    "using System; using System.Collections.Generic; public struct P { public int X; public P(int x) { this.X = x; } } public class C { public int V; public C(int v) { this.V = v; } } "
    + "public class H { public Dictionary<int, int> M = new Dictionary<int, int>(); public HashSet<int> S = new HashSet<int>(); } public static class S { " + methods + " }");

  private static IrModule Module(IrType result, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] statements)
    => new("M", [new IrFunction("F", true, result, [.. parameters], [.. locals], new IrBlock(statements))]);

  /// <summary>The functions of the shared module that need no slots, with the calls of them.</summary>
  private static (IrModule Module, List<PrototypeCall> Calls) Shared() {
    var maps = CollectionModules.Maps();
    return (maps with { Functions = [.. maps.Functions.Where(function => !NeedSlots.Contains(function.Name))] }, [.. CollectionModules.MapCalls().Where(call => !NeedSlots.Contains(call.Method))]);
  }

  /// <summary>The file of a module exactly as given, without the passes that would rewrite the form under test.</summary>
  private static string Written(IrModule module, string profile = "vbnet/vb16.9") {
    var parsed = VisualBasicProfile.Parse(profile);
    Assert.That(VisualBasicEmitter.Check(module, parsed), Is.Empty);
    return VisualBasicEmitter.Emit(module, parsed)[0].Content;
  }

  private static IEnumerable<string> Refusals(IrModule module, string profile) => VisualBasicEmitter.Check(module, VisualBasicProfile.Parse(profile)).Select(problem => problem.ToString());

  private static void Compare(IrModule module, IEnumerable<PrototypeCall> calls, bool removeIntegerChecks = true) {
    var translation = VbNetFixtures.Translate(module, VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks });
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    var assembly = VbNetFixtures.Load(translation.Source!, null, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var call in calls)
        Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call}\n{translation.Source}");
    });
  }

  /// <summary>Test design 1: every operation, keys of objects, 64 bits and binary32, a value that is a struct, each kind of loop.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void TheMapModule_ComputesWhatTheInterpreterComputes(bool removeIntegerChecks) {
    var (module, calls) = Shared();
    Assert.That(calls, Has.Count.GreaterThan(5));
    Compare(module, calls, removeIntegerChecks);
  }

  /// <summary>Test design 1: the forms as built, before a pass rewrites them, also where the framework lacks <c>TryAdd</c>.</summary>
  [TestCase("vbnet/vb16.9", "InsertionRemoved")]
  [TestCase("vbnet/vb9/net3.5", "SingleKeys")]
  public void TheMapModule_AsBuilt_ComputesWhatTheInterpreterComputes(string profile, string without) {
    var (module, calls) = Shared();
    module = module with { Functions = [.. module.Functions.Where(function => function.Name != without)] };
    var text = Written(module, profile);
    var assembly = VbNetFixtures.Load(text);
    Assert.Multiple(() => {
      foreach (var call in calls.Where(call => call.Method != without))
        Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call.Method}\n{text}");
    });
  }

  /// <summary>Test design 2 to 5: loops, the boundaries, keys and values of every kind, the exceptions.</summary>
  [TestCase("var d = new Dictionary<int, int> { [1] = 5, [2] = 6, [4] = 8 }; var s = 0; foreach (var (k, v) in d) { if (k == i) continue; if (v == 8) break; s = s * 10 + k * v; } return s;", TestName = "Visual Basic map: a loop over entries")]
  [TestCase("var d = new Dictionary<int, int> { [3] = 5, [1] = 6 }; var s = 0; foreach (var k in d.Keys) s = s * 10 + k; foreach (var v in d.Values) s = s * 10 + v; return s;", TestName = "Visual Basic map: loops over keys and values")]
  [TestCase("var d = new Dictionary<int, int>(); foreach (var (k, v) in d) i += k + v; return i * 10 + d.Count + (d.Remove(i) ? 5 : 0);", TestName = "Visual Basic map: empty")]
  [TestCase("var d = new Dictionary<int, int>(); d[i] = 1; d[i] += 2; d.Remove(3); d.Remove(3); var n = d.Count; d.Clear(); d[7] = 9; foreach (var k in d.Keys) n = n * 10 + k; return n;", TestName = "Visual Basic map: put twice, removed twice, cleared")]
  [TestCase("var d = new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3 }; d.Remove(1); d.Remove(3); d[4] = 4; d[5] = 5; d[6] = 6; var s = 0; foreach (var k in d.Keys) s = s * 10 + k; return s;", TestName = "Visual Basic map: the freed slots are taken")]
  [TestCase("var d = new Dictionary<int, int> { [1] = 1, [2] = 2 }; var s = 0; foreach (var k in d.Keys) { if (k == i) d.Remove(k); s = s * 10 + k; } return s * 10 + d.Count;", TestName = "Visual Basic map: removed from in its loop")]
  [TestCase("var d = new Dictionary<int, int> { [1] = 1, [2] = 2 }; var s = 0; foreach (var k in d.Keys) { if (k == i) d[9] = 1; s += k; } return s;", TestName = "Visual Basic map: a key inserted in its loop")]
  [TestCase("var d = new Dictionary<int, int> { [1] = 7 }; return d[i];", TestName = "Visual Basic map: a missing key")]
  [TestCase("var d = new Dictionary<int, int> { [1] = 7 }; d.Add(i, 3); return d.Count;", TestName = "Visual Basic map: a present key added")]
  [TestCase("var d = new Dictionary<int, int> { [1] = 7 }; if (d.TryGetValue(i, out var v)) return v; else return -1;", TestName = "Visual Basic map: a key tried")]
  [TestCase("var d = new Dictionary<byte, sbyte> { [1] = -7 }; d[(byte)i] = 3; return d.Count * 10 + d[1];", TestName = "Visual Basic map: of bytes")]
  [TestCase("var d = new Dictionary<ushort, short> { [1] = -7 }; d[(ushort)i] = 3; return d.Count * 10 + d[1];", TestName = "Visual Basic map: of 16 bits")]
  [TestCase("var d = new Dictionary<ulong, uint> { [1] = 7 }; d[(ulong)i] = uint.MaxValue; return d.Count * 10 + (int)d[1];", TestName = "Visual Basic map: of unsigned numbers")]
  [TestCase("var d = new Dictionary<bool, string> { [true] = \"yes\" }; d[i > 1] = \"no\"; return d.Count * 10 + d[true].Length;", TestName = "Visual Basic map: of truth values")]
  [TestCase("var d = new Dictionary<string, int> { [\"a\"] = 1, [\"A\"] = 2, [\"\u00DF\"] = 3 }; d[\"ss\"] = i; return d.Count * 100 + d[\"a\"] * 10 + (d.ContainsKey(\"\") ? 1 : 0);", TestName = "Visual Basic map: of strings by code unit")]
  [TestCase("var d = new Dictionary<double, int>(); d[0.0] = 1; d[-0.0] = 2; d[double.NaN] = 3; d[double.NaN] = 4; return d.Count * 100 + d[0.0] * 10 + d[double.NaN];", TestName = "Visual Basic map: of floating-point numbers")]
  [TestCase("var a = new C(i); var d = new Dictionary<C, int> { [a] = 1 }; a.V = 9; d[new C(9)] = 2; return d.Count * 10 + d[a];", TestName = "Visual Basic map: of objects by identity")]
  [TestCase("var d = new Dictionary<int, int[]> { [1] = new int[] { 4, i } }; d[1][0] += 2; return d[1][0] * 10 + d[1][1];", TestName = "Visual Basic map: values that are arrays")]
  [TestCase("var d = new Dictionary<int, List<int>> { [1] = new List<int>() }; d[1].Add(i); d[1].Add(8); return d[1].Count * 10 + d[1][0];", TestName = "Visual Basic map: values that are lists")]
  [TestCase("var d = new Dictionary<int, Dictionary<int, int>> { [1] = new Dictionary<int, int>() }; d[1][2] = i; return d[1][2];", TestName = "Visual Basic map: values that are maps")]
  [TestCase("var d = new Dictionary<int, P> { [1] = new P(i) }; var p = d[1]; p.X = 50; return d[1].X * 100 + p.X;", TestName = "Visual Basic map: values that are structs")]
  [TestCase("var h = new H(); h.M[i] = 4; h.S.Add(i); h.S.Add(2); return h.M.Count * 100 + h.S.Count * 10 + h.M[i];", TestName = "Visual Basic map: fields")]
  [TestCase("var s = new HashSet<int> { 3, 1, 3 }; var a = s.Add(i) ? 1 : 0; var n = a; foreach (var x in s) n = n * 10 + x; s.Remove(1); return n * 100 + s.Count * 10 + (s.Contains(1) ? 1 : 0);", TestName = "Visual Basic set: every operation")]
  [TestCase("var s = new HashSet<string>(); s.Add(\"b\"); s.Clear(); s.Add(\"a\"); s.Add(\"a\"); var n = i; foreach (var x in s) n = n * 10 + x.Length; return n;", TestName = "Visual Basic set: cleared and of strings")]
  [TestCase("var f = new List<Func<int>>(); var d = new Dictionary<int, int> { [1] = 2, [3] = 4 }; foreach (var (k, v) in d) f.Add(() => k * 10 + v + i); return f[0]() * 100 + f[1]();", TestName = "Visual Basic map: a captured entry")]
  public void AMap_ComputesWhatTheInterpreterComputes(string body)
    => Compare(Snippet("public static int F(int i) { " + body + " }"), Enumerable.Range(0, 5).Select(i => new PrototypeCall("F", [i])));

  /// <summary>Test design 2: a captured key is one variable per pass also where the language has one for all of them.</summary>
  [TestCase("vbnet/vb10", "For Each item As Integer In held\n")]
  [TestCase("vbnet/vb16.9", "For Each x As Integer In held\n")]
  public void ACapturedElement_IsOneOfItsPass(string profile, string form) {
    var module = Snippet("public static int F() { var f = new List<Func<int>>(); var held = new HashSet<int> { 4, 5 }; foreach (var x in held) f.Add(() => x); return f[0]() * 10 + f[1](); }");
    var text = Written(module, profile);
    Assert.That(text, Does.Contain(form));
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F").Invoke(null, []), Is.EqualTo(45), text);
  }

  private static IrModule Walk(string kind) {
    var set = kind.StartsWith("set", StringComparison.Ordinal);
    var type = set ? Members : kind.StartsWith("slots", StringComparison.Ordinal) ? Slots : Inserted;
    var other = IrType.Map(IrType.I32, IrType.I64, MapOrder.Insertion);
    var (walked, second, key, given) = (new IrLocal("walked", type), new IrLocal("second", other), new IrLocal("key", IrType.I32), new IrLocal("given", type));
    var thing = new IrClassType("Thing");
    thing.Define([]);
    var make = new IrConstructor("Thing..ctor");
    thing.DefineMembers([make], [], [], []);
    var self = new IrLocal("this", IrType.Object(thing));
    var action = new IrLocal("action", IrType.Function(new IrFunctionType([], IrType.Void)));
    IrStmt Call(string function) => new IrExprStmt(new IrCall(function, IrType.Void, [R(walked)]));
    IrStmt body = kind[(kind.IndexOf(' ') + 1)..] switch {
      "put" => Do(IrCollectionOp.MapPut, R(walked), I(5), I(5)),
      "add" => new IrExprStmt(Op(IrCollectionOp.SetAdd, IrType.Bool, R(walked), I(5))),
      "clear" => Do(set ? IrCollectionOp.SetClear : IrCollectionOp.MapClear, R(walked)),
      "calls a change" => Call("Outer"),
      "calls itself" => Call("Again"),
      "calls a reader" => Call("Read"),
      "makes" => new IrExprStmt(new IrNew(self.Type, make, [])),
      "invokes" => new IrExprStmt(new IrInvoke(IrType.Void, R(action), [])),
      "another map" => Do(IrCollectionOp.MapPut, R(second), I(5), new IrConst(IrType.I64, 1)),
      _ => new IrExprStmt(Op(set ? IrCollectionOp.SetContains : IrCollectionOp.MapContainsKey, IrType.Bool, R(walked), R(key)))
    };
    IrFunction Helper(string name, params IrStmt[] statements) => new(name, false, IrType.Void, [given], [], new IrBlock(statements));
    IrExprStmt Inner(string name) => new(new IrCall(name, IrType.Void, [R(given)]));
    var mutation = Do(set ? IrCollectionOp.SetClear : IrCollectionOp.MapClear, R(given));
    List<IrFunction> functions = [
      new("F", true, IrType.Void, [walked, second, action], [key], new IrBlock([new IrForEachCollection(R(walked), EnumerationMode.Live, key, null, new IrBlock([body]))])),
      Helper("Read", new IrExprStmt(Op(set ? IrCollectionOp.SetCount : IrCollectionOp.MapCount, IrType.I32, R(given)))),
      Helper("Again", new IrIf(new IrConst(IrType.Bool, 0), new IrBlock([Inner("Again")]), null)),
      Helper("Outer", Inner("Inner")),
      Helper("Inner", mutation),
      new("Thing..ctor", false, IrType.Void, [self], [], new IrBlock([]))
    ];
    return new IrModule("M", functions) { Types = [thing] };
  }

  /// <summary>Test design 7: a live loop is written where nothing its body runs changes a collection of the type it walks.</summary>
  [TestCase("map reads")]
  [TestCase("set reads")]
  [TestCase("slots reads")]
  [TestCase("map another map")]
  [TestCase("map calls a reader")]
  [TestCase("map calls itself")]
  public void ALiveLoop_IsWrittenWhereItsBodyChangesNothing(string kind) {
    var text = Written(Walk(kind));
    Assert.That(text, Does.Contain("For Each key As Integer In " + (kind.StartsWith("set", StringComparison.Ordinal) ? "walked\n" : "walked.Keys\n")));
    Assert.That(VbNetFixtures.Complaints(text, VisualBasicProfile.VbNetLatest), Is.Empty, text);
  }

  /// <summary>Test design 6 and 7: a live loop that may change what it walks is refused, whichever way it does.</summary>
  [TestCase("map put", "map<i32, i32, insertion>")]
  [TestCase("map clear", "map<i32, i32, insertion>")]
  [TestCase("slots put", "map<i32, i32, slotreuse>")]
  [TestCase("set add", "set<i32, insertion>")]
  [TestCase("map calls a change", "map<i32, i32, insertion>")]
  [TestCase("map makes", "map<i32, i32, insertion>")]
  [TestCase("map invokes", "map<i32, i32, insertion>")]
  public void ALiveLoop_ThatMayChangeWhatItWalks_IsRefused(string kind, string type)
    => Assert.That(Refusals(Walk(kind), "vbnet/vb16.9"), Has.Some.Contains("PLY2657").And.Some.Contains($"'loop over {type} that may change it'"));

  /// <summary>Test design 6: JavaScript's order, which a removal parts from the framework's; without a loop, or of another type, the order shows nowhere.</summary>
  [TestCase("m.delete(1); for (const k of m.keys()) n = n * 10 + k;", false)]
  [TestCase("m.delete(1); n = m.size;", true)]
  [TestCase("const s = new Set(); s.add(1); s.delete(1); for (const k of m.keys()) n = n * 10 + k;", true)]
  public void ARemoval_IsRefusedWhereALoopShowsTheOrder(string statements, bool isWritten) {
    var imported = JavaScriptFrontend.Import("s.mjs", "export function f() { const m = new Map(); m.set(1, 1); m.set(2, 2); let n = 0; " + statements + " return n; }");
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    var translation = VbNetFixtures.Translate(imported.Module!);
    if (isWritten)
      Assert.That(translation.Problems, Is.Empty);
    else
      Assert.That(translation.Problems, Has.Some.Contains("PLY2657").And.Some.Contains("which loses entries"));
  }

  /// <summary>Test design 6: what the frameworks before .NET Core 3.0 lack.</summary>
  [TestCase("var s = new HashSet<int>(); return s.Count;", "vbnet/vb9/net2.0", "'set<i32, slotreuse>'")]
  [TestCase("var s = new HashSet<int>(); return s.Count;", "vbnet/vb9/net3.5", null)]
  [TestCase("var d = new Dictionary<double, int>(); return d.Count;", "vbnet/vb16.9/netstandard2.0", "'map<f64, i32, slotreuse>'")]
  [TestCase("var d = new Dictionary<double, int>(); return d.Count;", "vbnet/vb16.9/netstandard2.1", null)]
  [TestCase("var s = new HashSet<float>(); return s.Count;", "vbnet/vb16.9/net4.8", "'set<f32, slotreuse>'")]
  [TestCase("var d = new Dictionary<int, int>(); foreach (var k in d.Keys) d.Remove(k); return d.Count;", "vbnet/vb16.9/net4.8", "'loop over map<i32, i32, slotreuse> that may change it'")]
  [TestCase("var d = new Dictionary<int, int>(); foreach (var k in d.Keys) d.Remove(k); return d.Count;", "vbnet/vb16.9/netstandard2.1", null)]
  [TestCase("var d = new Dictionary<int, int>(); foreach (var k in d.Keys) d.ContainsKey(k); return d.Count;", "vbnet/vb16.9/net4.8", null)]
  public void AFramework_RefusesWhatItLacks(string body, string profile, string? refused) {
    var problems = Refusals(Snippet("public static int F() { " + body + " }"), profile);
    if (refused is null)
      Assert.That(problems, Is.Empty);
    else
      Assert.That(problems, Has.Some.Contains(refused[1] == 'l' ? "PLY2657" : "PLY2656").And.Some.Contains(refused));
  }

  /// <summary>The lowering table: each operation has its form.</summary>
  [TestCase("ByVal codes As System.Collections.Generic.Dictionary(Of Integer, Integer)", "vbnet/vb16.9", TestName = "Visual Basic map form: the type")]
  [TestCase("= New System.Collections.Generic.Dictionary(Of Integer, Integer)()\n", "vbnet/vb16.9", TestName = "Visual Basic map form: a new map")]
  [TestCase("codes(1) = codes(2)\n", "vbnet/vb16.9", TestName = "Visual Basic map form: get and put")]
  [TestCase("PlyDiscard(codes(3))\n", "vbnet/vb16.9", TestName = "Visual Basic map form: a value dropped")]
  [TestCase("        codes.Remove(4)\n", "vbnet/vb16.9", TestName = "Visual Basic map form: a removal")]
  [TestCase("        codes.TryAdd(5, 6)\n", "vbnet/vb16.9", TestName = "Visual Basic map form: an entry tried")]
  [TestCase("        PlyTryAdd(codes, 5, 6)\n", "vbnet/vb16.9/netstandard2.0", TestName = "Visual Basic map form: an entry tried by a helper")]
  [TestCase("PlyFindValue(Of Integer, Integer)(codes, 7)\n", "vbnet/vb16.9", TestName = "Visual Basic map form: a key tried")]
  [TestCase("For Each entry As System.Collections.Generic.KeyValuePair(Of Integer, Integer) In codes\n", "vbnet/vb16.9", TestName = "Visual Basic map form: a loop over entries")]
  [TestCase("For Each value As Integer In codes.Values\n", "vbnet/vb16.9", TestName = "Visual Basic map form: a loop over values")]
  public void AnOperation_HasItsForm(string form, string profile) {
    var (map, made, key, value, walked) = (new IrLocal("codes", Slots), new IrLocal("made", Slots), new IrLocal("key", IrType.I32), new IrLocal("entryValue", IrType.I32), new IrLocal("value", IrType.I32));
    Assert.That(Written(Module(IrType.Void, [map], [made, key, value, walked],
      new IrDeclare(made, Op(IrCollectionOp.MapNew, Slots)),
      Do(IrCollectionOp.MapPut, R(map), I(1), Op(IrCollectionOp.MapGet, IrType.I32, R(map), I(2))),
      new IrExprStmt(Op(IrCollectionOp.MapGet, IrType.I32, R(map), I(3))),
      new IrExprStmt(Op(IrCollectionOp.MapRemove, IrType.Bool, R(map), I(4))),
      new IrExprStmt(Op(IrCollectionOp.MapTryAdd, IrType.Bool, R(map), I(5), I(6))),
      new IrExprStmt(Op(IrCollectionOp.MapTryGet, IrType.Optional(IrType.I32), R(map), I(7))),
      new IrForEachCollection(R(map), EnumerationMode.Checked, key, value, new IrBlock([])),
      new IrForEachCollection(R(map), EnumerationMode.Checked, null, walked, new IrBlock([]))), profile), Does.Contain(form));
  }

  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>Test design 8: against the reference assemblies of each framework, without a warning.</summary>
  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void EveryProfile_CompilesAll(string name) {
    var (module, _) = Shared();
    var framework = VisualBasicProfile.Parse(name).Framework!;
    bool Has(string function) => framework.Rank >= (function == "SingleKeys" ? VisualBasicFramework.NetStandard21 : function == "LongKeys" ? VisualBasicFramework.Net35 : VisualBasicFramework.Net20).Rank;
    module = module with { Functions = [.. module.Functions.Where(function => Has(function.Name))] };
    foreach (var removed in new[] { true, false }) {
      var profile = VisualBasicProfile.Parse(name) with { RemoveIntegerChecks = removed };
      var translation = VbNetFixtures.Translate(module, profile);
      Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
      Assert.That(VbNetFixtures.Complaints(translation.Source!, profile, ReferenceAssemblies.Of(framework.Name), removed), Is.Empty, translation.Source);
    }
  }

}
