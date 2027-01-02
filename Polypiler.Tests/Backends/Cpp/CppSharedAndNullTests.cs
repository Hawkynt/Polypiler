using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Arrays, lists, maps and sets that have two names or none, and strings that may be <c>null</c> (#3206,
/// #3209): each function gives in C++17, C++20 and C++23 what the interpreter gives for it.
/// </summary>
[TestFixture]
public sealed class CppSharedAndNullTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);
  private static readonly IrType _rows = IrType.Array(_ints);
  private static readonly IrType _texts = IrType.Array(IrType.String);

  /// <summary>Test design 1 to 3, 6, 7 and 9, in C#.</summary>
  private const string Containers = """
    using System;
    using System.Collections.Generic;

    public interface ISink { int Take(int[] data); }

    public class Reader : ISink {
      public virtual int Take(int[] data) => data[0];
    }

    public class Eraser : Reader {
      public override int Take(int[] data) { var was = data[0]; data[0] = 0; return was; }
    }

    public class Box {
      public int[] Items;
      public List<int> Log = new List<int>();
      public Box(int[] items) { Items = items; }
      public int Swap(int[] seen) { Items = new int[] { 9 }; return seen[0]; }
      public int SwapOwn() => Swap(Items);
    }

    public class Bag {
      public int[] Items;
      public int Count;
      public Bag(int count) { Count = count; }
    }

    public static class Shared {
      static int[] Global = new int[] { 1, 2 };
      static List<int> Registry = new List<int>();

      static int[] Same(int[] data) => data;
      static void Put(int[] data, int value) { data[0] = value; }
      static int Peek(int[] data, Func<int, int> change) { var other = change(5); return data[0] * 10 + other; }
      static int Erase(int[] data) { var was = data[0]; data[0] = 0; return was + data[0]; }
      static int[] Find(bool found) => found ? new int[] { 5 } : null;

      public static int Variables() { var a = new int[] { 1, 2 }; var b = a; b[0] = 7; return a[0] * 10 + b[1]; }
      public static int Fields() { var a = new int[] { 1 }; var box = new Box(a); a[0] = 4; return box.Items[0]; }
      public static int Globals() { var g = Global; g[1] = 6; return Global[1]; }
      public static int GlobalLists() { var r = Registry; r.Add(3); r.Add(4); return Registry.Count; }
      public static int Results() { var a = new int[] { 1 }; var b = Same(a); b[0] = 8; return a[0]; }
      public static int Parameters() { var a = new int[] { 1 }; Put(a, 5); return a[0]; }
      public static int Elements() { var row = new int[] { 1 }; var rows = new int[][] { row, row }; rows[0][0] = 3; return rows[1][0] + row[0]; }
      public static int Closures() { var a = new int[] { 1 }; Func<int, int> set = v => { a[0] = v; return a[0]; }; var b = a; var seen = set(6); return b[0] * 10 + seen; }
      public static int Lists() { var a = new List<int> { 1 }; var b = a; b.Add(2); return a.Count; }
      public static int Maps() { var a = new Dictionary<string, int>(); var b = a; b["x"] = 2; return a["x"] + a.Count; }
      public static int Sets() { var a = new HashSet<int>(); var b = a; b.Add(2); return a.Count; }
      public static int MapValues() { var m = new Dictionary<string, List<int>>(); var l = new List<int>(); m["k"] = l; m["k"].Add(1); l.Add(2); return m["k"].Count; }
      public static int Rebound() { var a = new int[] { 1 }; var b = a; a = new int[] { 2 }; a[0] = 3; return a[0] * 10 + b[0]; }
      public static int Lent() { var box = new Box(new int[] { 1 }); return box.SwapOwn() * 10 + box.Items[0]; }
      public static int Overrides() { Reader r = new Eraser(); var a = new int[] { 4 }; ISink s = new Reader(); var was = r.Take(a); var now = s.Take(a); return was * 100 + now * 10 + a[0]; }
      public static int Absent() { var a = Find(false); if (a == null) a = new int[] { 2 }; return a[0]; }
      public static int Never() { var a = new int[] { 1 }; return (a == null ? 1 : 0) + 4; }
      public static int Walk() { var rows = new List<int[]> { new int[] { 1 }, new int[] { 2 } }; foreach (var row in rows) row[0] += 5; var sum = 0; foreach (var row in rows) sum += row[0]; return sum; }

      public static int Unset() { var bag = new Bag(1); return bag.Items == null ? 3 : 4; }
      public static int Captured() { var a = new int[] { 1 }; Func<int, int> change = v => { a = new int[] { v }; return 3; }; var seen = Peek(a, change); return seen * 10 + a[0]; }
      public static int Temporaries() => Erase(new int[] { 3 });

      public static int NullElement() => Find(false)[0];
      public static int NullLength() => Find(false).Length;
      public static int NullWrite() { var a = Find(false); a[0] = 1; return 0; }
    }
    """;

  /// <summary>Test design 2, 3 and 8: strings that may be <c>null</c> and the identity of arrays, in JavaScript.</summary>
  private const string Texts = """
    /** @param {int32} kind @returns {string|null} */
    function text(kind) {
      if (kind === 0)
        return null;
      return kind === 1 ? '' : 'abc';
    }

    /** @param {string|null} s @returns {int32} */
    export function lengthOf(s) { return s.length; }

    /** @param {string|null} s @returns {int32} */
    export function lengthOr(s) { return s === null ? 7 : s.length; }

    /** @returns {int32} */
    export function compare() {
      const a = text(0);
      const b = text(1);
      const c = text(2);
      return (a === text(0) ? 1 : 0) + (a === b ? 2 : 0) + (c === 'abc' ? 4 : 0) + (b === null ? 8 : 0) + (c !== null ? 16 : 0);
    }

    /** @returns {int32} */
    export function assigned() {
      /** @type {string|null} */
      let s = null;
      const was = s === null ? 1 : 0;
      s = 'four';
      return was * 10 + s.length;
    }

    /** @returns {int32} */
    export function elements() {
      /** @type {(string|null)[]} */
      const list = [];
      list.push(null);
      list.push('ab');
      return (list[0] === null ? 1 : 0) + list[1].length * 10;
    }

    /** @returns {int32} */
    export function present() {
      const s = 'x';
      return s === null ? 1 : 2;
    }

    /** @param {string|null} s @returns {string} */
    function orNone(s) { return s === null ? 'none' : s; }

    /** @param {string|null} s @returns {string} */
    function andMark(s) { return s !== null ? s : 'no'; }

    /** @param {string|null} s @returns {string|null} */
    function keep(s) { return s === null ? null : s; }

    /** @returns {int32} */
    export function kept() { return (keep(text(0)) === null ? 1 : 0) + lengthOr(keep(text(2))); }

    /** @returns {string} */
    export function choices() { return orNone(text(0)) + orNone(text(2)) + andMark(text(0)) + andMark(text(2)); }

    /** @returns {int32} */
    export function nullLength() { return lengthOf(text(0)); }

    /** @returns {int32} */
    export function identity() {
      const a = [1];
      const b = a;
      const c = [1];
      return (a === b ? 1 : 0) + (a === c ? 2 : 0);
    }

    /** @returns {int32} */
    export function search() {
      const a = [1];
      const c = [1];
      const rows = [];
      rows.push(c);
      rows.push(a);
      return rows.indexOf(a) * 10 + (rows.includes(c) ? 1 : 0);
    }
    """;

  private static string Emit(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static IrModule ImportJavaScript(string source) {
    var result = JavaScriptFrontend.Import("texts.js", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>What the interpreter gives for a function, or the message of the exception it ends in.</summary>
  private static string Witness(IrModule module, string function) {
    try {
      return Eval(module, function) switch {
        string text => text,
        var number => Convert.ToDouble(number, CultureInfo.InvariantCulture).ToString("0", CultureInfo.InvariantCulture)
      };
    } catch (IrTrapException trap) {
      return trap.Trap switch {
        IrTrap.NullReference => "null reference",
        IrTrap.MissingValue => "missing value",
        _ => trap.Trap.ToString()
      };
    }
  }

  private static string Snake(string name) => Regex.Replace(name, "(?<!^)[A-Z]", "_$0").ToLowerInvariant();

  /// <summary>Runs every public function without parameters in the three standards.</summary>
  /// <returns>What each function gave.</returns>
  private static Dictionary<string, string> RunAsTheInterpreterDoes(IrModule module) {
    var functions = module.Functions.Where(function => function.IsPublic && function.Parameters.Count == 0).Select(function => function.Name).ToList();
    var expected = functions.ToDictionary(name => name, name => Witness(module, name));
    var space = CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Path[..^".hpp".Length];
    var driver = $$"""
      #include "{{space}}.hpp"
      #include <exception>
      #include <iostream>
      #include <string>
      static void show(const std::string& text) { std::cout << text << "\n"; }
      static void show(double number) { std::cout << number << "\n"; }
      template <typename F>
      static void run(F call) {
        try { show(call()); } catch (const std::exception& error) { show(std::string(error.what())); }
      }
      int main() {
        std::cout.precision(17);
        {{string.Join("\n  ", functions.Select(name => $"run([] {{ return {space}::{Snake(name)}(); }});"))}}
        return 0;
      }
      """;
    CompileAndRunAllStandards(module, driver, output => {
      var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
      Assert.That(functions.Zip(lines, (name, line) => $"{name}: {line}"), Is.EqualTo(expected.Select(entry => $"{entry.Key}: {entry.Value}")));
    });
    return expected;
  }

  [Test, Category("EndToEnd")]
  public void ContainersOfCSharp_RunAsTheInterpreterDoes() {
    var results = RunAsTheInterpreterDoes(ImportCSharp(Containers));
    Assert.That((results["Variables"], results["GlobalLists"], results["Lent"], results["Overrides"], results["Captured"]), Is.EqualTo(("72", "2", "19", "400", "135")));
    Assert.That(new[] { results["NullElement"], results["NullLength"], results["NullWrite"] }, Is.All.EqualTo("null reference"));
  }

  [Test, Category("EndToEnd")]
  public void TextsOfJavaScript_RunAsTheInterpreterDoes() {
    var results = RunAsTheInterpreterDoes(ImportJavaScript(Texts));
    Assert.That((results["compare"], results["elements"], results["choices"], results["identity"], results["nullLength"]),
      Is.EqualTo(("21", "21", "noneabcnoabc", "1", "null reference")));
  }

  private static IrIntrinsic Array(params IrExpr[] items) => new(IrIntrinsicOp.ArrayOf, IrType.Array(items[0].Type), items);

  private static IrStmt Store(IrExpr array, long index, IrExpr value) => new IrStore(array, I(index), value);

  private static IrArrayLoad At(IrExpr array, long index) => new(array, I(index));

  private static IrExpr Flag(IrExpr condition, long value) => new IrConditional(condition, I(value), I(0));

  private static IrExpr Sum(params IrExpr[] values) => values.Aggregate((left, right) => Bin(IrBinaryOp.Add, left, right));

  private static IrExpr Text(string? value) => value is null ? new IrNull(IrType.String) : new IrStrConst(value);

  /// <summary>Test design 3 and 7 where no frontend gives the form yet: every operation that keeps, copies or gives a container.</summary>
  private static IrModule Operations() {
    var items = new IrField("Items", _ints, false);
    var holder = new IrStructType("Holder", [items]) { IsEquatable = true };
    var held = IrType.Struct(holder);
    var sequence = IrType.Sequence(IrType.I32, true);
    var rowSequence = IrType.Sequence(_ints, true);
    var change = IrType.Function(IrType.Void, _ints);
    var optional = IrType.Optional(IrType.String);
    var texts = IrType.List(IrType.String);
    var names = IrType.Map(IrType.String, IrType.String, MapOrder.Insertion);
    IrLocal a = L("a", _ints), b = L("b", _ints), c = L("c", _ints), t = L("t", _texts), rows = L("rows", _rows), row = L("row", _ints);
    IrLocal p = L("p", held), q = L("q", held), s = L("s", sequence), x = L("x", IrType.I32), sum = L("sum", IrType.I32);
    IrLocal data = L("data", _ints), f = L("f", change), o = L("o", optional), l = L("l", texts), m = L("m", names), view = L("view", IrType.Span(IrType.I32));
    IrLocal list = L("list", IrType.List(_ints));
    return new IrModule("Operations", [
      Function("structCopy", IrType.I32, [], new IrDeclare(p, new IrStructNew(held, [Array(I(1))])), new IrDeclare(q, R(p)),
        Store(new IrFieldLoad(R(q), items), 0, I(5)), new IrReturn(At(new IrFieldLoad(R(p), items), 0))),
      Function("structFieldStore", IrType.I32, [], new IrDeclare(p, new IrStructNew(held, [Array(I(0))])), new IrDeclare(a, Array(I(1))),
        new IrFieldStore(R(p), items, R(a)), Store(R(a), 0, I(8)), new IrReturn(At(new IrFieldLoad(R(p), items), 0))),
      Function("structEquals", IrType.I32, [], new IrDeclare(a, Array(I(1))), new IrDeclare(p, new IrStructNew(held, [R(a)])),
        new IrDeclare(q, new IrStructNew(held, [Array(I(1))])),
        new IrReturn(Sum(Flag(new IrStructEquals(R(p), R(p)), 1), Flag(new IrStructEquals(R(p), R(q)), 2)))),
      Function("elementsOf", sequence, [data], new IrYield(At(R(data), 0))),
      Function("rowsOf", rowSequence, [data], new IrYield(R(data)), new IrYield(R(data))),
      Function("iterators", IrType.I32, [], new IrDeclare(a, Array(I(1))), new IrDeclare(s, new IrCall("elementsOf", sequence, [R(a)])), Store(R(a), 0, I(9)),
        new IrDeclare(sum, I(0)), new IrForEachSequence(x, R(s), Block(new IrAssign(sum, Sum(R(sum), R(x))))), new IrReturn(R(sum))),
      Function("yieldedRows", IrType.I32, [], new IrDeclare(a, Array(I(1))),
        new IrForEachSequence(row, new IrCall("rowsOf", rowSequence, [R(a)]), Block(Store(R(row), 0, Sum(At(R(row), 0), I(1))))), new IrReturn(At(R(a), 0))),
      Function("arraySequence", IrType.I32, [], new IrDeclare(a, Array(I(1), I(2))), new IrDeclare(s, new IrArraySequence(R(a))), Store(R(a), 0, I(9)),
        new IrDeclare(sum, I(0)), new IrForEachSequence(x, R(s), Block(new IrAssign(sum, Sum(R(sum), R(x))))), new IrReturn(R(sum))),
      Function("mark", false, IrType.Void, [data], Store(R(data), 0, I(6))),
      Function("functionRef", IrType.I32, [], new IrDeclare(a, Array(I(1))), new IrDeclare(f, new IrFunctionRef(change, "mark")),
        new IrExprStmt(new IrInvoke(IrType.Void, R(f), [R(a)])), new IrReturn(At(R(a), 0))),
      Function("lambda", IrType.I32, [], new IrDeclare(a, Array(I(1))),
        new IrDeclare(f, new IrLambda(change, [], [data], [], Block(Store(R(data), 0, I(4))))), new IrExprStmt(new IrInvoke(IrType.Void, R(f), [R(a)])), new IrReturn(At(R(a), 0))),
      Function("bind", IrType.I32, [], new IrDeclare(a, Array(I(1))), new IrDeclare(b, null), new IrDeclare(c, new IrBind(b, R(a))), Store(R(c), 0, I(2)),
        new IrReturn(Sum(At(R(a), 0), At(R(b), 0)))),
      Function("made", false, _ints, [], new IrReturn(Array(I(3)))),
      Function("stepOfResult", IrType.I32, [], new IrReturn(new IrStep(At(new IrCall("made", _ints, []), 0), true, false, false))),
      Function("stepOfElement", IrType.I32, [], new IrDeclare(a, Array(I(1))), new IrDeclare(b, R(a)),
        new IrExprStmt(new IrStep(At(R(b), 0), true, true, false)), new IrReturn(At(R(a), 0))),
      Function("coalesceText", IrType.I32, [], new IrDeclare(o, new IrNone(optional)), new IrReturn(Flag(new IrIsNull(new IrCoalesce(R(o), Text(null))), 5))),
      Function("coalescePresent", IrType.String, [], new IrDeclare(o, new IrSome(Text("in"))), new IrReturn(new IrCoalesce(R(o), Text("out")))),
      Function("spans", IrType.I32, [], new IrDeclare(a, Array(I(1), I(2))), new IrDeclare(b, R(a)),
        new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.I32), [R(b)])),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [R(view), I(7)])), new IrReturn(At(R(a), 1))),
      Function("listOfTexts", IrType.I32, [], new IrDeclare(l, new IrCollection(IrCollectionOp.ListOf, texts, [Text(null), Text("b")])),
        new IrReturn(new IrCollection(IrCollectionOp.ListIndexOfEquals, IrType.I32, [R(l), Text("b")]))),
      Function("mapOfTexts", IrType.I32, [], new IrDeclare(m, new IrCollection(IrCollectionOp.MapNew, names, [])),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(m), Text("k"), Text(null)])),
        new IrReturn(Flag(new IrIsNull(new IrCollection(IrCollectionOp.MapGet, IrType.String, [R(m), Text("k")])), 3))),
      Function("listFromArray", IrType.I32, [], new IrDeclare(rows, Array(Array(I(1)))), new IrDeclare(list, new IrCollection(IrCollectionOp.ListFromArray, IrType.List(_ints), [R(rows)])),
        Store(new IrCollection(IrCollectionOp.ListGet, _ints, [R(list), I(0)]), 0, I(5)), new IrReturn(At(At(R(rows), 0), 0)))
    ]) { Types = [holder] };
  }

  [Test, Category("EndToEnd")]
  public void OperationsOfTheIr_RunAsTheInterpreterDoes() {
    Assert.That(IrVerifier.Verify(Operations()), Is.Empty);
    var results = RunAsTheInterpreterDoes(Operations());
    Assert.That((results["structCopy"], results["iterators"], results["structEquals"]),
      Is.EqualTo(("5", "9", "1")));
  }

  /// <summary>The rows of a new array are <c>null</c>, as in .NET; the interpreter does not tell them from rows.</summary>
  [Test, Category("EndToEnd")]
  public void TheRowsOfANewArray_AreNull() {
    var rows = L("rows", _rows);
    CompileAndRunAllStandards(new IrModule("M", [
      Function("newRows", IrType.I32, [], new IrDeclare(rows, new IrNewArray(_rows, I(2))), Store(R(rows), 1, Array(I(4))),
        new IrReturn(Sum(Flag(new IrIsNull(At(R(rows), 0)), 10), At(At(R(rows), 1), 0))))
    ]), "#include \"m.hpp\"\nint main() { return m::new_rows() == 14 ? 0 : 1; }\n");
  }

  /// <summary>A <c>null</c> joined to other strings is the empty string, as in .NET; the interpreter cannot store a <c>null</c> into an array.</summary>
  [Test, Category("EndToEnd")]
  public void ANullString_IsJoinedAsTheEmptyOne() {
    var t = L("t", _texts);
    var module = new IrModule("M", [Function("F", IrType.String, [], new IrDeclare(t, Array(Text(null), Text("b"))),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Text("<"), At(R(t), 0), At(R(t), 1), Text(null), Text(">")]))),
      Function("same", IrType.Bool, [], new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [Text(null), Text(null)]))),
      Function("split", IrType.String, [], new IrDeclare(t, new IrIntrinsic(IrIntrinsicOp.StrSplit, _texts, [Text("a,b,c"), Text(","), I(int.MaxValue)])),
        Store(R(t), 1, Text(null)), new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrJoin, IrType.String, [Text("-"), R(t)])))
    ]);
    CompileAndRunAllStandards(module, "#include \"m.hpp\"\nint main() { return m::f() == \"<b>\" && m::same() && m::split() == \"a--c\" ? 0 : 1; }\n");
  }

  /// <summary>Test design 1 and 7: a container reached through another container, a struct, an optional or a function, and written there.</summary>
  private static IrModule Places() {
    var items = new IrField("Items", _ints, false);
    var holder = new IrStructType("Holder", [items]) { IsEquatable = true };
    var held = IrType.Struct(holder);
    var inner = new IrField("Inner", held, false);
    var outer = new IrStructType("Outer", [inner]) { IsEquatable = true };
    var nested = IrType.Struct(outer);
    var list = IrType.List(_ints);
    var map = IrType.Map(IrType.String, _ints, MapOrder.Insertion);
    var optional = IrType.Optional(_ints);
    var union = IrType.Union(IrType.I64, IrType.String);
    var sequence = IrType.Sequence(_ints, true);
    var measure = IrType.Function(IrType.I32, IrType.String);
    IrLocal a = L("a", _ints), b = L("b", _ints), rows = L("rows", _rows), row = L("row", _ints), l = L("l", list), m = L("m", map), k = L("k", IrType.String);
    IrLocal data = L("data", _ints), table = L("table", _rows), named = L("named", list), holders = L("holders", IrType.Array(held)), h = L("h", IrType.Array(held));
    IrLocal n = L("n", nested), o = L("o", optional), u = L("u", union), text = L("text", IrType.String), f = L("f", measure), x = L("x", IrType.I32), t = L("t", IrType.String);
    IrExpr First(IrLocal of) => new IrCollection(IrCollectionOp.ListGet, _ints, [R(of), I(0)]);
    IrStmt One() => new IrDeclare(a, Array(I(1)));
    IrStmt Call(string name, params IrExpr[] arguments) => new IrExprStmt(new IrCall(name, IrType.Void, arguments));
    return new IrModule("Places", [
      Function("writeRow", false, IrType.Void, [table], Store(At(R(table), 0), 0, I(5))),
      Function("rowsOfAParameter", IrType.I32, [], new IrDeclare(rows, Array(Array(I(1)))), Call("writeRow", R(rows)), new IrReturn(At(At(R(rows), 0), 0))),
      Function("writeListed", false, IrType.Void, [named], Store(First(named), 0, I(6))),
      Function("listOfAParameter", IrType.I32, [], new IrDeclare(l, new IrCollection(IrCollectionOp.ListOf, list, [Array(I(1))])), Call("writeListed", R(l)), new IrReturn(At(First(l), 0))),
      Function("writeHeld", false, IrType.Void, [h], Store(new IrFieldLoad(At(R(h), 0), items), 0, I(7))),
      Function("structsOfParameter", IrType.I32, [], new IrDeclare(holders, Array(new IrStructNew(held, [Array(I(1))]))), Call("writeHeld", R(holders)),
        new IrExprStmt(new IrStep(At(new IrFieldLoad(At(R(holders), 0), items), 0), true, false, false)), new IrReturn(At(new IrFieldLoad(At(R(holders), 0), items), 0))),
      Function("structInStruct", IrType.I32, [], new IrDeclare(n, new IrStructNew(nested, [new IrStructNew(held, [Array(I(1))])])), One(),
        new IrFieldStore(new IrFieldLoad(R(n), inner), items, R(a)), Store(R(a), 0, I(4)),
        new IrReturn(Sum(At(new IrFieldLoad(new IrFieldLoad(R(n), inner), items), 0), Flag(new IrStructEquals(R(n), R(n)), 10)))),
      Function("elementOfAList", IrType.I32, [], new IrDeclare(l, new IrCollection(IrCollectionOp.ListOf, list, [Array(I(1))])), new IrDeclare(b, First(l)), Store(R(b), 0, I(8)),
        new IrReturn(At(First(l), 0))),
      Function("valuesOfAMap", IrType.I32, [], new IrDeclare(m, new IrCollection(IrCollectionOp.MapNew, map, [])), One(),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(m), Text("k"), R(a)])),
        new IrForEachCollection(R(m), EnumerationMode.Live, k, row, Block(Store(R(row), 0, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(k)])), Store(R(row), 0, Sum(At(R(row), 0), I(2))))),
        new IrReturn(At(R(a), 0))),
      Function("chosen", IrType.I32, [], One(), new IrDeclare(b, Array(I(2))), new IrDeclare(row, new IrConditional(new IrIsNull(R(b)), R(b), R(a))), Store(R(row), 0, I(9)), new IrReturn(At(R(a), 0))),
      Function("unwrapped", IrType.I32, [], One(), new IrDeclare(o, new IrSome(R(a))), new IrDeclare(b, new IrUnwrap(R(o))), Store(R(b), 0, I(3)), new IrReturn(At(R(a), 0))),
      Function("coalesced", IrType.I32, [], One(), new IrDeclare(o, new IrNone(optional)), new IrDeclare(b, new IrCoalesce(R(o), R(a))), Store(R(b), 0, I(3)), new IrReturn(At(R(a), 0))),
      Function("isMissing", IrType.I32, [data], new IrReturn(Flag(new IrReferenceEquals(new IrNull(_ints), R(data)), 1))),
      Function("missing", IrType.I32, [], new IrReturn(Sum(new IrCall("isMissing", IrType.I32, [new IrNull(_ints)]), new IrCall("isMissing", IrType.I32, [Array(I(1))])))),
      Function("unionOfText", IrType.I32, [], new IrDeclare(t, Text("four")), new IrDeclare(u, new IrUnionOf(union, 1, R(t))),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrUnionValue(R(u), 1)]))),
      Function("inner", sequence, [data], new IrYield(R(data))),
      Function("delegated", sequence, [data], new IrYieldFrom(new IrCall("inner", sequence, [R(data)]))),
      Function("yieldedFrom", IrType.I32, [], One(), new IrForEachSequence(row, new IrCall("delegated", sequence, [R(a)]), Block(Store(R(row), 0, I(5)))), new IrReturn(At(R(a), 0))),
      Function("sequenceOfRows", IrType.I32, [], One(), new IrDeclare(rows, Array(R(a))), new IrForEachSequence(row, new IrArraySequence(R(rows)), Block(Store(R(row), 0, I(6)))), new IrReturn(At(R(a), 0))),
      Function("writeThenReplace", false, IrType.I32, [data], Store(R(data), 0, I(9)), new IrAssign(data, Array(I(2))), new IrReturn(At(R(data), 0))),
      Function("replacedParameter", IrType.I32, [], One(), new IrDeclare(l, new IrCollection(IrCollectionOp.ListOf, list, [Array(I(1))])),
        new IrDeclare(x, Sum(new IrCall("writeThenReplace", IrType.I32, [R(a)]), new IrCall("writeThenReplace", IrType.I32, [First(l)]))), new IrReturn(Sum(R(x), At(R(a), 0), At(First(l), 0)))),
      Function("temporary", IrType.I32, [], Call("writeRow", Array(Array(I(1)))), new IrReturn(I(1))),
      Function("measure", false, IrType.I32, [text], new IrReturn(new IrConditional(new IrIsNull(R(text)), I(7), new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(text)])))),
      Function("textFunction", IrType.I32, [], new IrDeclare(f, new IrFunctionRef(measure, "measure")), new IrReturn(Sum(new IrInvoke(IrType.I32, R(f), [Text(null)]), new IrInvoke(IrType.I32, R(f), [Text("ab")]))))
    ]) { Types = [holder, outer] };
  }

  [Test, Category("EndToEnd")]
  public void PlacesInsideOthers_RunAsTheInterpreterDoes() {
    Assert.That(IrVerifier.Verify(Places()), Is.Empty);
    var results = RunAsTheInterpreterDoes(Places());
    Assert.That((results["rowsOfAParameter"], results["structsOfParameter"], results["structInStruct"], results["replacedParameter"], results["textFunction"]),
      Is.EqualTo(("5", "8", "14", "22", "9")));
  }

  /// <summary>The list a task gives is the list its caller writes to; the results of several tasks are one list.</summary>
  [Test, Category("EndToEnd")]
  public void ResultsOfTasks_AreShared() {
    var task = IrType.Async(_ints);
    IrLocal data = L("data", _ints), a = L("a", _ints), b = L("b", _ints), rows = L("rows", _rows), copy = L("copy", _rows);
    var module = new IrModule("M", [
      Function("one", false, task, [data], new IrReturn(new IrAwait(new IrAsync(IrAsyncOp.FromResult, task, [R(data)])))),
      Function("F", IrType.Async(IrType.I32), [], new IrDeclare(a, Array(I(1))), new IrDeclare(b, new IrAwait(new IrCall("one", task, [R(a)]))), Store(R(b), 0, I(4)),
        new IrDeclare(rows, new IrAwait(new IrAsync(IrAsyncOp.WhenAll, IrType.Async(_rows), [new IrCall("one", task, [R(a)]), new IrCall("one", task, [R(b)])]))),
        new IrDeclare(copy, R(rows)), Store(At(R(copy), 1), 0, Sum(At(R(a), 0), I(3))), Store(R(copy), 0, Array(I(20))),
        new IrReturn(Sum(At(R(a), 0), At(At(R(rows), 0), 0))))
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    CompileAndRunAllStandards(module, "#include \"m.hpp\"\nint main() { return m::f().await() == 27 ? 0 : 1; }\n");
  }

  /// <summary>Test design 5: an array is shared from the write on that a second name could see; one only read is a constant (#3351).</summary>
  [TestCase(false, false, "static constexpr std::array<std::uint8_t, 1> a = ")]
  [TestCase(true, false, "std::array<std::int32_t, 1> b = a;")]
  [TestCase(false, true, "std::array<std::int32_t, 1> a = ")]
  [TestCase(true, true, "std::shared_ptr<std::vector<std::int32_t>> b = a;")]
  public void AnArray_IsSharedWhereTheDifferenceIsSeen(bool hasTwoNames, bool isWritten, string declared) {
    var (a, b) = (L("a", _ints), L("b", _ints));
    List<IrStmt> body = [new IrDeclare(a, Array(I(1)))];
    if (hasTwoNames)
      body.Add(new IrDeclare(b, R(a)));
    if (isWritten)
      body.Add(Store(R(a), 0, I(2)));
    body.Add(new IrReturn(At(hasTwoNames ? R(b) : R(a), 0)));
    var text = Emit(new IrModule("M", [Function("F", IrType.I32, [], [.. body])]));
    Assert.That(text, Does.Contain(declared), text);
    Assert.That(text.Contains("std::shared_ptr", StringComparison.Ordinal), Is.EqualTo(hasTwoNames && isWritten), text);
  }

  /// <summary>An array only read is passed by a reference that reads, one written by a reference that writes, one given a new value by value; the pointer of one that may be <c>null</c> by a reference that reads (#3578).</summary>
  [TestCase("read", "const std::vector<std::int32_t>& data")]
  [TestCase("write", "std::vector<std::int32_t>& data")]
  [TestCase("assign", "std::vector<std::int32_t> data")]
  [TestCase("test", "const std::shared_ptr<std::vector<std::int32_t>>& data")]
  public void AParameter_IsPassedAsItIsUsed(string use, string declared) {
    var data = L("data", _ints);
    IrStmt[] body = use switch {
      "write" => [Store(R(data), 0, I(2))],
      "assign" => [new IrAssign(data, Array(I(3)))],
      "test" => [new IrIf(new IrIsNull(R(data)), Block(new IrReturn(I(0))), null)],
      _ => []
    };
    var text = Emit(new IrModule("M", [Function("F", IrType.I32, [data], [.. body, new IrReturn(At(R(data), 0))])]));
    Assert.That(text, Does.Contain("f(" + declared + ")"), text);
  }

  /// <summary>An array of a struct of an array, no element of which has a second name, is written through the reference.</summary>
  [Test]
  public void AParameterWrittenInsideAStruct_IsPassedByAReferenceThatWrites() {
    var items = new IrField("Items", _ints, false);
    var holder = new IrStructType("Holder", [items]);
    var data = L("data", IrType.Array(IrType.Struct(holder)));
    var text = Emit(new IrModule("M", [Function("F", IrType.Void, [data], Store(new IrFieldLoad(At(R(data), 0), items), 0, I(1)))]) { Types = [holder] });
    Assert.That(text, Does.Contain("void f(std::vector<Holder>& data)"), text);
  }

}
