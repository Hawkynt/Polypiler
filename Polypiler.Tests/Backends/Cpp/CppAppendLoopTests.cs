using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Loops that only append the elements of an array to a list (#3435): one <c>insert</c>, or <c>ply_append</c> where two variables may hold one list.</summary>
[TestFixture]
public sealed class CppAppendLoopTests {

  private const string All = "  list.insert(list.end(), data.begin(), data.end());\n";

  private static readonly IrType _array = IrType.Array(IrType.I32);
  private static readonly IrType _numbers = IrType.List(IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _d = L("d", IrType.F64);
  private static readonly IrLocal _from = L("from", IrType.I32);
  private static readonly IrLocal _to = L("to", IrType.I32);
  private static readonly IrLocal _data = L("data", _array);
  private static readonly IrLocal _list = L("list", _numbers);
  private static readonly IrLocal _into = L("into", _numbers);

  private static IrExpr New(IrType list) => new IrCollection(IrCollectionOp.ListNew, list, []);

  private static IrStmt Append(IrExpr list, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [list, value]));

  private static IrExpr Count(IrExpr list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [list]);

  private static IrExpr Get(IrExpr list, IrExpr index) => new IrCollection(IrCollectionOp.ListGet, list.Type.Element!, [list, index]);

  private static IrStmt Up(IrLocal counter, long amount = 1)
    => new IrAssign(counter, Bin(IrBinaryOp.Add, R(counter), counter.Type.IsFloat ? F64(amount) : I(amount)));

  private static IrExpr Below(IrExpr end) => Bin(IrBinaryOp.Less, R(_i), end);

  private static IrFor For(IrExpr end, params IrStmt[] body) => new(Below(end), Block(body), Block(Up(_i)));

  private static IrDeclare Start(long value = 0) => new(_i, I(value));

  private static IrExpr At(IrLocal array) => new IrArrayLoad(R(array), R(_i));

  [Test]
  public void AllElements_AreOneInsert() {
    foreach (var profile in AllProfiles)
      Assert.That(Emitted(profile, [_data], Start(), For(new IrArrayLength(R(_data)), Append(R(_list), At(_data)))), Does.Contain(All).And.Not.Contain("for (").And.Not.Contain("ply_a"));
  }

  [Test]
  public void AWhile_ABlockOfItsOwn_AndACounterWithoutAValue_AreSuchLoopsToo() {
    var tested = new IrWhile(Below(new IrArrayLength(R(_data))), Block(Append(R(_list), At(_data)), Up(_i)));
    Assert.That(Emitted(Start(), tested), Does.Contain(All));
    Assert.That(Emitted(new IrDeclare(_i, null), tested), Does.Contain(All));
    Assert.That(Emitted(Block(Start(), tested)), Does.Contain(All).And.Not.Contain("  {\n"));
  }

  [Test]
  public void TheElementsOfAList_AreAppendedAsWell() {
    var other = L("other", _numbers);
    Assert.That(Emitted(CppProfile.Cpp20, [other], Start(), For(Count(R(other)), Append(R(_list), Get(R(other), R(_i))))), Does.Contain("list.insert(list.end(), other.begin(), other.end());"));
  }

  [Test]
  public void TemporariesOfTheListAndTheElement_AreWrittenInPlace() {
    var (held, element) = (L("held", _numbers), L("x", IrType.I32));
    IrDeclare list = new(held, R(_list)), value = new(element, At(_data));
    foreach (var body in new IrStmt[][] { [list, value], [value, list] }) {
      var source = Emitted(Start(), For(new IrArrayLength(R(_data)), [.. body, Append(R(held), R(element))]));
      Assert.That(source, Does.Contain("  ply_append_all(*list, data);\n"));
      Assert.That(source, Does.Not.Contain("held").And.Not.Contain("std::int32_t x"));
    }
  }

  [Test]
  public void ACounterOfFloatingPoint_CountsAllElementsToo() {
    var index = new IrConvert(IrType.I32, R(_d), IrConversion.Trap);
    var loop = new IrFor(Bin(IrBinaryOp.Less, R(_d), new IrConvert(IrType.F64, new IrArrayLength(R(_data)))), Block(Append(R(_list), new IrArrayLoad(R(_data), index))), Block(Up(_d)));
    Assert.That(Emitted(new IrDeclare(_d, F64(0)), loop), Does.Contain(All));
    Assert.That(Emitted(new IrDeclare(_d, F64(1)), loop), Does.Contain("for (double d = 1.0; "));
  }

  private static IEnumerable<IrType> Elements() => [IrType.U8, IrType.I64, IrType.F64, IrType.Bool, IrType.String, IrType.BigInt];

  [TestCaseSource(nameof(Elements))]
  public void EveryElementThatIsAValue_IsAppended(IrType type) {
    var (data, list) = (L("data", IrType.Array(type)), L("list", IrType.List(type)));
    var source = SourceOf(new("Lists", [Function("f", list.Type, [data], new IrDeclare(list, New(list.Type)), Start(), For(new IrArrayLength(R(data)), Append(R(list), At(data))), new IrReturn(R(list)))]), CppProfile.Cpp20);
    Assert.That(source, Does.Contain(All));
  }

  private static IEnumerable<TestCaseData> Conversions() {
    TestCaseData Case(IrType from, IrType to, bool isOne) => new TestCaseData(from, to, isOne).SetArgDisplayNames($"{from} to {to}");
    yield return Case(IrType.U8, IrType.F64, true);
    yield return Case(IrType.I32, IrType.F64, true);
    yield return Case(IrType.U32, IrType.F64, true);
    yield return Case(IrType.I64, IrType.F64, false);
    yield return Case(IrType.U8, IrType.U32, true);
    yield return Case(IrType.U16, IrType.I32, true);
    yield return Case(IrType.I16, IrType.I32, true);
    yield return Case(IrType.I16, IrType.U32, false);
    yield return Case(IrType.U32, IrType.I32, false);
    yield return Case(IrType.U32, IrType.U8, false);
    yield return Case(IrType.I32, IrType.F32, false);
  }

  /// <summary>Elements that are numbers of the type of the list as well are converted by <c>insert</c> (#4351); a part of them, and any other conversion, by the loop.</summary>
  [TestCaseSource(nameof(Conversions))]
  public void AnElementOfANarrowerType_IsAppendedAsTheNumberItIs(IrType from, IrType to, bool isOne) {
    var (data, list) = (L("data", IrType.Array(from)), L("list", IrType.List(to)));
    string Of(IrExpr start, IrLocal into) => SourceOf(new("Lists", [Function("f", list.Type, into == _other(to) ? [data, into] : [data], new IrDeclare(list, New(list.Type)), new IrDeclare(_i, start), For(new IrArrayLength(R(data)), Append(R(into), new IrConvert(to, At(data)))), new IrReturn(R(list)))]), CppProfile.Cpp20);
    Assert.Multiple(() => {
      Assert.That(Of(I(0), list).Contains(All, StringComparison.Ordinal), Is.EqualTo(isOne));
      Assert.That(Of(I(0), _other(to)).Contains("into.insert(into.end(), data.begin(), data.end());", StringComparison.Ordinal), Is.EqualTo(isOne), "a list others hold is no array of another type");
      Assert.That(Of(I(1), list), Does.Contain("push_back").And.Not.Contain("ply_append"));
    });

    static IrLocal _other(IrType element) => L("into", IrType.List(element));
  }

  /// <summary>The bounds of a part: constants, variables and the length, the counter in front of the loop or in its clause.</summary>
  [Test]
  public void APart_NamesItsBounds() {
    var body = Append(R(_list), At(_data));
    Assert.That(Emitted(new IrDeclare(_i, R(_from)), For(R(_to), body)), Does.Contain("  ply_append(list, data, from, to);\n"));
    Assert.That(Emitted(Start(), For(I(4), body)), Does.Contain("  ply_append(list, data, 0, 4);\n"));
    Assert.That(Emitted(Start(2), For(new IrArrayLength(R(_data)), body)), Does.Contain("  ply_append(list, data, 2, static_cast<std::int32_t>("));
    Assert.That(Emitted(Start(), new IrDeclare(_from, I(3)), For(R(_from), body)), Does.Contain("  std::int32_t i = 0;\n").And.Contain("  ply_append(list, data, i, from);\n"));
  }

  /// <summary>Two parameters may hold one list, which is no range to insert into itself.</summary>
  [Test]
  public void AListOthersMayHold_IsAppendedToByTheHelper()
    => Assert.That(Emitted(CppProfile.Cpp20, [_data, _into], Start(), For(new IrArrayLength(R(_data)), Append(R(_into), At(_data)))), Does.Contain("  ply_append_all(into, data);\n").And.Not.Contain("into.insert("));

  /// <summary>The list and the array of an object, and one a call gives, which every pass may give anew.</summary>
  [Test]
  public void AListInAField_IsAppendedTo_AndTheResultOfACallKeepsItsLoop() {
    var module = ImportCSharp("""
      using System.Collections.Generic;

      public sealed class Buffer {
        private readonly List<byte> _bytes = new List<byte>();
        private List<byte> Bytes() => this._bytes;

        public void Feed(byte[] data) {
          for (int i = 0; i < data.Length; ++i)
            this._bytes.Add(data[i]);
        }

        public void Call(byte[] data) {
          for (int i = 0; i < data.Length; ++i)
            this.Bytes().Add(data[i]);
        }

        public int Count() => this._bytes.Count;
      }

      public static class Lists {
        public static int F(byte[] data) {
          var buffer = new Buffer();
          buffer.Feed(data);
          buffer.Call(data);
          return buffer.Count();
        }
      }
      """);
    var source = SourceOf(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20);
    Assert.That(source.Split("  ply_append_all("), Has.Length.EqualTo(2));
    Assert.That(source.Split("push_back(data[i])"), Has.Length.EqualTo(2));
  }

  /// <summary>A table is a <c>constexpr std::array</c>, never the list, and no vector <c>ply_append</c> could take.</summary>
  [Test, Category("Slow")]
  public void ATable_IsInsertedWhole_AndKeepsTheLoopOfAPart() {
    var table = L("table", _array);
    IrFunction Case(string name, IrExpr end) => Function(name, IrType.Void, [_into, _to],
      new IrDeclare(table, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _array, [I(4), I(5), I(6)])), Block(Start(), For(end, Append(R(_into), At(table)))));
    var profile = CppProfile.Cpp20;
    var module = Legalize(new("Lists", [Case("all", new IrArrayLength(R(table))), Case("part", R(_to))]), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("  into.insert(into.end(), table.begin(), table.end());\n").And.Contain("  into.push_back(").And.Not.Contain("ply_append"));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <iostream>

      int main() {
        std::vector<std::int32_t> list{1};
        lists::all(list, 0);
        lists::part(list, 2);
        for (std::int32_t value : list)
          std::cout << value;
      }
      """);
    Assert.That(output, Is.EqualTo("145645"));
  }

  private static IEnumerable<TestCaseData> Loops() {
    var length = new IrArrayLength(R(_data));
    var body = Append(R(_list), At(_data));
    var view = L("view", IrType.ReadOnlySpan(IrType.I32));
    TestCaseData Case(string name, params IrStmt[] statements) => new TestCaseData((object)statements).SetArgDisplayNames(name);
    IrFor Loop(IrExpr condition, IrStmt step, params IrStmt[] statements) => new(condition, Block(statements), Block(step));

    yield return Case("the counter is read later", Start(), For(length, body), Append(R(_list), R(_i)));
    yield return Case("steps by 2", Start(), Loop(Below(length), Up(_i, 2), body));
    yield return Case("steps down", Start(), Loop(Below(length), Up(_i, -1), body));
    yield return Case("no single step", Start(), new IrFor(Below(length), Block(body), Block(Up(_i), Up(_to))));
    yield return Case("no step", Start(), new IrWhile(Below(length), Block(body)));
    yield return Case("reaches its end", Start(), Loop(Bin(IrBinaryOp.LessOrEqual, R(_i), R(_to)), Up(_i), body));
    yield return Case("another variable is compared", Start(), Loop(Bin(IrBinaryOp.Less, R(_from), R(_to)), Up(_i), body));
    yield return Case("the end is the counter", Start(), For(R(_i), body));
    yield return Case("the end is computed", Start(), For(Bin(IrBinaryOp.And, R(_to), I(3)), body));
    yield return Case("another index", Start(), For(length, Append(R(_list), new IrArrayLoad(R(_data), Bin(IrBinaryOp.And, R(_i), I(1))))));
    yield return Case("another variable is the index", Start(), For(length, Append(R(_list), new IrArrayLoad(R(_data), R(_from)))));
    yield return Case("the element is changed", Start(), For(length, Append(R(_list), Bin(IrBinaryOp.Xor, At(_data), I(1)))));
    yield return Case("no element", Start(), For(length, Append(R(_list), I(1))));
    yield return Case("two appends", Start(), For(length, body, body));
    yield return Case("another statement", Start(), For(length, Up(_from), body));
    yield return Case("another temporary", Start(), For(length, new IrDeclare(L("y", IrType.I32), I(1)), body));
    yield return Case("a declaration without a value", Start(), For(length, new IrDeclare(L("y", IrType.I32), null), body));
    yield return Case("no append", Start(), For(length, Up(_from)));
    yield return Case("nothing", Start(), For(length));
    yield return Case("a view", new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [R(_data)])), Start(), For(R(_to), Append(R(_list), new IrArrayLoad(R(view), R(_i)))));
    yield return Case("the list itself", Start(), For(Count(R(_list)), Append(R(_list), Get(R(_list), R(_i)))));
    yield return Case("another operation", Start(), For(length, new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [R(_list), I(0), At(_data)]))));
    yield return Case("a start with an effect", new IrDeclare(_i, new IrStep(R(_from), true, true, false)), For(R(_to), body));
    yield return Case("a counter of the function", For(R(_from), Append(R(_list), new IrArrayLoad(R(_data), R(_i)))));
  }

  [TestCaseSource(nameof(Loops))]
  public void ALoopThatDoesMore_StaysALoop(IrStmt[] statements) => Assert.That(Emitted(statements), Does.Not.Contain("ply_append").And.Not.Contain("insert(list.end()"));

  [Test]
  public void ElementsThatAreShared_KeepTheirLoop() {
    var (rows, list) = (L("data", IrType.Array(_array)), L("list", IrType.List(_array)));
    var source = SourceOf(new("Lists", [Function("f", list.Type, [rows], new IrDeclare(list, New(list.Type)), Start(), For(new IrArrayLength(R(rows)), Append(R(list), At(rows))), new IrReturn(R(list)))]), CppProfile.Cpp20);
    Assert.That(source, Does.Contain("for (std::int32_t i = 0; ").And.Not.Contain("insert("));
  }

  [Test]
  public void ACounterAClosureShares_KeepsItsLoop() {
    var get = L("get", IrType.Function(IrType.I32));
    var holding = new IrDeclare(get, new IrLambda(get.Type, [_i], [], [], Block(new IrReturn(R(_i)))));
    Assert.That(Emitted(Start(), holding, For(new IrArrayLength(R(_data)), Append(R(_list), At(_data)))), Does.Contain("push_back").And.Not.Contain("ply_append("));
  }

  /// <summary>The loop as C# runs it, for ranges in, at the edge of and outside the array.</summary>
  [Test, Category("Slow")]
  public void Parts_AreAppendedAsTheLoopDoes([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    int[] bounds = [int.MinValue, -1, 0, 1, 2, 3, 4, int.MaxValue];
    var calls = string.Concat(from first in bounds from last in bounds where first >= last || (first >= -1 && last < 5) || first < 0 select $"  check({Text(first)}, {Text(last)});\n");
    var output = CompileAndRun(Parts(profile), profile, $$"""
      #include "lists.hpp"
      #include <iostream>
      #include <stdexcept>

      static void check(std::int32_t from, std::int32_t to) {
        const std::vector<std::int32_t> data{4, 5, 6};
        std::vector<std::int32_t> expected{9}, actual{9};
        bool ends = false, throws = false;
        try {
          for (std::int32_t i = from; i < to; ++i)
            expected.push_back(data.at(static_cast<std::size_t>(i)));
        } catch (const std::out_of_range&) {
          ends = true;
        }
        try {
          lists::f(data, actual, from, to);
        } catch (const std::out_of_range&) {
          throws = true;
        }
        if (ends != throws || expected != actual)
          std::cout << from << ' ' << to << " differs\n";
      }

      int main() {
      {{calls}}  std::cout << "checked";
      }
      """);
    Assert.That(output, Is.EqualTo("checked"));
  }

  /// <summary>One list in both variables: a part of itself, and one that ends in what the loop has appended.</summary>
  [Test, Category("Slow")]
  public void AListAppendedToItself_GrowsAsInTheLoop() {
    var source = L("source", _numbers);
    var function = Function("f", IrType.Void, [source, _into, _from, _to], new IrDeclare(_i, R(_from)), For(R(_to), Append(R(_into), Get(R(source), R(_i)))));
    var profile = CppProfile.Cpp20;
    var module = Legalize(new("Lists", [function]), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("ply_append("));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <iostream>

      int main() {
        for (std::int32_t to : {2, 3, 7}) {
          std::vector<std::int32_t> list{1, 2, 3};
          lists::f(list, list, 1, to);
          for (std::int32_t value : list)
            std::cout << value;
          std::cout << ' ';
        }
      }
      """);
    Assert.That(output.Trim(), Is.EqualTo("1232 12323 123232323"));
  }

  /// <summary>A list and an array that are <c>null</c>: a loop without a pass touches neither, but asks the array for its length.</summary>
  [Test, Category("Slow")]
  public void WhatIsNull_ThrowsOnlyWhereTheLoopDoes() {
    var (withList, withData, length) = (L("withList", IrType.Bool), L("withData", IrType.Bool), L("length", IrType.I32));
    IrFunction Case(string name, IrExpr size, IrExpr end) => Function(name, IrType.I32, [withList, withData, length],
      new IrDeclare(_list, new IrConditional(R(withList), New(_numbers), new IrNull(_numbers))),
      new IrDeclare(_data, new IrConditional(R(withData), new IrNewArray(_array, size), new IrNull(_array))),
      Block(Start(), For(end, Append(R(_list), At(_data)))),
      new IrIf(new IrIsNull(R(_list)), Block(new IrReturn(I(-1))), null),
      new IrReturn(Count(R(_list))));
    var profile = CppProfile.Cpp20;
    var module = Legalize(new("Lists", [Case("all", R(length), new IrArrayLength(R(_data))), Case("part", I(3), R(length)), Case("two", I(3), I(2))]), profile);
    var source = SourceOf(module, profile);
    Assert.That(source, Does.Contain(".empty())\n    ply_append_all(ply_deref(").And.Contain("  if (0 < length)\n    ply_append(ply_deref(").And.Contain("\n  ply_append(ply_deref("));

    bool[] either = [true, false];
    var cases = (from function in new[] { "all", "part", "two" } from list in either from data in either from count in new[] { 0, 2 } select (function, list, data, length: count)).ToList();
    var calls = string.Concat(cases.Select(call => $"  run([] {{ return lists::{call.function}({(call.list ? "true" : "false")}, {(call.data ? "true" : "false")}, {call.length}); }});\n"));
    var output = CompileAndRun(module, profile, $$"""
      #include "lists.hpp"
      #include <exception>
      #include <iostream>

      template <typename F>
      static void run(F call) {
        try {
          std::cout << call() << ' ';
        } catch (const std::exception&) {
          std::cout << "thrown ";
        }
      }

      int main() {
      {{calls}}}
      """);
    // The length of the array is asked for in front of every pass, the list only in one.
    var expected = cases.Select(call => call.function switch {
      "all" => !call.data || (!call.list && call.length > 0) ? "thrown" : call.list ? $"{call.length}" : "-1",
      "part" => call.length > 0 && !(call.list && call.data) ? "thrown" : call.list ? $"{call.length}" : "-1",
      _ => call.list && call.data ? "2" : "thrown"
    });
    Assert.That(output.Split(' ', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
  }

  /// <summary>The test in front of an append compares what the loop starts with as a whole: <c>&amp;</c> binds looser than <c>&lt;</c>.</summary>
  [Test, Category("Slow")]
  public void AStartThatIsComputed_IsComparedAsAWhole() {
    var first = Bin(IrBinaryOp.And, R(_from), I(3));
    var function = Function("f", IrType.I32, [_from, _to],
      new IrDeclare(_list, New(_numbers)),
      new IrDeclare(_data, new IrConditional(Bin(IrBinaryOp.Less, R(_to), I(4)), new IrNewArray(_array, I(3)), new IrNull(_array))),
      Block(new IrDeclare(_i, first), For(R(_to), Append(R(_list), At(_data)))),
      new IrReturn(Count(R(_list))));
    var profile = CppProfile.Cpp20;
    var module = Legalize(new("Lists", [function]), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("  if ((from & 3) < to)\n    ply_append("));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <iostream>

      int main() {
        std::cout << lists::f(2, 3) << lists::f(4, 3) << lists::f(6, 1) << lists::f(3, 3);
      }
      """);
    Assert.That(output, Is.EqualTo("1300"));
  }

  private static string Text(int value) => value == int.MinValue ? "-2147483647 - 1" : $"{value}";

  private static IrModule Parts(CppProfile profile)
    => Legalize(new("Lists", [Function("f", IrType.Void, [_data, _into, _from, _to], new IrDeclare(_i, R(_from)), For(R(_to), Append(R(_into), At(_data))))]), profile);

  private static string Emitted(params IrStmt[] statements) => Emitted(CppProfile.Cpp20, [_data], statements);

  /// <summary>The C++ of a function that makes a list, does the statements and returns it.</summary>
  private static string Emitted(CppProfile profile, IrLocal[] parameters, params IrStmt[] statements) {
    var given = new[] { _from, _to }.Concat(statements.Any(statement => statement is IrDeclare { Local: var local } && local == _i || statement is IrBlock) ? [] : [_i])
      .Where(local => !statements.OfType<IrDeclare>().Any(declare => declare.Local == local));
    return SourceOf(new("Lists", [Function("f", _numbers, [.. parameters, .. given], [new IrDeclare(_list, New(_numbers)), .. statements, new IrReturn(R(_list))])]), profile);
  }

  private static string SourceOf(IrModule module, CppProfile profile)
    => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

}
