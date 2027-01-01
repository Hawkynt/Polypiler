using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A length compared without a sign is <c>size()</c>, and a converted constant of 32 bits is its literal (#4428).</summary>
[TestFixture]
public sealed class CppUnsignedLengthTests {

  /// <summary>Test design 1, 2, 3 and 5: every kind of container, the length on either side, the index around its bounds.</summary>
  private const string Lengths = """
    using System;
    using System.Collections.Generic;
    public static class Lengths {
      public static int Array(int i) { var a = new byte[i + 5]; a[2] = 7; return (uint)a.Length > (uint)i ? a[2] + i : 1; }
      public static int Inside(int i) { int[] a = { 4, 5, 6 }; return (uint)(i - 1) < (uint)a.Length ? a[i - 1] : -1; }
      public static int View(int i) { ReadOnlySpan<short> v = new short[i + 5]; return (uint)v.Length >= (uint)(i * 2) ? 1 : 0; }
      public static int List(int i) { var l = new List<int> { 1, 2 }; l.Add(i); return (uint)l.Count <= (uint)i ? l[0] : l[2] + 10; }
      public static int Same(int i) { var a = new int[i + 5]; var b = new int[5]; return ((uint)a.Length == (uint)b.Length ? 1 : 0) + ((uint)a.Length != (uint)i ? 2 : 0); }
      public static int Constant(int i) { var a = new int[i + 5]; return ((uint)a.Length > 4u ? 1 : 0) + (7u < (uint)a.Length ? 2 : 0) + ((uint)a.Length > 4294967295u ? 4 : 0); }
      public static int Plain(int i) { var a = new int[i + 5]; return a.Length > i - 9 ? 1 : 0; }
      public static int Computed(int i) { var a = new int[i + 5]; return (uint)a.Length - 6u > 3u ? 1 : 0; }
    }
    """;

  [Test, Category("Slow")]
  public void ALengthWithoutASign_IsTheSize([Values] CppStandard standard) {
    var source = CppFrameArrayTests.Check(Lengths, standard);
    var body = source[source.IndexOf("std::int32_t array(", StringComparison.Ordinal)..];
    Assert.Multiple(() => {
      Assert.That(body, Does.Contain("a.size() > static_cast<std::uint32_t>(i)").And.Contain(" < a.size()").And.Contain("v.size() >= ").And.Contain("l.size() <= "), "an array, a view and a list");
      Assert.That(body, Does.Contain("a.size() == b.size()").And.Contain("a.size() != ").And.Contain("a.size() > 4u").And.Contain("7u < a.size()"));
      Assert.That(body, Does.Not.Contain("a.size() > 4294967295u").And.Contain("static_cast<std::int32_t>(a.size()) > "), "one the types decide, and a length with a sign");
      Assert.That(body, Does.Contain("(static_cast<std::uint32_t>(static_cast<std::int32_t>(a.size())) - 6u) > 3u"), "a difference wraps around in 32 bits");
    });
  }

  private static string Returned(IrExpr value) {
    var module = Legalize(new IrModule("M", [Function("f", value.Type, [], new IrReturn(value))]), CppProfile.Cpp20);
    var source = CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    var start = source.LastIndexOf("  return ", StringComparison.Ordinal) + "  return ".Length;
    return source[start..source.IndexOf(";\n", start, StringComparison.Ordinal)];
  }

  /// <summary>Test design 4: the constants at the ends of the types.</summary>
  [TestCase(IrTypeKind.I32, 0L, IrTypeKind.U32, "0u")]
  [TestCase(IrTypeKind.I32, 2147483647L, IrTypeKind.U32, "2147483647u")]
  [TestCase(IrTypeKind.I32, -1L, IrTypeKind.U32, "4294967295u")]
  [TestCase(IrTypeKind.I32, -2147483648L, IrTypeKind.U32, "2147483648u")]
  [TestCase(IrTypeKind.U32, 4294967295L, IrTypeKind.I32, "-1")]
  [TestCase(IrTypeKind.U32, 2147483648L, IrTypeKind.I32, "-2147483647 - 1")]
  [TestCase(IrTypeKind.I64, 4294967301L, IrTypeKind.U32, "5u")]
  [TestCase(IrTypeKind.U64, -1L, IrTypeKind.I32, "-1")]
  [TestCase(IrTypeKind.U8, 200L, IrTypeKind.I32, "200")]
  public void AConvertedConstant_IsItsLiteral(IrTypeKind from, long value, IrTypeKind to, string expected)
    => Assert.That(Returned(new IrConvert(Of(to), new IrConst(Of(from), value))), Is.EqualTo(expected));

  /// <summary>Test design 5: C++ has no literal of exactly these types.</summary>
  [TestCase(IrTypeKind.U8, "std::uint8_t")]
  [TestCase(IrTypeKind.I16, "std::int16_t")]
  [TestCase(IrTypeKind.U64, "std::uint64_t")]
  public void AConstantOfAnotherWidth_KeepsItsCast(IrTypeKind to, string type)
    => Assert.That(Returned(new IrConvert(Of(to), I(5))), Does.StartWith($"static_cast<{type}>("));

  /// <summary>Test design 6: a checked conversion still throws.</summary>
  [Test]
  public void ACheckedConstant_IsStillChecked()
    => Assert.That(Returned(new IrConvert(IrType.U32, I(-5), IrConversion.Trap)), Does.Not.Contain("4294967291u"));

  /// <summary>A variable without a value begins with the literal of its type, and an array is cleared with one of exactly its elements' type.</summary>
  [TestCase("uint x; if (n > 0) x = 3u; else x = 4u; return (int)x;", "  std::uint32_t x = 0u;\n")]
  [TestCase("ulong x; if (n > 0) x = 3u; else x = 4u; return (int)x;", "  std::uint64_t x = 0ULL;\n")]
  [TestCase("byte x; if (n > 0) x = 3; else x = 4; return x;", "  std::uint8_t x = 0u;\n")]
  [TestCase("var a = new byte[n]; System.Array.Clear(a); return a.Length;", "a.end(), static_cast<std::uint8_t>(0u))")]
  [TestCase("var a = new int[n]; System.Array.Clear(a); return a.Length;", "a.end(), 0)")]
  public void AValueNobodyGave_IsALiteral(string body, string expected) {
    var module = Legalize(ImportCSharp($"public static class C {{ public static int F(int n) {{ {body} }} }}"), CppProfile.Cpp20);
    Assert.That(CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(expected));
  }

  private static IrType Of(IrTypeKind kind) => kind switch {
    IrTypeKind.U8 => IrType.U8,
    IrTypeKind.I16 => IrType.I16,
    IrTypeKind.I32 => IrType.I32,
    IrTypeKind.U32 => IrType.U32,
    IrTypeKind.I64 => IrType.I64,
    _ => IrType.U64
  };

}
