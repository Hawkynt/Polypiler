using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Loops that move consecutive elements of a list to the end of another (#3610): one <c>ply_list_take</c>.</summary>
[TestFixture]
public sealed class CppListTakeTests {

  private const string Taken = "  ply_list_take(taken, data, from, n);\n";

  private static readonly IrType _numbers = IrType.List(IrType.I32);
  private static readonly IrLocal _data = L("data", _numbers);
  private static readonly IrLocal _taken = L("taken", _numbers);
  private static readonly IrLocal _from = L("from", IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);

  private static IrStmt Op(IrCollectionOp op, params IrExpr[] arguments) => new IrExprStmt(new IrCollection(op, IrType.Void, arguments));

  private static IrExpr At(IrLocal list, IrExpr index) => new IrCollection(IrCollectionOp.ListGet, list.Type.Element!, [R(list), index]);

  private static IrStmt Add(IrLocal list, IrExpr value) => Op(IrCollectionOp.ListAdd, R(list), value);

  private static IrStmt Remove(IrLocal list, IrExpr index) => Op(IrCollectionOp.ListRemoveAt, R(list), index);

  private static IrStmt Down(long amount = 1) => new IrAssign(_k, Bin(IrBinaryOp.Subtract, R(_k), I(amount)));

  private static IrDeclare Start => new(_k, R(_n));

  private static IrWhile While(params IrStmt[] body) => new(Bin(IrBinaryOp.Greater, R(_k), I(0)), Block(body));

  private static IrWhile Loop(IrExpr index) => While(Add(_taken, At(_data, index)), Remove(_data, index), Down());

  [Test]
  public void ARange_IsTakenAtOnce() {
    foreach (var profile in AllProfiles)
      Assert.That(SourceOf(new("Lists", [Case(_numbers, Start, Loop(R(_from)))]), profile), Does.Contain(Taken).And.Not.Contain("while ("));
    Assert.That(Emitted(Start, Loop(I(0))), Does.Contain("  ply_list_take(taken, data, 0, n);\n"));
    Assert.That(Emitted(Start, new IrFor(Bin(IrBinaryOp.Greater, R(_k), I(0)), Block(Add(_taken, At(_data, I(0))), Remove(_data, I(0))), Block(Down()))), Does.Contain("  ply_list_take(taken, data, 0, n);\n"));
  }

  /// <summary>A counter with a statement between it and its loop, one that starts with an expression, and one without a value.</summary>
  [Test]
  public void TheCounter_IsTheNumberOfElements() {
    Assert.That(Emitted(Start, Add(_taken, I(5)), Loop(R(_from))), Does.Contain("  std::int32_t k = n;\n").And.Contain("  ply_list_take(taken, data, from, k);\n"));
    Assert.That(Emitted(new IrDeclare(_k, Bin(IrBinaryOp.And, R(_n), I(3))), Loop(R(_from))), Does.Contain("  ply_list_take(taken, data, from, n & 3);\n"));
    Assert.That(Emitted(new IrDeclare(_k, new IrStep(R(_n), false, true, false)), Loop(R(_from))), Does.Not.Contain("ply_list_take("), "a start with an effect");
  }

  [Test]
  public void TheSpliceOfJavaScript_IsTakenAtOnce() {
    var module = JavaScriptFrontend.Import("m.js", "export function f(n) { const a = []; for (let i = 0; i < (n | 0); i++) a.push(i); const b = a.splice(0, 8); return b.length * 100 + a.length; }").Module!;
    var source = SourceOf(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20);
    Assert.That(source, Does.Contain("  ply_list_take(r, l, i, k);\n").And.Not.Contain("while ("));
  }

  private static IEnumerable<TestCaseData> Others() {
    TestCaseData Case(string name, params IrStmt[] statements) => new TestCaseData((object)statements).SetArgDisplayNames(name);
    var (add, remove) = (Add(_taken, At(_data, R(_from))), Remove(_data, R(_from)));
    IrWhile Compared(IrExpr condition) => new(condition, Block(add, remove, Down()));
    var other = L("other", _numbers);

    yield return Case("the counter is read later", Start, Loop(R(_from)), Add(_taken, R(_k)));
    yield return Case("the counter is a parameter", new IrWhile(Bin(IrBinaryOp.Greater, R(_n), I(0)), Block(add, remove, new IrAssign(_n, Bin(IrBinaryOp.Subtract, R(_n), I(1))))));
    yield return Case("steps by 2", Start, While(add, remove, Down(2)));
    yield return Case("steps up", Start, While(add, remove, Down(-1)));
    yield return Case("no step", Start, While(add, remove));
    yield return Case("reaches zero", Start, Compared(Bin(IrBinaryOp.GreaterOrEqual, R(_k), I(0))));
    yield return Case("another end", Start, Compared(Bin(IrBinaryOp.Greater, R(_k), I(1))));
    yield return Case("another variable is compared", Start, Compared(Bin(IrBinaryOp.Greater, R(_n), I(0))));
    yield return Case("the counter is the index", Start, Loop(R(_k)));
    yield return Case("the index is computed", Start, Loop(Bin(IrBinaryOp.And, R(_from), I(1))));
    yield return Case("another index is removed", Start, While(add, Remove(_data, I(0)), Down()));
    yield return Case("another list is removed from", Start, While(add, Remove(_taken, R(_from)), Down()));
    yield return Case("the list itself", Start, While(Add(_data, At(_data, R(_from))), remove, Down()));
    yield return Case("the element is changed", Start, While(Add(_taken, Bin(IrBinaryOp.Xor, At(_data, R(_from)), I(1))), remove, Down()));
    yield return Case("removed first", Start, While(remove, add, Down()));
    yield return Case("another statement", Start, While(add, remove, Add(_taken, I(1)), Down()));
    yield return Case("no removal", Start, While(add, Down()));
    yield return Case("a list that is computed", new IrDeclare(other, R(_data)), Start, While(Op(IrCollectionOp.ListAdd, new IrConditional(Bin(IrBinaryOp.Equal, R(_n), I(1)), R(_taken), R(other)), At(_data, R(_from))), remove, Down()));
  }

  [TestCaseSource(nameof(Others))]
  public void ALoopThatDoesMore_StaysALoop(IrStmt[] statements) => Assert.That(Emitted(statements), Does.Not.Contain("ply_list_take("));

  [Test]
  public void ACounterThatIsWiderOrShared_KeepsItsLoop() {
    var wide = L("wide", IrType.I64);
    var loop = new IrWhile(Bin(IrBinaryOp.Greater, R(wide), I64(0)), Block(Add(_taken, At(_data, I(0))), Remove(_data, I(0)), new IrAssign(wide, Bin(IrBinaryOp.Subtract, R(wide), I64(1)))));
    Assert.That(Emitted(new IrDeclare(wide, new IrConvert(IrType.I64, R(_n))), loop), Does.Not.Contain("ply_list_take("));

    var get = L("get", IrType.Function(IrType.I32));
    var holding = new IrDeclare(get, new IrLambda(get.Type, [_k], [], [], Block(new IrReturn(R(_k)))));
    Assert.That(Emitted(Start, holding, Loop(R(_from))), Does.Not.Contain("ply_list_take("));
  }

  private static IEnumerable<IrType> Elements() => [IrType.U8, IrType.F64, IrType.Bool, IrType.String, IrType.BigInt, IrType.Array(IrType.I32)];

  /// <summary>Elements of every kind, those of a <c>std::vector&lt;bool&gt;</c> among them, which are no places.</summary>
  [Test, Category("Slow")]
  public void EveryElement_IsTaken([ValueSource(nameof(Elements))] IrType type) {
    var list = IrType.List(type);
    var (data, taken) = (L("data", list), L("taken", list));
    var function = Function("f", IrType.I32, [data], new IrDeclare(taken, new IrCollection(IrCollectionOp.ListNew, list, [])), new IrDeclare(_k, I(2)),
      While(Add(taken, At(data, I(1))), Remove(data, I(1)), Down()),
      new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Count(taken), I(10)), Count(data))));
    var profile = CppProfile.Cpp20;
    var module = Legalize(new("Lists", [function]), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("ply_list_take("));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <iostream>
      #include <memory>
      #include <type_traits>

      template <typename L>
      static int run(std::int32_t (*call)(L)) {
        std::remove_cv_t<std::remove_reference_t<L>> data(3);
        return call(data);
      }

      int main() {
        std::cout << run(lists::f);
      }
      """);
    Assert.That(output, Is.EqualTo("21"));
  }

  /// <summary>Ranges on, inside and outside the list, beside the plain loop.</summary>
  [Test, Category("Slow")]
  public void Ranges_AreTakenAsTheLoopDoes([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(new("Lists", [Function("f", IrType.Void, [_taken, _data, _from, _n], Start, Loop(R(_from)))]), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("ply_list_take("));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <iostream>
      #include <limits>
      #include <stdexcept>

      static void plain(std::vector<std::int32_t>& taken, std::vector<std::int32_t>& data, std::int32_t from, std::int32_t n) {
        for (; n > 0; --n) {
          taken.push_back(data.at(static_cast<std::size_t>(from)));
          data.erase(data.begin() + from);
        }
      }

      template <typename F>
      static bool throws(F call) {
        try {
          call();
        } catch (const std::out_of_range&) {
          return true;
        }
        return false;
      }

      int main() {
        constexpr std::int32_t least = std::numeric_limits<std::int32_t>::min(), most = std::numeric_limits<std::int32_t>::max();
        int checked = 0;
        for (std::int32_t from : {least, -1, 0, 1, 2, 3, 4, most})
          for (std::int32_t n : {least, -1, 0, 1, 2, 3, 4, most}) {
            std::vector<std::int32_t> a{9}, b{4, 5, 6}, c{9}, d{4, 5, 6};
            const bool expected = throws([&] { plain(a, b, from, n); });
            if (throws([&] { lists::f(c, d, from, n); }) != expected || a != c || b != d)
              std::cout << from << ' ' << n << " differs\n";
            if (n < 5) {
              std::vector<std::int32_t> e{4, 5, 6}, f{4, 5, 6};
              const bool same = throws([&] { plain(e, e, from, n); });
              if (throws([&] { lists::f(f, f, from, n); }) != same || e != f)
                std::cout << from << ' ' << n << " differs in one list\n";
            }
            ++checked;
          }
        std::cout << checked;
      }
      """);
    Assert.That(output, Is.EqualTo("64"));
  }

  /// <summary>A list that is <c>null</c> is touched by a pass only.</summary>
  [Test, Category("Slow")]
  public void AListThatIsNull_ThrowsOnlyWithAPass() {
    var given = L("given", IrType.Bool);
    var function = Function("f", IrType.I32, [given, _n],
      new IrDeclare(_data, new IrConditional(R(given), new IrCollection(IrCollectionOp.ListOf, _numbers, [I(7), I(8)]), new IrNull(_numbers))),
      new IrDeclare(_taken, new IrCollection(IrCollectionOp.ListNew, _numbers, [])), Start, Loop(I(0)), new IrReturn(Count(_taken)));
    var profile = CppProfile.Cpp20;
    var module = Legalize(new("Lists", [function]), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("  if (n > 0)\n    ply_list_take("));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <exception>
      #include <iostream>

      int main() {
        std::cout << lists::f(true, 2) << lists::f(true, 0) << lists::f(false, 0);
        try {
          std::cout << lists::f(false, 1);
        } catch (const std::exception&) {
          std::cout << " thrown";
        }
      }
      """);
    Assert.That(output, Is.EqualTo("200 thrown"));
  }

  private static IrExpr Count(IrLocal list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]);

  private static IrFunction Case(IrType result, params IrStmt[] statements)
    => Function("f", result, [_data, _from, _n], [new IrDeclare(_taken, new IrCollection(IrCollectionOp.ListNew, _numbers, [])), .. statements, new IrReturn(R(_taken))]);

  private static string Emitted(params IrStmt[] statements) => SourceOf(new("Lists", [Case(_numbers, statements)]), CppProfile.Cpp20);

  private static string SourceOf(IrModule module, CppProfile profile)
    => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

}
