using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The checks of an element and of a reference, which g++ inlines, and the length tested with <c>empty()</c> (#3502, #4436).</summary>
[TestFixture]
public sealed class CppInlinedCheckTests {

  private static readonly IrLocal A = L("a", IrType.Array(IrType.I32));

  private static readonly IrLocal X = L("x", IrType.List(IrType.I32));

  private static readonly IrLocal S = L("s", IrType.String);

  private static readonly IrLocal N = L("n", IrType.I32);

  private static string Text(IrModule module, CppProfile? profile = null)
    => CppEmitter.Emit(Legalize(module, profile ?? CppProfile.Cpp20), profile ?? CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static string Written(string body)
    => Text(ImportCSharp($$"""using System; public class Cell { public int V; public int[] Data; } public static class Snippet { public static int F(int[] a, Cell c, int n) { {{body}} } }"""));

  [TestCase("return a[n];", "inline auto ply_at(C& arr, ", "ply_throw_index();")]
  [TestCase("return c.V;", "inline const std::shared_ptr<T>& ply_nonnull(", "ply_throw_null();")]
  [TestCase("c.Data = n > 1 ? null : a; return c.Data[n];", "inline T& ply_deref(", "ply_throw_absent();")]
  public void ACheck_IsInlineAndThrowsThroughAFunction(string body, string helper, string thrown) {
    var text = Written(body);
    Assert.That(text, Does.Contain(helper).And.Contain("    " + thrown).And.Contain($"[[noreturn]] void {thrown[..^1]} {{"));
  }

  private const string Narrow = "inline auto ply_at(C& arr, std::int32_t index)";

  private const string Wide = "inline auto ply_at(C& arr, std::int64_t index)";

  /// <summary>An index of 64 bits has one test, the one of the length (#4510): of every element, however it is worked with.</summary>
  [TestCase("return a[(long)n * 3];", "return ply_at(a, n * 3LL);")]
  [TestCase("a[(long)n * 3] = 4; return n;", "ply_at(a, n * 3LL) = 4;")]
  public void AWideIndex_IsTestedOnce(string body, string text)
    => Assert.That(Written(body), Does.Contain(text).And.Contain(Wide).And.Contain("if (static_cast<std::uint64_t>(index) >= arr.size())").And.Not.Contain("ply_checked_conv").And.Not.Contain("index < 0"));

  [Test]
  public void AWideIndexOfAList_IsTestedOnce() {
    var at = new IrConvert(IrType.I32, Bin(IrBinaryOp.Multiply, new IrConvert(IrType.I64, R(N)), I64(3)), IrConversion.Trap);
    var text = Text(new("M", [Function("f", IrType.I32, [X, N], new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(X), at])))]));
    Assert.That(text, Does.Contain("return ply_at(x, n * 3LL);").And.Contain(Wide).And.Not.Contain("ply_checked_conv"));
  }

  [Test]
  public void AReferenceAtAWideIndex_IsTestedOnce()
    => Assert.That(Text(ImportCSharp("public static class Snippet { static void Two(ref int v) { v = 2; v += v; } public static int F(int[] a, int n) { Two(ref a[(long)n * 3]); return a[0]; } }")), Does.Contain("ply_at(a, n * 3LL)").And.Contain(Wide).And.Not.Contain("ply_checked_conv"));

  /// <summary>An index of 32 bits alone leaves the helper as it is; a conversion that is no index keeps its test.</summary>
  [Test]
  public void ANarrowIndex_KeepsTheHelper() => Assert.Multiple(() => {
    Assert.That(Written("return a[n];"), Does.Contain(Narrow).And.Contain("if (index < 0 || static_cast<std::size_t>(index) >= arr.size())"));
    Assert.That(Written("return a[0] + checked((int)((long)n * 3));"), Does.Contain("ply_checked_conv<std::int32_t>(").And.Contain(Narrow));
    Assert.That(Written("return a[(int)System.Math.Min((ulong)(uint)n, 5UL)];"), Does.Contain("std::min<std::uint64_t>(").And.Contain(Narrow), "a smaller bound");
  });

  /// <summary>The element at a number of 64 bits converted by a type.</summary>
  private static IrStmt At(IrType type, IrConversion contract = IrConversion.Trap) => new IrReturn(new IrArrayLoad(R(A), new IrConvert(IrType.I32, R(L("w", type)), contract)));

  private static IrModule Asking(IrClassType? type, IrStmt read)
    => new("M", [Function("f", IrType.I32, [A, L("w", IrType.I64)], type is null ? [read] : [new IrTry(Block(read), [new IrCatch(type, null, null, Block(new IrReturn(I(-5))))], null)])]);

  /// <summary>A module that asks for a class of the library is told which of the two tests failed.</summary>
  [Test]
  public void AModuleThatAsksForALibraryClass_KeepsTheConversion() => Assert.Multiple(() => {
    Assert.That(Text(Asking(IrExceptionClass.OverflowException, At(IrType.I64))), Does.Contain("ply_at(a, ply_checked_conv<std::int32_t>(w))").And.Contain(Narrow));
    Assert.That(Text(Asking(IrExceptionClass.Exception, At(IrType.I64))), Does.Contain("ply_at(a, w)").And.Contain(Wide), "any exception");
    Assert.That(Text(Asking(null, At(IrType.I64))), Does.Contain("ply_at(a, w)").And.Contain(Wide), "none");
    Assert.That(Text(Asking(null, At(IrType.I64, IrConversion.Wrap))), Does.Contain("ply_at(a, static_cast<std::int32_t>(w))").And.Contain(Narrow), "a conversion that cuts");
    Assert.That(Written("try { return a[(long)n * 3]; } catch (OverflowException) { return -5; }"), Does.Contain("ply_at(a, n * 3LL)").And.Contain(Wide), "the index of C# throws what ply_at does");
  });

  [TestCase(IrBinaryOp.Equal, true, "x.empty()", "a.empty()")]
  [TestCase(IrBinaryOp.Equal, false, "x.empty()", "a.empty()")]
  [TestCase(IrBinaryOp.NotEqual, true, "!x.empty()", "!a.empty()")]
  [TestCase(IrBinaryOp.NotEqual, false, "!x.empty()", "!a.empty()")]
  [TestCase(IrBinaryOp.Greater, true, "!x.empty()", "!a.empty()")]
  [TestCase(IrBinaryOp.Less, false, "!x.empty()", "!a.empty()")]
  [TestCase(IrBinaryOp.Less, true, "static_cast<std::int32_t>(x.size()) < 0", "static_cast<std::int32_t>(a.size()) < 0")]
  [TestCase(IrBinaryOp.Greater, false, "0 > static_cast<std::int32_t>(x.size())", "0 > static_cast<std::int32_t>(a.size())")]
  [TestCase(IrBinaryOp.GreaterOrEqual, true, "static_cast<std::int32_t>(x.size()) >= 0", "static_cast<std::int32_t>(a.size()) >= 0")]
  public void ALengthComparedWithZero_IsEmpty(IrBinaryOp op, bool isLeft, string list, string array) {
    string Of(IrExpr length) => Text(new("M", [Function("f", IrType.Bool, [X, A, S], new IrReturn(isLeft ? Bin(op, length, I(0)) : Bin(op, I(0), length)))]));
    Assert.Multiple(() => {
      Assert.That(Of(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(X)])), Does.Contain($"return {list};"));
      Assert.That(Of(new IrArrayLength(R(A))), Does.Contain($"return {array};"));
      Assert.That(Of(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(S)])), Does.Contain($"return {array.Replace("a.", "s.", StringComparison.Ordinal)};"), "a text (#4436)");
    });
  }

  /// <summary>Test design of #4436, 1, 2 and 6: the operands are numbers of 32 bits without a sign.</summary>
  [TestCase("(uint)a.Length == 0u", "a.empty()")]
  [TestCase("0u == (uint)a.Length", "a.empty()")]
  [TestCase("(uint)a.Length != 0u", "!a.empty()")]
  [TestCase("0u != (uint)a.Length", "!a.empty()")]
  [TestCase("(uint)a.Length > 0u", "!a.empty()")]
  [TestCase("0u < (uint)a.Length", "!a.empty()")]
  [TestCase("(uint)s.Length > 0u", "!s.empty()")]
  [TestCase("(uint)s.Length > 4u", "s.size() > 4u")]
  [TestCase("(uint)a.Length > 1u", "a.size() > 1u")]
  [TestCase("(uint)a.Length - 1u > 0u", "(static_cast<std::uint32_t>(static_cast<std::int32_t>(a.size())) - 1u) > 0u")]
  [TestCase("(uint)n > 0u", "static_cast<std::uint32_t>(n) > 0u")]
  [TestCase("(uint)n == (uint)a.Length", "static_cast<std::uint32_t>(n) == a.size()")]
  public void ALengthWithoutASignComparedWithZero_IsEmpty(string condition, string expected)
    => Assert.That(Text(ImportCSharp($"public static class Snippet {{ public static bool F(int[] a, string s, int n) => {condition}; }}")), Does.Contain($"return {expected};"));

  /// <summary>Test design of #4436, 5: a text that may be <see langword="null"/>.</summary>
  [Test, Category("Slow")]
  public void ALengthOfATextThatMayBeNull_IsStillChecked([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(S)]);
    var text = new IrConditional(Bin(IrBinaryOp.Greater, R(N), I(2)), new IrNull(IrType.String), new IrConditional(Bin(IrBinaryOp.Greater, R(N), I(1)), new IrStrConst("ab"), new IrStrConst("")));
    var sum = Bin(IrBinaryOp.Add, new IrConditional(Bin(IrBinaryOp.Equal, length, I(0)), I(1), I(2)),
      new IrConditional(Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, length), new IrConst(IrType.U32, 0)), I(10), I(20)));
    var module = Legalize(new IrModule("M", [Function("f", IrType.I32, [N], [new IrDeclare(S, text), new IrReturn(sum)])]), profile);
    var output = CompileAndRun(module, profile, """
      #include "m.hpp"
      #include <iostream>
      #include <stdexcept>
      int main() {
        for (int n = 1; n < 4; ++n)
          try {
            std::cout << m::f(n) << ' ';
          } catch (const std::exception&) {
            std::cout << "null";
          }
      }
      """);
    Assert.Multiple(() => {
      Assert.That(output, Is.EqualTo("21 12 null"));
      Assert.That(Text(module, profile), Does.Contain("empty()").And.Not.Contain("size()) == 0"));
    });
  }

  [Test]
  public void AnotherLengthOrNumber_StaysAComparison() {
    string Of(IrExpr condition) => Text(new("M", [Function("f", IrType.Bool, [X, S, N], new IrReturn(condition))]));
    Assert.Multiple(() => {
      Assert.That(Of(Bin(IrBinaryOp.Equal, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(X)]), I(1))), Does.Contain("static_cast<std::int32_t>(x.size()) == 1"));
      Assert.That(Of(Bin(IrBinaryOp.Equal, R(N), I(0))), Does.Contain("return n == 0;"));
      Assert.That(Of(Bin(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(S)]), I(1))), Does.Contain("static_cast<std::int32_t>(s.size()) == 1"));
    });
  }

  [Test]
  public void AView_HasEmptyInEveryProfile() {
    var view = L("v", IrType.Span(IrType.U8));
    var module = new IrModule("M", [Function("f", IrType.Bool, [view], new IrReturn(Bin(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)]), I(0))))]);
    Assert.Multiple(() => {
      foreach (var profile in AllProfiles)
        Assert.That(Text(module, profile), Does.Contain("return v.empty();"));
      Assert.That(string.Concat(CppEmitter.Emit(Legalize(module, CppProfile.Cpp17), CppProfile.Cpp17).Select(file => file.Content)), Does.Contain("bool empty() const"));
    });
  }

}
