using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A write to a list that may append (#4833): one call for the <c>if</c> the frontend gives for <c>list[index] = value</c>. What is
/// any other <c>if</c> stays one.
/// </summary>
[TestFixture]
public sealed class CppPutTests {

  private static readonly IrType _numbers = IrType.List(IrType.I32);
  private static readonly IrLocal _list = L("list", _numbers), _other = L("other", _numbers), _i = L("i", IrType.I32), _n = L("n", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrCollection Count(IrExpr list) => Op(IrCollectionOp.ListCount, IrType.I32, list);

  private static IrExprStmt Add(IrExpr list, IrExpr value) => new(Op(IrCollectionOp.ListAdd, IrType.Void, list, value));

  private static IrExprStmt Set(IrExpr list, IrExpr index, IrExpr value) => new(Op(IrCollectionOp.ListSet, IrType.Void, list, index, value));

  private static IrBinary AtEnd(IrExpr list, IrExpr index) => Bin(IrBinaryOp.Equal, index, Count(list));

  private static IrIf Put(IrExpr list, IrExpr index, IrExpr value) => new(AtEnd(list, index), Block(Add(list, value)), Block(Set(list, index, value)));

  private static string Source(CppStandard standard, IrFunction function) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    return CppEmitter.Emit(Legalize(new("Lists", [function]), profile), profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");
  }

  private static string Source(params IrStmt[] body) => Source(CppStandard.Cpp20, Function("f", IrType.Void, [_list, _other, _i, _n], body));

  [Test]
  public void AWriteThatMayAppend_IsOneCall([Values] CppStandard standard) {
    var source = Source(standard, Function("f", IrType.Void, [_list, _i, _n], Put(R(_list), R(_i), R(_n))));
    Assert.That(source, Does.Contain(") {\n  ply_put(list, i, n);\n}\n").And.Contain("\ninline void ply_put(").And.Contain("\n[[gnu::noinline]] void ply_put_end(").And.Contain("#include <utility>\n"));
    Assert.That(source.IndexOf("ply_throw_index() {", StringComparison.Ordinal), Is.LessThan(source.IndexOf("void ply_put_end(", StringComparison.Ordinal)), "the helper calls the other one");
  }

  [Test]
  public void AConstantIndexAndValue_AreWrittenPlainly() => Assert.That(Source(Put(R(_list), I(0), I(7))), Does.Contain("  ply_put(list, 0, 7);\n"));

  [Test]
  public void NoObject_IsAValue() {
    var (rows, row) = (L("rows", IrType.List(_numbers)), new IrNull(_numbers));
    Assert.That(Source(CppStandard.Cpp20, Function("f", IrType.Void, [rows, _i], Put(R(rows), R(_i), row))), Does.Match(@"  ply_put\(rows, i, std::shared_ptr<std::vector<std::int32_t>>\(\)\);\n"));
  }

  [Test]
  public void AWriteBehindAnElse_StandsInBraces() {
    var source = Source(new IrIf(Bin(IrBinaryOp.Less, R(_n), I(0)), Block(Add(R(_list), I(1))), Block(Put(R(_list), R(_i), R(_n)))));
    Assert.That(source, Does.Contain("  if (n < 0) {\n    list.push_back(1);\n  } else {\n    ply_put(list, i, n);\n  }\n"));
  }

  /// <summary>Another <c>if</c> behind an <c>else</c> goes on in its line, as it did.</summary>
  [Test]
  public void AnotherIfBehindAnElse_IsAnElseIf() {
    var source = Source(new IrIf(Bin(IrBinaryOp.Less, R(_n), I(0)), Block(Add(R(_list), I(1))), Block(new IrIf(Bin(IrBinaryOp.Less, R(_i), I(0)), Block(Add(R(_list), I(2))), Block(Put(R(_list), R(_i), R(_n)))))));
    Assert.That(source, Does.Contain("  } else if (i < 0) {\n    list.push_back(2);\n  } else {\n    ply_put(list, i, n);\n  }\n"));
  }

  private static IEnumerable<TestCaseData> Others() {
    static TestCaseData Case(string name, IrIf statement) => new TestCaseData(statement).SetArgDisplayNames(name);
    var (list, index, value) = (R(_list), R(_i), R(_n));
    var (end, add, set) = (AtEnd(list, index), Add(list, value), Set(list, index, value));
    yield return Case("no else", new(end, Block(add), null));
    yield return Case("an else without a statement", new(end, Block(add), Block()));
    yield return Case("a statement more in front", new(end, Block(new IrAssign(_n, I(1)), add), Block(set)));
    yield return Case("a statement more behind", new(end, Block(add), Block(set, new IrAssign(_n, I(1)))));
    yield return Case("another comparison", new(Bin(IrBinaryOp.GreaterOrEqual, index, Count(list)), Block(add), Block(set)));
    yield return Case("the length is no length of a list", new(Bin(IrBinaryOp.Equal, index, value), Block(add), Block(set)));
    yield return Case("turned around", new(end, Block(set), Block(add)));
    yield return Case("no append", new(end, Block(set), Block(set)));
    yield return Case("no assignment", new(end, Block(add), Block(add)));
    yield return Case("another list is counted", new(AtEnd(R(_other), index), Block(add), Block(set)));
    yield return Case("another list is appended to", new(end, Block(Add(R(_other), value)), Block(set)));
    yield return Case("another list is written", new(end, Block(add), Block(Set(R(_other), index, value))));
    yield return Case("another index", new(end, Block(add), Block(Set(list, value, value))));
    yield return Case("another value", new(end, Block(add), Block(Set(list, index, index))));
    yield return Case("a value that is computed", Put(list, index, Bin(IrBinaryOp.Xor, value, I(3))));
    yield return Case("a value that may throw", Put(list, index, Op(IrCollectionOp.ListGet, IrType.I32, R(_other), I(0))));
    yield return Case("a conversion that may throw", Put(list, index, new IrConvert(IrType.U8, value, IrConversion.Trap)));
    yield return Case("a conversion of what is computed", Put(list, index, new IrConvert(IrType.F64, Bin(IrBinaryOp.Xor, value, I(3)))));
    yield return Case("an index that changes", Put(list, new IrStep(index, true, true, false), value));
    yield return Case("an index that is taken out of a list", Put(list, Op(IrCollectionOp.ListRemoveLast, IrType.I32, R(_other)), value));
    yield return Case("a list that is made", Put(new IrCall("made", _numbers, []), index, value));
  }

  [TestCaseSource(nameof(Others))]
  public void AnyOtherIf_IsNone(IrIf statement) => Assert.That(CppPut.Of(statement), Is.Null);

  [Test]
  public void TheWrite_HasTheListTheIndexAndTheAppend() {
    var write = Put(R(_list), R(_i), R(_n));
    Assert.That(CppPut.Of(write), Is.EqualTo(new CppPut(R(_list), R(_i), (IrCollection)((IrExprStmt)write.Then.Statements[0]).Expression)));
  }

  /// <summary>What only reads may stand in the call, also where it may throw.</summary>
  [Test]
  public void AListAndAnIndexThatAreRead_StandInTheCall() {
    var (rows, held) = (L("rows", IrType.List(_numbers)), new IrGlobalRef(new("g", _numbers, Op(IrCollectionOp.ListNew, _numbers))));
    IrExpr First() => Op(IrCollectionOp.ListGet, IrType.I32, R(_other), I(0));
    IrExpr Row(IrExpr index) => Op(IrCollectionOp.ListGet, _numbers, R(rows), index);
    Assert.Multiple(() => {
      Assert.That(CppPut.Of(Put(held, R(_i), R(_n)))?.List, Is.EqualTo(held));
      Assert.That(CppPut.Of(Put(Row(I(1)), R(_i), R(_n))), Is.Not.Null);
      Assert.That(CppPut.Of(Put(R(_list), Bin(IrBinaryOp.Subtract, Count(R(_other)), I(1)), R(_n))), Is.Not.Null);
      // The passes in front make the nodes of a collection anew.
      Assert.That(CppPut.Of(new(AtEnd(R(_list), First()), Block(Add(R(_list), R(_n))), Block(Set(R(_list), First(), R(_n))))), Is.Not.Null);
    });
  }

  private static IEnumerable<IrExpr> Values() => [I(1), new IrStrConst("a"), new IrNull(_numbers), R(_n), new IrConvert(IrType.BigInt, R(_n)), new IrConvert(IrType.F64, new IrConvert(IrType.U32, R(_n)))];

  [TestCaseSource(nameof(Values))]
  public void WhatIsThereAlready_IsAValue(IrExpr value) => Assert.That(CppPut.Of(Put(R(_list), R(_i), value)), Is.Not.Null);

  /// <summary>An index outside of a list is another exception there than one outside of an array.</summary>
  [TestCase("ArgumentOutOfRangeException", false)]
  [TestCase("InvalidOperationException", true)]
  public void AModuleThatTellsTheExceptionsApart_KeepsTheIf(string caught, bool isPut) {
    var source = CppEmitter.Emit(Legalize(ImportCSharp($$"""
      using System;
      using System.Collections.Generic;
      public static class Lists {
        public static int F(List<int> l, int i, int n) { try { if (i == l.Count) l.Add(n); else l[i] = n; return 0; } catch ({{caught}}) { return -1; } }
      }
      """), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.That(source, isPut ? Does.Contain("ply_put(l, i, n)") : Does.Contain("l.push_back(n)").And.Contain("ply_item(l, i) = n").And.Not.Contain("ply_put"));
  }

  /// <summary>Every index around both ends beside what the <c>if</c> does, for numbers, texts and the elements of a <c>std::vector&lt;bool&gt;</c>, which are no places.</summary>
  [Test, Category("Slow")]
  public void EveryIndex_WritesAppendsOrThrows([Values] CppStandard standard) {
    static IrFunction Of(string name, IrType type) {
      var (list, value) = (L("list", IrType.List(type)), L("value", type));
      return Function(name, IrType.Void, [list, _i, value], Put(R(list), R(_i), R(value)));
    }

    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(new("Lists", [Of("numbers", IrType.I32), Of("bytes", IrType.U8), Of("truths", IrType.Bool), Of("reals", IrType.F64)]), profile);
    Assert.That(CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.Split("  ply_put(list, i, value);"), Has.Length.EqualTo(5));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <iostream>
      #include <limits>
      #include <stdexcept>

      template <typename T, typename F>
      static int differing(F put) {
        int found = 0;
        for (int size = 0; size < 4; ++size)
          for (std::int32_t at : {std::numeric_limits<std::int32_t>::min(), -1, 0, 1, 2, 3, 4, 5, std::numeric_limits<std::int32_t>::max()}) {
            std::vector<T> list(static_cast<std::size_t>(size), T(0)), expected = list;
            const bool throws = at < 0 || at > size;
            if (at == size)
              expected.push_back(T(1));
            else if (!throws)
              expected[static_cast<std::size_t>(at)] = T(1);
            bool thrown = false;
            try {
              put(list, at, T(1));
            } catch (const std::out_of_range&) {
              thrown = true;
            }
            if (thrown != throws || list != expected)
              ++found;
          }
        return found;
      }

      int main() {
        std::cout << differing<std::int32_t>(lists::numbers) << differing<std::uint8_t>(lists::bytes) << differing<bool>(lists::truths) << differing<double>(lists::reals);
      }
      """);
    Assert.That(output, Is.EqualTo("0000"));
  }

}
