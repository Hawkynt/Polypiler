using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>New lists a counted loop appends to (#3604): given their capacity in front of the loop, where the number of elements is known to be no more than what exists.</summary>
[TestFixture]
public sealed class CppReserveTests {

  private const string OfData = "  list.reserve(data.size());\n  for (";

  private static readonly IrType _array = IrType.Array(IrType.I32);
  private static readonly IrType _numbers = IrType.List(IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _end = L("end", IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _data = L("data", _array);
  private static readonly IrLocal _other = L("other", _numbers);
  private static readonly IrLocal _list = L("list", _numbers);

  private static IrExpr New => new IrCollection(IrCollectionOp.ListNew, _numbers, []);

  private static IrStmt Append(IrLocal list, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), value]));

  /// <summary>An append that is no element of an array, which would be one <c>insert</c>.</summary>
  private static IrStmt Push => Append(_list, Bin(IrBinaryOp.Xor, R(_i), R(_n)));

  private static IrExpr Length => new IrArrayLength(R(_data));

  private static IrExpr Count(IrLocal list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]);

  private static IrExpr Smaller(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.Min, left.Type, [left, right]);

  private static IrExpr As(IrType type, IrExpr value) => new IrConvert(type, value, IrConversion.Wrap);

  private static IrStmt Up(long amount = 1) => new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(amount)));

  private static IrDeclare Start(long value = 0) => new(_i, I(value));

  private static IrFor For(IrExpr end, params IrStmt[] body) => Stepped(1, end, body);

  private static IrFor Stepped(long amount, IrExpr end, params IrStmt[] body) => new(Bin(IrBinaryOp.Less, R(_i), end), Block(body), Block(Up(amount)));

  [Test]
  public void TheLengthOfAnArray_IsReserved() {
    foreach (var profile in AllProfiles)
      Assert.That(Emitted(profile, New, Start(), For(Length, Push)), Does.Contain(OfData));
  }

  [Test]
  public void AWhile_ABlockOfItsOwn_AndTheElementsOfAnArray_AreSuchLoopsToo() {
    var tested = new IrWhile(Bin(IrBinaryOp.Less, R(_i), Length), Block(Push, Up()));
    Assert.That(Emitted(Start(), tested), Does.Contain(OfData));
    Assert.That(Emitted(Block(Start(), tested)), Does.Contain(OfData));
    var element = L("x", IrType.I32);
    var each = For(Length, new IrDeclare(element, new IrArrayLoad(R(_data), R(_i))), Append(_list, Bin(IrBinaryOp.Xor, R(element), R(_n))));
    Assert.That(Emitted(Start(), each), Does.Contain(OfData + "std::int32_t x : data)"));
  }

  private static IEnumerable<TestCaseData> Ends() {
    TestCaseData Case(string name, string size, IrExpr end, params IrStmt[] before) => new TestCaseData(size, end, before).SetArgDisplayNames(name);
    var view = L("view", IrType.ReadOnlySpan(IrType.I32));
    yield return Case("a list", "other.size()", Count(_other));
    yield return Case("a view", "view.size()", new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)]), new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [R(_data)])));
    var text = L("text", IrType.String);
    yield return Case("a string", "text.size()", new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(text)]), new IrDeclare(text, new IrStrConst("AES")));
    yield return Case("a wider integer", "data.size()", As(IrType.I64, Length));
    yield return Case("an unsigned integer", "data.size()", As(IrType.U32, Length));
    yield return Case("a floating-point number", "data.size()", new IrConvert(IrType.F64, Length));
    yield return Case("the least constant", "2", I(2));
    yield return Case("the greatest constant", "65536", I(65536));
    yield return Case("the smaller of two", "static_cast<std::size_t>(std::min<std::int32_t>(static_cast<std::int32_t>(data.size()), 16))", Smaller(Length, I(16)));
    yield return Case("a variable", "static_cast<std::size_t>(end)", R(_end), new IrDeclare(_end, Smaller(Length, Count(_other))));
    yield return Case("a variable of a variable", "static_cast<std::size_t>(end)", R(_end), new IrDeclare(L("size", IrType.I32), Length), new IrDeclare(_end, R(L("size", IrType.I32))));
  }

  [TestCaseSource(nameof(Ends))]
  public void AnEndThatExists_IsReserved(string size, IrExpr end, IrStmt[] before) {
    // A variable is the same one only by its declaration.
    if (before is [IrDeclare first, IrDeclare second])
      before = [first, second with { Initializer = R(first.Local) }];
    var counter = end.Type == IrType.I32 ? _i : L("i", end.Type);
    var loop = counter == _i ? For(end, Push) : Widened(end);
    Assert.That(Emitted([.. before, Start(), loop]), Does.Contain($"  list.reserve({size});\n  for ("));
  }

  /// <summary>A loop that compares its counter as a wider number.</summary>
  private static IrFor Widened(IrExpr end)
    => new(Bin(IrBinaryOp.Less, end.Type.IsFloat ? new IrConvert(end.Type, R(_i)) : As(end.Type, R(_i)), end), Block(Push), Block(Up()));

  /// <summary>The passes by the step and the appends of one pass.</summary>
  [Test]
  public void TheStepAndTheAppends_AreCounted() {
    Assert.That(Emitted(Start(), Stepped(4, Length, Push)), Does.Contain("  list.reserve((data.size() + 3) / 4);\n"));
    Assert.That(Emitted(Start(), Stepped(65536, Length, Push)), Does.Contain("  list.reserve((data.size() + 65535) / 65536);\n"));
    Assert.That(Emitted(Start(), Stepped(4, Length, Push, Push)), Does.Contain("  list.reserve((data.size() + 3) / 4 * 2);\n"));
    Assert.That(Emitted(Start(), For(Length, Push, Push)), Does.Contain("  list.reserve(data.size() * 2);\n"));
    Assert.That(Emitted(Start(), Stepped(4, I(10), Push, Push)), Does.Contain("  list.reserve(6);\n"));
  }

  [Test]
  public void EachNewListOfTheLoop_IsReserved() {
    var second = L("second", _numbers);
    var source = Emitted(new IrDeclare(second, New), Start(), For(Length, Push, Append(second, R(_n))));
    Assert.That(source, Does.Contain("  list.reserve(data.size());\n  second.reserve(data.size());\n  for ("));
  }

  private static IEnumerable<TestCaseData> Others() {
    TestCaseData Case(string name, params IrStmt[] statements) => new TestCaseData((object)statements).SetArgDisplayNames(name);
    IrFor Loop(IrBinaryOp op, IrExpr end, IrStmt step) => new(Bin(op, R(_i), end), Block(Push), Block(step));
    var stop = new IrIf(Bin(IrBinaryOp.Equal, R(_i), R(_n)), Block(new IrBreak()), null);
    var fresh = L("fresh", _numbers);

    yield return Case("one element", Start(), For(I(1), Push));
    yield return Case("no element", Start(), For(I(0), Push));
    yield return Case("a constant below zero", Start(), For(I(-1), Push));
    yield return Case("a great constant", Start(), For(I(65537), Push));
    yield return Case("a constant of floating point", Start(), Widened(F64(5)));
    yield return Case("a parameter", Start(), For(R(_n), Push));
    yield return Case("a sum", Start(), For(Bin(IrBinaryOp.Add, Length, I(1)), Push));
    yield return Case("the smaller of a length and a parameter", Start(), For(Smaller(Length, R(_n)), Push));
    yield return Case("the greater of two", Start(), For(new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [Length, I(4)]), Push));
    yield return Case("a length cut to 8 bits", new IrDeclare(_end, As(IrType.I32, As(IrType.I8, Length))), Start(), For(R(_end), Push));
    yield return Case("a variable without a value", new IrDeclare(_end, null), new IrAssign(_end, R(_n)), Start(), For(R(_end), Push));
    yield return Case("a variable written in between", new IrDeclare(_end, Length), new IrAssign(_end, R(_n)), Start(), For(R(_end), Push));
    yield return Case("the length of what a call gives", Start(), For(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("A"), new IrStrConst("B")])]), Push));
    yield return Case("the counter", Start(), For(R(_i), Push));
    yield return Case("another start", Start(1), For(Length, Push));
    yield return Case("a start that is a parameter", new IrDeclare(_i, R(_n)), For(Length, Push));
    yield return Case("reaches its end", Start(), Loop(IrBinaryOp.LessOrEqual, Length, Up()));
    yield return Case("steps down", Start(), Loop(IrBinaryOp.Less, Length, Up(-1)));
    yield return Case("doubles its counter", Start(), Loop(IrBinaryOp.Less, Length, new IrAssign(_i, Bin(IrBinaryOp.Multiply, R(_i), I(2)))));
    yield return Case("a great step", Start(), Stepped(65537, Length, Push));
    yield return Case("another variable is compared", Start(), new IrFor(Bin(IrBinaryOp.Less, R(_n), Length), Block(Push), Block(Up())));
    yield return Case("no comparison", Start(), new IrFor(B(true), Block(Push), Block(Up())));
    yield return Case("a break", Start(), For(Length, stop, Push));
    yield return Case("a continue", Start(), For(Length, new IrIf(Bin(IrBinaryOp.Equal, R(_i), R(_n)), Block(new IrContinue()), null), Push));
    yield return Case("a return", Start(), For(Length, new IrIf(Bin(IrBinaryOp.Equal, R(_i), R(_n)), Block(new IrReturn(R(_list))), null), Push));
    yield return Case("an append under a condition", Start(), For(Length, new IrIf(Bin(IrBinaryOp.Equal, R(_i), R(_n)), Block(Push), null)));
    yield return Case("no append", Start(), For(Length, new IrAssign(_n, R(_i))));
    yield return Case("a parameter is appended to", Start(), For(Length, Append(_other, R(_i))));
    yield return Case("the list is used in between", Append(_list, I(3)), Start(), For(Length, Push));
    yield return Case("the length of the list itself", Start(), For(Count(_list), Push));
    yield return Case("a list that has elements", new IrDeclare(fresh, new IrCollection(IrCollectionOp.ListFromArray, _numbers, [R(_data)])), Start(), For(Length, Append(fresh, R(_i))));
    yield return Case("a list made outside of the block", new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(1)), Block(Start(), For(Length, Push)), null));
    yield return Case("the list of a call", Start(), For(Length, new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrConditional(Bin(IrBinaryOp.Equal, R(_n), I(1)), R(_list), R(_other)), I(1)]))));
  }

  [TestCaseSource(nameof(Others))]
  public void AnythingElse_StaysAsItIs(IrStmt[] statements) => Assert.That(Emitted(statements), Does.Not.Contain("reserve("));

  [Test]
  public void AListAClosureShares_IsNotReserved() {
    var get = L("get", IrType.Function(IrType.I32));
    var holding = new IrDeclare(get, new IrLambda(get.Type, [_list], [], [], Block(new IrReturn(Count(_list)))));
    Assert.That(Emitted(Start(), For(Length, Push), holding), Does.Contain("push_back").And.Not.Contain("reserve("));
  }

  /// <summary>A list others may hold after the loop is a <c>std::shared_ptr</c>.</summary>
  [Test]
  public void ASharedList_IsReservedThroughItsPointer() {
    var held = L("held", _numbers);
    var function = Function("f", _numbers, [_data, _n], new IrDeclare(_list, New), Block(Start(), For(Length, Push)), new IrDeclare(held, R(_list)), Append(held, I(1)), new IrReturn(R(_list)));
    Assert.That(SourceOf(new("Lists", [function]), CppProfile.Cpp20), Does.Contain("  list->reserve(data.size());\n  for ("));
  }

  /// <summary>The buffer of an object, and what a method of its own appends to.</summary>
  [Test]
  public void TheLengthOfAField_IsReserved() {
    var module = ImportCSharp("""
      using System.Collections.Generic;

      public sealed class Buffer {
        private readonly List<byte> _bytes = new List<byte>();

        public void Feed(byte value) => this._bytes.Add(value);

        public List<byte> Turned() {
          var list = new List<byte>();
          for (int i = 0; i < this._bytes.Count; ++i)
            list.Add((byte)(this._bytes[i] ^ 0x5C));
          return list;
        }
      }

      public static class Lists {
        public static int F(byte value) {
          var buffer = new Buffer();
          buffer.Feed(value);
          return buffer.Turned()[0];
        }
      }
      """);
    Assert.That(SourceOf(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20), Does.Contain("reserve(this->bytes"));
  }

  /// <summary>Every step and number of appends gives the elements of the loop, whatever is left of the length, and has room for them.</summary>
  [Test, Category("Slow")]
  public void TheElements_AreThoseOfTheLoop([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    IrFunction Case(int step, int appends)
      => Function($"f{step}{appends}", _numbers, [_data, _n], new IrDeclare(_list, New), Block(Start(), Stepped(step, Length, [.. Enumerable.Repeat(Push, appends)])), new IrReturn(R(_list)));
    var module = Legalize(new("Lists", [Case(1, 1), Case(1, 2), Case(3, 1), Case(3, 2)]), profile);
    Assert.That(SourceOf(module, profile).Split(".reserve("), Has.Length.EqualTo(5));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <iostream>

      template <typename F>
      static void check(F call, int step, int appends) {
        for (int length = 0; length < 9; ++length) {
          std::vector<std::int32_t> expected;
          for (int i = 0; i < length; i += step)
            for (int k = 0; k < appends; ++k)
              expected.push_back(i ^ 5);
          const std::vector<std::int32_t> actual = call(std::vector<std::int32_t>(static_cast<std::size_t>(length)), 5);
          if (actual != expected || actual.capacity() != actual.size())
            std::cout << step << ' ' << appends << ' ' << length << " differs\n";
        }
      }

      int main() {
        check([](const std::vector<std::int32_t>& data, int n) { return lists::f11(data, n); }, 1, 1);
        check([](const std::vector<std::int32_t>& data, int n) { return lists::f12(data, n); }, 1, 2);
        check([](const std::vector<std::int32_t>& data, int n) { return lists::f31(data, n); }, 3, 1);
        check([](const std::vector<std::int32_t>& data, int n) { return lists::f32(data, n); }, 3, 2);
        std::cout << "checked";
      }
      """);
    Assert.That(output, Is.EqualTo("checked"));
  }

  /// <summary>An array that is <c>null</c> throws where the loop asks for its length.</summary>
  [Test, Category("Slow")]
  public void AnArrayThatIsNull_ThrowsAsTheLoopDoes() {
    var given = L("given", IrType.Bool);
    var function = Function("f", IrType.I32, [given, _n],
      new IrDeclare(_data, new IrConditional(R(given), new IrNewArray(_array, I(3)), new IrNull(_array))),
      new IrDeclare(_list, New), Block(Start(), For(Length, Push)), new IrReturn(Count(_list)));
    var profile = CppProfile.Cpp20;
    var module = Legalize(new("Lists", [function]), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("  list.reserve(ply_deref(data).size());\n"));
    var output = CompileAndRun(module, profile, """
      #include "lists.hpp"
      #include <exception>
      #include <iostream>

      int main() {
        std::cout << lists::f(true, 1);
        try {
          std::cout << lists::f(false, 1);
        } catch (const std::exception&) {
          std::cout << " thrown";
        }
      }
      """);
    Assert.That(output, Is.EqualTo("3 thrown"));
  }

  private static string Emitted(params IrStmt[] statements) => Emitted(CppProfile.Cpp20, New, statements);

  /// <summary>The C++ of a function that makes a list, does the statements and returns the list.</summary>
  private static string Emitted(CppProfile profile, IrExpr made, params IrStmt[] statements)
    => SourceOf(new("Lists", [Function("f", _numbers, [_data, _other, _n], [new IrDeclare(_list, made), .. statements, new IrReturn(R(_list))])]), profile);

  private static string SourceOf(IrModule module, CppProfile profile)
    => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

}
