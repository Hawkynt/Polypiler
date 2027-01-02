using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The parameters that are tables of rows (#4799) are references to constants. The values are those of the C# by the
/// interpreter, which knows nothing of the writer, for each index around the bounds.
/// </summary>
[TestFixture]
public sealed class CppTableParameterTests {

  private const string Tables = """
      private static readonly uint[][] A = { new[] { 7u, 11u, 13u }, new[] { 17u, 19u, 23u } };
      private static readonly uint[][] B = { new[] { 1u, 2u, 3u }, new[] { 4u, 5u, uint.MaxValue } };

    """;

  private const string Given = $$"""
    public static class Given {
    {{Tables}}
      private static readonly byte[][][] Deep = { new[] { new byte[] { 1, 2 }, new byte[] { 3, 4 } }, new[] { new byte[] { 5, 6 }, new byte[] { 7, 255 } } };
      private static uint At(uint[][] t, int row, int i) => t[row][i];
      private static uint Through(uint[][] t, int i) => At(t, 1, i) + (uint)t.Length + (uint)t[0].Length;
      private static uint ByRow(uint[][] t, int i) { var s = 0u; for (var k = 0; k < t.Length; ++k) { var row = t[k]; s = s * 31u + row[i]; } return s; }
      private static int Plane(byte[][] t, int i) => t[1][i] * 3 + t[0][0];
      private static int Whole(byte[][][] t, int i) => Plane(t[i], 1) + t[0][i][0];
      private static uint Inside(uint[][] t, int i) => t[1][i & 1];
      public static uint One(int i) => At(A, 0, i);
      public static uint Row(int i) => At(B, i, 2);
      public static uint Two(int i) => Through(A, i) * 3u + Through(B, i);
      public static uint Rows(int i) => ByRow(A, i) ^ ByRow(B, i);
      public static int DeepRows(int i) => Whole(Deep, i);
      public static uint Known(int i) => Inside(A, i) + Inside(B, i);
      public static uint Local(int i) { uint[][] t = { new[] { 9u, 8u, 6u }, new[] { 5u, 4u, 1u } }; return At(t, 1, i); }
    }
    """;

  [Test, Category("Slow")]
  public void ATableOfRowsAFunctionIsGiven_StaysAConstant([Values] CppStandard standard) {
    var source = Check(Given, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Not.Contain("std::vector"));
      Assert.That(source, Does.Contain("static std::uint32_t at(const std::array<std::array<std::uint32_t, 3>, 2>& t, std::int32_t row, std::int32_t i)"));
      Assert.That(source, Does.Contain("static std::int32_t whole(const std::array<std::array<std::array<std::uint8_t, 2>, 2>, 2>& t, "));
      Assert.That(source, Does.Contain("static std::int32_t plane(const std::array<std::array<std::uint8_t, 2>, 2>& t, "));
      // Inside of two and of three elements: nothing to test.
      Assert.That(source, Does.Match(@"return t\[1\]\[[^\n]*i[^\n]* & 1[^\n]*\];"));
    });
  }

  /// <summary>Test design 3 and 4: another use of the parameter, and calls that do not agree.</summary>
  [TestCase("private static uint Set(uint[][] t, int i) { t[1][0] = 5u; return t[1][i]; } public static uint F(int i) => Set(A, i) + A[1][0];", TestName = "AWrittenElement")]
  [TestCase("private static uint[] Row(uint[][] t, int i) => t[i]; public static uint[] F(int i) => Row(A, i);", TestName = "AReturnedRowOfAParameter")]
  [TestCase("public sealed class Box { public uint[][] Items; public Box(uint[][] items) { this.Items = items; } } private static Box Keep(uint[][] t) => new Box(t); public static uint F(int i) => Keep(A).Items[1][i];", TestName = "AKeptTable")]
  [TestCase("private static uint Other(uint[][] t, int i) { if (i > 1) t = B; return t[1][i]; } public static uint F(int i) => Other(A, i) + Other(B, i);", TestName = "AnAssignedParameter")]
  [TestCase("private static uint Closed(uint[][] t, int i) { System.Func<int, uint> f = k => t[1][k]; return f(i); } public static uint F(int i) => Closed(A, i);", TestName = "AParameterClosedOver")]
  [TestCase("private static readonly uint[][] D = { new[] { 1u }, new[] { 2u } }; private static uint Shape(uint[][] t, int i) => t[1][i]; public static uint F(int i) => Shape(A, i) + Shape(D, i);", TestName = "TwoShapes")]
  [TestCase("private static uint Again(uint[][] t, int i) => i > 2 ? Again(t, i - 1) + t[1][0] : t[1][i]; public static uint F(int i) => Again(A, i);", TestName = "ATableGivenToItself")]
  [TestCase("private static uint Choice(uint[][] t, int i) => t[1][i]; public static uint F(int i) => Choice(i > 1 ? A : B, i);", TestName = "AChoiceOfTables")]
  [TestCase("private static System.Collections.Generic.IEnumerable<uint> Each(uint[][] t) { foreach (var x in t[1]) yield return x; } public static uint F(int i) { var s = 0u; foreach (var x in Each(A)) s = s * 3u + x; return s + (uint)i; }", TestName = "AnIterator")]
  [TestCase("private static uint First(uint[][] t) => t[0][0]; public static uint F(int i) { System.Func<uint[][], uint> f = First; return f(A) + First(A) + (uint)i; }", TestName = "AFunctionThatIsAValue")]
  public void AnotherParameter_KeepsItsArray(string members) {
    var source = Source(ImportCSharp($"public static class C {{\n{Tables}{members} }}"), CppProfile.Cpp20);
    Assert.That(source, Does.Not.Match(@"const std::array<std::array<std::uint32_t, \d>, \d>& t\b"));
  }

  /// <summary>Test design 4 and 5: a function others may call, or that is given an array as well, has a private copy.</summary>
  [Test, Category("Slow")]
  public void APublicFunction_HasAPrivateCopyForTablesOfRows([Values] CppStandard standard) {
    var source = Check($$"""
      public static class Doors {
      {{Tables}}
        public static uint At(uint[][] t, int i) => t[1][i] * 2u + t[0][0];
        private static uint Both(uint[][] t, int i) => t[1][i] ^ 5u;
        public static uint F(int i) => At(A, i) + At(B, i);
        public static uint G(int i) => Both(A, i) + Both(new[] { new[] { 1u }, new[] { 2u, (uint)i, 3u } }, i);
      }
      """, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("static std::uint32_t at_tables(const std::array<std::array<std::uint32_t, 3>, 2>& t, std::int32_t i)"));
      Assert.That(source, Does.Contain("static std::uint32_t both_tables(const std::array<std::array<std::uint32_t, 3>, 2>& t, std::int32_t i)"));
      Assert.That(source, Does.Contain("\nstd::uint32_t at(const std::vector<"));
      Assert.That(source, Does.Contain("constexpr std::array<std::array<std::uint32_t, 3>, 2> "));
    });
  }

  /// <summary>Test design 5: a private method has the reference in its class, whose header includes what it needs.</summary>
  [TestCase("private", true)]
  [TestCase("public", false)]
  [Category("Slow")]
  public void AMethod_TakesATableOfRowsWhereItIsPrivate(string visibility, bool isTable) {
    var module = Legalize(ImportCSharp($$"""
      public sealed class Box {
        private readonly int _more;
        public Box(int more) => _more = more;
        {{visibility}} int At(int[][] t, int i) => t[1][i] + _more;
        public int Get(int i) { int[][] t = { new[] { 7, 11 }, new[] { 13, 17 } }; return At(t, i); }
      }
      public static class Boxes { public static int F(int i) => new Box(i).Get(i); }
      """), CppProfile.Cpp20);
    var header = CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal));
    Assert.Multiple(() => {
      Assert.That(header.Content.Contains("at(const std::array<std::array<std::int32_t, 2>, 2>& t, ", StringComparison.Ordinal), Is.EqualTo(isTable), header.Content);
      Assert.That(header.Content.Contains("#include <array>", StringComparison.Ordinal), Is.EqualTo(isTable), header.Content);
    });
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, $"#include \"{header.Path}\"\n#include <iostream>\nint main() {{ std::cout << {System.Text.RegularExpressions.Regex.Match(header.Content, @"namespace (\w+)").Groups[1].Value}::f(1); }}\n"), Is.EqualTo("18"));
  }

}
