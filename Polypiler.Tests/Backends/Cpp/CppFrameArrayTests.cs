using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The arrays in the frame of a C++ function (#4038): one of a known, small length that never leaves its function is a
/// <c>std::array</c>, any other one stays a <c>std::vector</c>, and both give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppFrameArrayTests {

  /// <summary>Test design 1, 2, 3, 5, 6, 8 and 9: every array of these functions is one of the frame.</summary>
  private const string InFrame = """
    using System;
    using System.Buffers.Binary;
    public enum Kind { None, Low = 3, High = 9 }
    public static class Frames {
      public static uint Schedule(int i) { var w = new uint[8]; for (var k = 0; k < 8; ++k) w[k] = (uint)(k * k + i); uint[] t = { w[1], w[7], w[3] }; t[1] ^= 5u; return t[i] + w[i]; }
      public static int Bytes(int i) { var a = new byte[3]; a[1] = (byte)(i * 100); a[2]--; return a[i] + a[1] * 1000 + a[2]; }
      public static int SignedBytes(int i) { sbyte[] a = { (sbyte)i, -128, 127 }; a[2]++; return a[i] + a[2]; }
      public static int Shorts(int i) { short[] a = { (short)i, short.MinValue, 7 }; a[1]--; return a[i] ^ a[1]; }
      public static long Longs(int i) { long[] a = { i, long.MinValue, 7 }; a[1] += i; return a[i] ^ a[1]; }
      public static ulong Words(int i) { ulong[] a = { (ulong)i, ulong.MaxValue, 7 }; a[1] += 2; return a[i] ^ a[1]; }
      public static long Doubles(int i) { double[] a = { i, 0.5, -0.0 }; a[1] *= i; return BitConverter.DoubleToInt64Bits(a[i]) ^ BitConverter.DoubleToInt64Bits(a[1]); }
      public static int Floats(int i) { float[] a = { i, 0.1f, 7f }; a[1] += i; return BitConverter.SingleToInt32Bits(a[i]); }
      public static int Truths(int i) { var a = new bool[4]; a[2] = i > 0; a[3] = !a[2]; return (a[i] ? 1 : 0) + (a[2] ? 2 : 0) + (a[3] ? 4 : 0); }
      public static int Members(int i) { var a = new Kind[3]; a[1] = Kind.High; a[2] = i > 0 ? Kind.Low : Kind.None; return (int)a[i] * 10 + (int)a[2]; }
      public static int Walked(int i) { int[] a = { i, 2, 3 }; a[0] += 4; var sum = a.Length; foreach (var x in a) sum = sum * 3 + x; for (var k = 0; k < a.Length; ++k) sum ^= a[k] << k; return sum; }
      public static int Filled(int i) { var a = new int[4]; Array.Fill(a, i + 9); a[3] = 1; var b = a[i]; Array.Clear(a); return b + a[3]; }
      public static uint Endian(int i) { var a = new byte[8]; BinaryPrimitives.WriteUInt32BigEndian(a, (uint)(0x01020304 * (i + 1))); a[5] = 9; return BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(i)); }
      public static int Viewed(int i) { var a = new int[4]; Span<int> v = a; v[i] = 6; v.Slice(1, 2).Fill(5); ReadOnlySpan<int> r = a.AsSpan(1); return a[i] * 10 + r[i]; }
      public static int Blocks(int i) { var sum = 0; { int[] a = { i, 1 }; a[1] = 5; sum += a[0] + a[1]; } { int[] a = { 7, i }; a[0]++; sum += a[1] * a[0]; } return sum; }
      public static int EveryPass(int i) { var sum = 0; for (var k = 0; k < 3; ++k) { var a = new int[2]; a[0] += k + i; a[1] += a[0]; sum = sum * 10 + a[1]; } return sum; }
      public static int One(int i) { var a = new int[1]; a[0] = 4; return a[i]; }
      public static int Above(int i) { var a = new int[2]; a[1] = i; return a[2]; }
      public static int Below(int i) { var a = new int[2]; a[1] = i; var k = -1; return a[k]; }
      public static int Stack(int i) { Span<int> a = stackalloc int[4]; a[1] = i + 3; a[2]++; return a[i] + a.Length; }
      public static int StackOfElements(int i) { Span<int> a = stackalloc int[] { i, 2, 3 }; a[1] += 3; return a[i]; }
      private static Func<int, int> Make() => x => { int[] t = { x, 6, 7 }; t[1]++; return t[x]; };
      public static int InClosure(int i) => Make()(i);
    }
    """;

  /// <summary>Test design 4, 5, 6, 7 and 9: no array of these functions is one of the frame.</summary>
  private const string OnHeap = """
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] Kept; public Box(int[] a) { Kept = a; } }
    public static class Heaps {
      private static int Take(int[] a, int i) => a[i];
      private static void Raise(ref int x) => x += 3;
      private static int[] Give(int i) { var a = new int[3]; a[1] = i; return a; }
      private static Func<int, int> Make(int i) { var a = new int[3]; a[1] = i; return x => a[x]; }
      public static int Returned(int i) => Give(i)[1];
      public static int Passed(int i) { var a = new int[3]; a[1] = i; return Take(a, i); }
      public static int Second(int i) { var a = new int[3]; var b = a; b[1] = 7; return a[i]; }
      public static int Assigned(int i) { var a = new int[3]; if (i > 0) a = new int[4]; a[1] = 4; return a[i]; }
      public static int Captured(int i) => Make(i)(1);
      public static int Copied(int i) { var a = new int[3]; a[1] = i; var b = new int[3]; Array.Copy(a, 0, b, 0, 3); b[1]++; return b[1] * 10 + a[1]; }
      public static int Stored(int i) { var a = new int[3]; a[1] = i; var b = new Box(a); b.Kept[1]++; return a[1]; }
      public static int Lent(int i) { var a = new int[3]; Raise(ref a[1]); return a[i]; }
      public static int Grown(int i) { var a = new List<int> { 1, 2 }; a.Add(i); return a[i]; }
      public static int Computed(int i) { var a = new int[i + 2]; a[1] = 4; return a[i]; }
      public static int Empty(int i) { var a = new int[0]; return a.Length + i; }
      public static int TwoLengths(int i) { var sum = 0; { var a = new int[2]; a[1] = i; sum += a[1]; } { var a = new int[3]; a[2] = i; sum += a[2] * a.Length; } return sum; }
      public static int OneEscapes(int i) { var sum = 0; { var a = new int[2]; a[1] = i; sum += a[1]; } { var a = new int[2]; a[1] = i; sum += Take(a, 1); } return sum; }
      public static int Again(int i) { var a = new int[2]; a[1] = i; return i > 3 ? Again(3) + a[1] : a[1]; }
      public static int There(int i) { var a = new int[2]; a[1] = i; return i > 3 ? Back(i) + a[1] : a[1]; }
      private static int Back(int i) => There(i - 3);
      private static int Run(Func<int, int> f, int i) => f(i);
      public static int ByValue(int i) { var a = new int[2]; a[1] = i; return i > 3 ? Run(ByValue, i - 3) + a[1] : a[1]; }
      public static int AnyValue(int i) { Func<int, int> f = x => { int[] t = { x, 6, 7 }; t[1]++; return t[x]; }; return f(i) + f(0); }
      public static int StackOfLength(int i) { Span<int> a = stackalloc int[i + 2]; a[0] = 4; return a[0] + a.Length; }
      public static int StackOfNone(int i) { Span<int> a = stackalloc int[0]; return a.Length + i; }
    }
    """;

  /// <summary>What a function that is one array of <c>int</c> and one of <c>byte</c> writes of them.</summary>
  private const string Sizes = """
    using System;
    public static class Sizes {
      public static int F(int i) { var a = new int[@A]; var b = new byte[@B]; a[1] = i; b[0] = 7; return a[1] + b[0]; }
      public static int G(int i) { Span<byte> a = stackalloc byte[@A]; a[1] = 3; return a[1] + i; }
    }
    """;

  [Test, Category("Slow")]
  public void AnArrayThatNeverLeavesItsFunction_IsInTheFrame([Values] CppStandard standard) {
    var source = Check(InFrame, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("  std::array<std::uint32_t, 8> w{};\n"));
      Assert.That(source, Does.Contain("  std::array<std::uint32_t, 3> t = {w[1], w[7], w[3]};\n"));
      Assert.That(source, Does.Contain("  std::array<bool, 4> a{};\n").And.Contain("  std::array<Kind, 3> a{};\n").And.Contain("  std::array<std::int32_t, 1> a{};\n"));
      Assert.That(source, Does.Match(@"  std::array<std::int32_t, 4> ply_sa\w*\{\};\n"));
      Assert.That(source, Does.Contain("ply_at(a, 2)"), "an index outside keeps its test");
      Assert.That(Vectors(source), Is.Empty);
    });
  }

  [Test, Category("Slow")]
  public void AnArrayWithAnotherUse_StaysOnTheHeap([Values] CppStandard standard) {
    var source = Check(OnHeap, standard);
    Assert.That(source, Does.Not.Contain("std::array<"));
  }

  /// <summary>Test design 5: one page for all arrays of a function, in the order they are declared.</summary>
  [TestCase(1024, 1, "a")]
  [TestCase(1023, 4, "a b")]
  [TestCase(1023, 5, "a")]
  [TestCase(1025, 4096, "b")]
  [TestCase(4096, 4097, "s")]
  [TestCase(4097, 1, "b")]
  public void TheArraysOfAFunction_TakeAtMostOnePage(int first, int second, string inFrame) {
    var source = Source(ImportCSharp(Sizes.Replace("@A", $"{first}").Replace("@B", $"{second}")), CppProfile.Cpp20);
    var found = Regex.Matches(source, @"std::array<std::(\w+), \d+> (\w+)\{\};").Select(match => match.Groups[2].Value is ['p', ..] ? "s" : match.Groups[2].Value).ToHashSet();
    var expected = inFrame.Split(' ').ToHashSet();
    if (first <= CppFrameArrays.MaxFrameBytes)
      expected.Add("s");
    Assert.That(found, Is.EquivalentTo(expected), source);
  }

  /// <summary>Test design 6: of two arrays of one name, the second has no place left, so neither is in the frame.</summary>
  [Test]
  public void ArraysOfOneName_AreAllInTheFrameOrNone() {
    var source = Source(ImportCSharp("""
      public static class Pair {
        public static int F(int i) { var sum = 0; { var a = new int[600]; a[1] = i; sum += a[1]; } { var a = new int[600]; a[2] = i; sum += a[2]; } return sum; }
      }
      """), CppProfile.Cpp20);
    Assert.That(source, Does.Not.Contain("std::array<"));
    Assert.That(Vectors(source), Has.Count.EqualTo(2));
  }

  /// <summary>Test design 3 and 4: lists, as JavaScript's array literals are, and what no C# of the tests writes.</summary>
  [TestCase("list", true)]
  [TestCase("elements", true)]
  [TestCase("each", true)]
  [TestCase("appended", true)]
  [TestCase("part", true)]
  [TestCase("grown", false)]
  [TestCase("address", false)]
  [TestCase("bound", false)]
  [TestCase("unused", false)]
  [Category("Slow")]
  public void AList_IsInTheFrameWhereItKeepsItsLength(string use, bool isInFrame) {
    var (array, list) = (IrType.Array(IrType.I32), IrType.List(IrType.I32));
    var (n, a, b, i, x) = (L("n", IrType.I32), L("a", list), L("b", list), L("i", IrType.I32), L("x", IrType.I32));
    var numbers = new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [R(n), I(5), I(6)]);
    IrExpr made = use == "elements" ? new IrCollection(IrCollectionOp.ListOf, list, [R(n), I(5), I(6)]) : new IrCollection(IrCollectionOp.ListFromArray, list, [numbers]);
    var second = new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(a), I(1)]);
    var set = new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(a), I(1), R(n)]));
    var append = new IrFor(Bin(IrBinaryOp.Less, R(i), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(a)])),
      Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(b), new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(a), R(i)])]))),
      Block(new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1)))));
    IrStmt[] rest = use switch {
      "list" or "elements" => [set, new IrReturn(Bin(IrBinaryOp.Add, second, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(a)])))],
      "each" => [new IrForEachCollection(R(a), EnumerationMode.Live, x, null, Block(new IrAssign(n, Bin(IrBinaryOp.Add, R(n), R(x))))), new IrReturn(R(n))],
      "appended" or "part" => [
        new IrDeclare(b, new IrCollection(IrCollectionOp.ListNew, list, [])), new IrDeclare(i, I(use == "part" ? 1 : 0)), append,
        new IrReturn(Bin(IrBinaryOp.Add, new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(b), I(1)]), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(b)])))
      ],
      "bound" => [new IrReturn(Bin(IrBinaryOp.Add, second, new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrBind(a, new IrCollection(IrCollectionOp.ListFromArray, list, [numbers])), I(2)])))],
      "grown" => [new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(a), I(4)])), new IrReturn(second)],
      _ => [new IrReturn(R(n))]
    };
    var module = new IrModule("Lists", [Function("f", IrType.I32, [n], [new IrDeclare(a, made), .. rest])]);
    if (use == "address")
      module = ImportCSharp("public static class Lists { public static unsafe int F(int n) { int[] a = { n, 5, 6 }; fixed (int* p = &a[1]) *p += n; return a[1]; } }");

    Assert.That(IrVerifier.Verify(module), Is.Empty);
    module = Legalize(module, CppProfile.Cpp20);
    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("std::array<std::int32_t, 3> a = {", StringComparison.Ordinal), Is.EqualTo(isInFrame), source);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"lists.hpp\"\n#include <iostream>\nint main() { std::cout << lists::f(9); }\n"),
      Is.EqualTo(Convert.ToString(Eval(module, module.Functions[0].Name, 9), CultureInfo.InvariantCulture)));
  }

  /// <summary>The new arrays on the heap.</summary>
  private static List<string> Vectors(string source) => [.. Regex.Matches(source, @"^ +std::vector<.*$", RegexOptions.Multiline).Select(match => match.Value).Where(line => !line.Contains("return", StringComparison.Ordinal))];

  private static string Source(IrModule module, CppProfile profile) => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Calls every public function of a source with indices around the bounds of its arrays, and gives the C++.</summary>
  private static string Check(string text, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(text), profile);
    var name = Regex.Match(text, @"static class (\w+)").Groups[1].Value.ToLowerInvariant();
    var calls = new StringBuilder();
    var expected = new List<string>();
    foreach (var function in module.Functions.Where(function => function.IsPublic))
      for (var index = -1; index <= 9; ++index) {
        calls.Append(CultureInfo.InvariantCulture, $"  show(\"{function.Name} {index}\", [] {{ return {name}::{Regex.Replace(function.Name, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant()}({index}); }});\n");
        expected.Add($"{function.Name} {index}: {Value(module, function.Name, index)}");
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>
      #include <stdexcept>

      template <typename F>
      void show(const char* name, F call) {
        std::cout << name << ": ";
        try {
          std::cout << +call() << '\n';
        } catch (const std::exception&) {
          std::cout << "trap\n";
        }
      }

      int main() {
      {{calls}}}
      """, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
    return Source(module, profile);
  }

  private static string Value(IrModule module, string function, int index) {
    try {
      return Convert.ToString(Eval(module, function, index), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException) {
      return "trap";
    }
  }

}
