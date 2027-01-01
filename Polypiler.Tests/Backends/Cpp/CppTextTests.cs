using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>An expression that stands alone has no parentheses of its own (#3431).</summary>
[TestFixture]
public sealed class CppTextTests {

  [TestCase("(a + b)", "a + b")]
  [TestCase("((a))", "(a)")]
  [TestCase("(a) + (b)", "(a) + (b)")]
  [TestCase("a", "a")]
  [TestCase("(f(std::string(\")\")) + b)", "f(std::string(\")\")) + b")]
  [TestCase("(std::string(\"\\\")\"))", "std::string(\"\\\")\")")]
  [TestCase("(c == ')')", "c == ')'")]
  [TestCase("(c == '\\'')", "c == '\\''")]
  [TestCase("(static_cast<void>(x), false)", "(static_cast<void>(x), false)")]
  [TestCase("(x = y)", "x = y")]
  [TestCase("(a", "(a")]
  public void Alone_HasNoPairAroundAllOfIt(string text, string expected) => Assert.That(CppText.Alone(text), Is.EqualTo(expected));

  [TestCase("std::vector<int>(*x)", "std::vector<int>", '(', "*x")]
  [TestCase("std::vector<int>()", "std::vector<int>", '(', "")]
  [TestCase("std::vector<int>{1, f({2})}", "std::vector<int>", '{', "1, f({2})")]
  [TestCase("std::vector<char>{'}', '{'}", "std::vector<char>", '{', "'}', '{'")]
  [TestCase("std::vector<int>{1}", "std::vector<int>", '(', null)]
  [TestCase("std::vector<int>(a).size() + (b)", "std::vector<int>", '(', null)]
  [TestCase("std::vector<int>", "std::vector<int>", '(', null)]
  [TestCase("std::vector<long>(a)", "std::vector<int>", '(', null)]
  [TestCase("P{1", "P", '{', null)]
  public void Within_IsWhatAValueOfTheTypeIsMadeOf(string text, string type, char open, string? expected) => Assert.That(CppText.Within(text, type, open), Is.EqualTo(expected));

  [TestCase("(a == b)", "a == b")]
  [TestCase("(a <= b)", "a <= b")]
  [TestCase("(x = y)", "(x = y)")]
  [TestCase("(ply_at(v, 0) = y)", "(ply_at(v, 0) = y)")]
  [TestCase("(f([&]() { x = y; }) && b)", "f([&]() { x = y; }) && b")]
  [TestCase("(s == std::string(\" = \"))", "s == std::string(\" = \")")]
  [TestCase("x", "x")]
  public void ACondition_KeepsThePairOfAnAssignment(string text, string expected) => Assert.That(CppText.Condition(text), Is.EqualTo(expected));

  [TestCase("x", "!x")]
  [TestCase("ns::f(a, b)", "!ns::f(a, b)")]
  [TestCase("(a < b)", "!(a < b)")]
  [TestCase("(*p)->has_value()", "!(*p)->has_value()")]
  [TestCase("!x", "x")]
  [TestCase("!(a < b)", "(a < b)")]
  [TestCase("(p == nullptr)", "(p != nullptr)")]
  [TestCase("(f(a) != nullptr)", "(f(a) == nullptr)")]
  [TestCase("((*p) == nullptr)", "((*p) != nullptr)")]
  [TestCase("(a && p == nullptr)", "!(a && p == nullptr)")]
  [TestCase("[&]() { return x; }()", "!([&]() { return x; }())")]
  public void Not_IsWrittenOnce(string text, string expected) => Assert.That(CppText.Not(text), Is.EqualTo(expected));

  [TestCase("(a == b)", "(a != b)")]
  [TestCase("(a != b)", "(a == b)")]
  [TestCase("(a < b)", "(a >= b)")]
  [TestCase("(a >= b)", "(a < b)")]
  [TestCase("(a > b)", "(a <= b)")]
  [TestCase("(a <= b)", "(a > b)")]
  [TestCase("(a == (b < c))", "(a != (b < c))")]
  [TestCase("((a + b) > f(c, d == e))", "((a + b) <= f(c, d == e))")]
  [TestCase("(static_cast<std::int32_t>(a.size()) > 2)", "(static_cast<std::int32_t>(a.size()) <= 2)")]
  [TestCase("(at<T, 4>(v)[i] == p->x)", "(at<T, 4>(v)[i] != p->x)")]
  [TestCase("(s == std::string{\" == \"})", "(s != std::string{\" == \"})")]
  [TestCase("(s == \" < \")", "(s != \" < \")")]
  [TestCase("(a && b)", null)]
  [TestCase("(a == b == c)", null)]
  [TestCase("(f(a == b))", null)]
  [TestCase("a == b", null)]
  [TestCase("x", null)]
  public void AComparison_HasAnOppositeOne(string text, string? expected) => Assert.That(CppText.Opposite(text), Is.EqualTo(expected));

  /// <summary>What of an expression turns, by the types of its sides: a NaN is neither below nor above, and a struct in a union may have no <c>!=</c>.</summary>
  [Test]
  public void ANegatedComparison_IsTheOppositeOne_WhereNothingIsUnordered() {
    IrLocal[] Two(IrType type) => [L("a", type), L("b", type)];
    string Written(IrType type, Func<IrExpr, IrExpr, IrExpr> compare) {
      var two = Two(type);
      var module = new IrModule("M", [Function("f", IrType.Bool, two, new IrReturn(new IrUnary(IrUnaryOp.LogicalNot, compare(R(two[0]), R(two[1])))))]);
      var source = CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
      return Regex.Match(source, "return (.*);").Groups[1].Value;
    }

    Func<IrExpr, IrExpr, IrExpr> By(IrBinaryOp op) => (left, right) => new IrBinary(op, left, right);
    Assert.Multiple(() => {
      foreach (var type in new[] { IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.BigInt }) {
        Assert.That(Written(type, By(IrBinaryOp.Less)), Is.EqualTo("a >= b"), $"{type}");
        Assert.That(Written(type, By(IrBinaryOp.LessOrEqual)), Is.EqualTo("a > b"), $"{type}");
        Assert.That(Written(type, By(IrBinaryOp.Greater)), Is.EqualTo("a <= b"), $"{type}");
        Assert.That(Written(type, By(IrBinaryOp.GreaterOrEqual)), Is.EqualTo("a < b"), $"{type}");
      }

      foreach (var type in new[] { IrType.I32, IrType.F64, IrType.Bool, IrType.BigInt }) {
        Assert.That(Written(type, By(IrBinaryOp.Equal)), Is.EqualTo("a != b"), $"{type}");
        Assert.That(Written(type, By(IrBinaryOp.NotEqual)), Is.EqualTo("a == b"), $"{type}");
      }

      Assert.That(Written(IrType.F64, By(IrBinaryOp.Less)), Is.EqualTo("!(a < b)"), "a NaN");
      Assert.That(Written(IrType.F32, By(IrBinaryOp.GreaterOrEqual)), Is.EqualTo("!(a >= b)"), "a NaN");
      Assert.That(Written(IrType.Bool, By(IrBinaryOp.LogicalAnd)), Is.EqualTo("!(a && b)"));
      Assert.That(Written(IrType.String, (left, right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right])), Is.EqualTo("a != b"), "texts");
      Assert.That(Written(IrType.Array(IrType.I32), (left, right) => new IrReferenceEquals(left, right)), Is.EqualTo("a != b"), "pointers");
      Assert.That(Written(IrType.Union(IrType.I32, IrType.String), By(IrBinaryOp.Equal)), Is.EqualTo("!(a == b)"), "a union");
    });
  }

  [TestCase("data", "data.size()")]
  [TestCase("_data", "_data.size()")]
  [TestCase("::ns::data", "::ns::data.size()")]
  [TestCase("ply_deref(state)", "ply_deref(state).size()")]
  [TestCase("this->a[i + 1]", "this->a[i + 1].size()")]
  [TestCase("f(a >> b)", "f(a >> b).size()")]
  [TestCase("std::vector<std::span<const int>>{a, b}", "std::vector<std::span<const int>>{a, b}.size()")]
  [TestCase("std::string(\" ( \")", "std::string(\" ( \").size()")]
  [TestCase("(*p)", "p->size()")]
  [TestCase("*p", "p->size()")]
  [TestCase("(*ply_at(v, 0))", "ply_at(v, 0)->size()")]
  [TestCase("(*(*cell))", "(*cell)->size()")]
  [TestCase("(*p + b)", "(*p + b).size()")]
  [TestCase("(a + b)", "(a + b).size()")]
  [TestCase("(*p)->items", "(*p)->items.size()")]
  [TestCase("(a) + (b)", "((a) + (b)).size()")]
  [TestCase("a + b", "(a + b).size()")]
  [TestCase("a < b", "(a < b).size()")]
  [TestCase("[&]() { return x; }()", "([&]() { return x; }()).size()")]
  [TestCase("5", "(5).size()")]
  public void AMember_IsTakenFromANameOrACall(string text, string expected) => Assert.That(CppText.Member(text, "size()"), Is.EqualTo(expected));

  [Test]
  public void ANegationCompared_HasAPair() {
    Assert.That(CppText.Compared("!a"), Is.EqualTo("(!a)"));
    Assert.That(CppText.Compared("a"), Is.EqualTo("a"));
  }

  private static readonly IrLocal _a = L("a", IrType.I32);
  private static readonly IrLocal _b = L("b", IrType.I32);
  private static readonly IrLocal _on = L("on", IrType.Bool);
  private static readonly IrLocal _data = L("data", IrType.Array(IrType.I32));

  private static IrExpr Less => Bin(IrBinaryOp.Less, R(_a), R(_b));

  private static IrStmt Set => new IrAssign(_a, I(1));

  private static IEnumerable<TestCaseData> Places() {
    yield return new TestCaseData(new IrIf(Less, Block(Set), Block(new IrIf(Less, Block(Set), null))), "  if (a < b) {\n    a = 1;\n  } else if (a < b) {\n").SetName("{m}(if)");
    yield return new TestCaseData(new IrWhile(Less, Block(Set)), "  while (a < b) {\n").SetName("{m}(while)");
    yield return new TestCaseData(new IrDoWhile(Block(Set), Less), "  } while (a < b);\n").SetName("{m}(do)");
    yield return new TestCaseData(new IrDeclare(L("c", IrType.Bool), Less), "  [[maybe_unused]] bool c = a < b;\n").SetName("{m}(declaration)");
    yield return new TestCaseData(new IrAssign(_on, Less), "  on = a < b;\n").SetName("{m}(assignment)");
    yield return new TestCaseData(new IrStore(R(_data), Bin(IrBinaryOp.And, R(_a), R(_b)), Bin(IrBinaryOp.Or, R(_a), R(_b))), "  ply_at(data, a & b) = a | b;\n").SetName("{m}(store)");
    yield return new TestCaseData(new IrReturn(Bin(IrBinaryOp.And, R(_a), R(_b))), "  return a & b;\n").SetName("{m}(return)");
    yield return new TestCaseData(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, R(_on)), Block(Set), null), "  if (!on) {\n").SetName("{m}(not a name)");
    yield return new TestCaseData(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, Less), Block(Set), null), "  if (a >= b) {\n").SetName("{m}(the opposite comparison)");
    yield return new TestCaseData(new IrIf(Bin(IrBinaryOp.Less, I(2), new IrArrayLength(R(_data))), Block(Set), null), "  if (2 < static_cast<std::int32_t>(data.size())) {\n").SetName("{m}(length)");
  }

  [TestCaseSource(nameof(Places))]
  public void AnExpressionThatStandsAlone_HasNoPair(IrStmt statement, string expected) {
    var module = new IrModule("Places", [Function("f", IrType.I32, [_a, _b, _on, _data], statement, new IrReturn(R(_a)))]);
    foreach (var profile in AllProfiles)
      Assert.That(CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(expected));
  }

}
