using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>New arrays of a length that is never negative are the constructor of their vector (#4444); every other length is tested.</summary>
[TestFixture]
public sealed class CppNewArrayTests {

  private const string Arrays = """
    using System;
    using System.Collections.Generic;
    public static class Arrays {
      public static byte[] Copy(byte[] a) { var same = new byte[a.Length]; for (var i = 0; i < same.Length; ++i) same[i] = a[i]; return same; }
      public static int Array(int i) => Copy(new byte[(i & 7) + 1]).Length;
      public static int View(int i) { ReadOnlySpan<short> v = new short[i + 5]; var viewed = new int[v.Length]; viewed[i] = 3; return viewed[i] + viewed.Length; }
      public static int List(int i) { var l = new List<int> { 1, 2 }; l.Add(i); var listed = new int[l.Count]; listed[i] = 3; return listed[i] + listed.Length; }
      public static int Text(int i) { var s = i > 1 ? "abc" : "abcd"; var read = new int[s.Length]; read[i] = 3; return read[i] + read.Length; }
      public static int Kept(int i) { var kept = new byte[5000]; kept[i] = 4; return kept[i] + kept.Length; }
      public static int Stack(int i) { Span<int> s = stackalloc int[(i & 7) + 1]; s[i] = 9; return s[i] + s.Length; }
      public static int Tested(int i) { try { return new byte[i - 1].Length; } catch (OverflowException) { return 9; } }
      public static int Shorter(int i) { var a = new byte[i & 1]; try { return new byte[a.Length - 1].Length; } catch (OverflowException) { return 9; } }
    }
    """;

  [Test, Category("Slow")]
  public void ALengthThatIsNeverNegative_IsConstructed([Values] CppStandard standard) {
    var source = CppFrameArrayTests.Check(Arrays, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("std::vector<std::uint8_t> same(a.size());"), "of an array");
      Assert.That(source, Does.Contain("std::vector<std::int32_t> viewed(v.size());"), "of a view");
      Assert.That(source, Does.Contain("std::vector<std::int32_t> listed(l.size());"), "of a list");
      Assert.That(source, Does.Contain("std::vector<std::int32_t> read(s.size());"), "of a text");
      Assert.That(source, Does.Contain("std::vector<std::uint8_t> kept(5000);"), "a constant");
      Assert.That(source, Does.Contain("ply_sa1((i & 7) + 1);"), "a stackalloc");
      Assert.That(source, Does.Contain("ply_new_array<std::uint8_t>("), "one that may be negative");
    });
  }

  private static string Made(IrExpr length) {
    var (n, x) = (L("n", IrType.I32), L("x", IrType.Array(IrType.U8)));
    var module = new IrModule("M", [Function("f", x.Type, [n], new IrDeclare(x, new IrNewArray(x.Type, length)), new IrReturn(R(x)))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;
  }

  [TestCase(0L, true)]
  [TestCase(int.MaxValue, true)]
  [TestCase(-1L, false)]
  public void AConstant_IsConstructedFromZeroOn(long length, bool isConstructed) => Assert.That(Made(I(length)).Contains("ply_new_array"), Is.Not.EqualTo(isConstructed));

  [TestCase((uint)int.MaxValue, true)]
  [TestCase(1u << 31, false)]
  public void AConstantWithoutASign_IsConstructedBelowTheSign(uint length, bool isConstructed) => Assert.That(Made(U(length)).Contains("ply_new_array"), Is.Not.EqualTo(isConstructed));

}
