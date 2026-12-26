using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The checks of an element and of a reference, which g++ inlines, and the length tested with <c>empty()</c> (#3502).</summary>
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
    string Of(IrExpr length) => Text(new("M", [Function("f", IrType.Bool, [X, A], new IrReturn(isLeft ? Bin(op, length, I(0)) : Bin(op, I(0), length)))]));
    Assert.Multiple(() => {
      Assert.That(Of(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(X)])), Does.Contain($"return {list};"));
      Assert.That(Of(new IrArrayLength(R(A))), Does.Contain($"return {array};"));
    });
  }

  [Test]
  public void AnotherLengthOrNumber_StaysAComparison() {
    string Of(IrExpr condition) => Text(new("M", [Function("f", IrType.Bool, [X, S, N], new IrReturn(condition))]));
    Assert.Multiple(() => {
      Assert.That(Of(Bin(IrBinaryOp.Equal, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(X)]), I(1))), Does.Contain("static_cast<std::int32_t>(x.size()) == 1"));
      Assert.That(Of(Bin(IrBinaryOp.Equal, R(N), I(0))), Does.Contain("return n == 0;"));
      Assert.That(Of(Bin(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(S)]), I(0))), Does.Not.Contain("empty()"));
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
