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
/// The tables of a C++ program (#3351): an array of numbers that is only read is a <c>constexpr std::array</c>,
/// one with any other use stays a <c>std::vector</c>, and both give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppTableTests {

  private const string OnlyRead = """
    using System;
    public enum Kind { None, Low = 3, High = 9 }
    public static class Tables {
      private static readonly uint[] Consts = { 7u, 11u, 13u, uint.MaxValue };
      private static readonly byte[] Bytes = { 0, 128, 255 };
      private static readonly sbyte[] Signed = { -128, 0, 127 };
      private static readonly short[] Shorts = { short.MinValue, -1, short.MaxValue };
      private static readonly ulong[] Wide = { 0, ulong.MaxValue, 1ul << 63 };
      private static readonly long[] Long = { long.MinValue, -1, long.MaxValue };
      private static readonly Kind[] Kinds = { Kind.Low, Kind.High, (Kind)5 };
      private static readonly double[] Reals = { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0, double.Epsilon, 0.1 };
      private static readonly float[] Singles = { float.NaN, float.MaxValue, -0.0f, 0.1f };
      private static readonly long[] Empty = { };
      private static readonly int[] One = { 42 };
      private static readonly uint[] Viewed = { 7u, 11u, 13u };
      public static uint Constant(int i) => Consts[i];
      public static int EightBits(int i) => Bytes[i];
      public static int SignedByte(int i) => Signed[i];
      public static int SixteenBits(int i) => Shorts[i];
      public static ulong WideAt(int i) => Wide[i];
      public static long Largest(int i) => Long[i];
      public static int Member(int i) => (int)Kinds[i];
      public static long Real(int i) => BitConverter.DoubleToInt64Bits(Reals[i]) == BitConverter.DoubleToInt64Bits(double.NaN) ? 1 : BitConverter.DoubleToInt64Bits(Reals[i]);
      public static int Single(int i) => float.IsNaN(Singles[i]) ? 1 : BitConverter.SingleToInt32Bits(Singles[i]);
      public static int Lengths(int i) => Empty.Length * 10 + One.Length + One[i];
      public static int Variable(int i) { int[] t = { 1, 2, int.MinValue }; return t[i] ^ t.Length; }
      public static int Loop(int i) { int[] t = { 1, 2, 3 }; foreach (var x in t) i += x; return i; }
      public static int Copied(int i) { int[] t = { 1, 2, 3 }; var d = new int[4]; Array.Copy(t, i, d, 1, 2); return d[0] + 10 * d[1] + 100 * d[2] + 1000 * d[3]; }
      public static int CopiedConstant(int i) { var d = new int[2]; Array.Copy(One, i, d, 1, 1); return d[0] + 10 * d[1]; }
      public static int CopiedTo(int i) { int[] t = { 1, 2, 3 }; var d = new int[4]; Array.Copy(t, 0, d, i, 3); return d[0] + 10 * d[1] + 100 * d[2] + 1000 * d[3]; }
      public static int CopiedLength(int i) { int[] t = { 1, 2, 3 }; var d = new int[4]; Array.Copy(t, 0, d, 0, i); return d[0] + 10 * d[1] + 100 * d[2] + 1000 * d[3]; }
      public static int View(int i) { int[] t = { 1, 2, 3 }; ReadOnlySpan<int> v = t; return v[i] + v.Length; }
      public static int CopiedView(int i) { int[] t = { 1, 2, 3 }; ReadOnlySpan<int> v = t; var d = v.ToArray(); d[0] = 9; return d[i] + 10 * t[0]; }
      public static int CopiedSlice(int i) { int[] t = { 1, 2, 3 }; ReadOnlySpan<int> v = t; var d = v.Slice(i).ToArray(); return d.Length + 10 * d[0]; }
      public static int CopiedConstantView(int i) { var d = new ReadOnlySpan<uint>(Viewed).ToArray(); d[0] = 1u; return (int)(d[i] + Viewed[0]); }
      public static int InClosure(int i) { Func<int, int> f = x => { int[] t = { 5, 6, 7 }; return t[x]; }; return f(i) + f(0); }
    }
    """;

  private const string Changed = """
    using System;
    public static class Changed {
      private static uint[] _global = { 1u, 2u, 3u };
      private static readonly string[] Names = { "a", "bc", "def" };
      private static int Take(int[] a, int i) => a[i];
      private static int[] Give() { int[] t = { 1, 2, 3 }; return t; }
      private static Func<int, int> Make(int more) { int[] t = { 1, 2, 3 }; return x => t[x] + more; }
      public static uint Global(int i) { _global[i] += 5u; return _global[i]; }
      public static int Text(int i) => Names[i].Length;
      public static int Stored(int i) { int[] t = { 1, 2, 3 }; t[1] = 7; return t[i]; }
      public static int Stepped(int i) { int[] t = { 1, 2, 3 }; var a = t[1]++; return t[i] + a; }
      public static int Second(int i) { int[] t = { 1, 2, 3 }; var u = t; u[0] = 9; return t[i]; }
      public static int Assigned(int i) { int[] t = { 1, 2, 3 }; if (i > 0) t = new int[] { 4, 5, 6 }; return t[i]; }
      public static int Passed(int i) { int[] t = { 1, 2, 3 }; return Take(t, i) + Take(t, 0); }
      public static int Returned(int i) => Give()[i];
      public static int Captured(int i) => Make(i)(i);
      public static int Mixed(int i) { int[] t = { 1, i, 3 }; return t[i]; }
      public static int Target(int i) { int[] t = { 1, 2, 3 }; Array.Copy(new[] { 8, 9 }, 0, t, 0, 2); return t[i]; }
      public static int Written(int i) { int[] t = { 1, 2, 3 }; Span<int> v = t; v[0] = 6; return t[i]; }
    }
    """;

  /// <summary>Test design 1, 2, 4, 5 and 6: every element type, every kind of read, every index around the bounds.</summary>
  [Test, Category("Slow")]
  public void ATableThatIsOnlyRead_IsAConstantWithTheValuesOfTheInterpreter([Values] CppStandard standard) {
    var source = Check(OnlyRead, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("\nconstexpr std::array<std::uint32_t, 4> ply_c_consts = {7u, 11u, 13u, 4294967295u};\n"));
      Assert.That(source, Does.Contain("constexpr std::array<Kind, 3> ply_c_kinds = {Kind::Low, Kind::High, static_cast<Kind>(5)};\n"));
      Assert.That(source, Does.Contain("constexpr std::array<std::int64_t, 0> ply_c_empty = {};\n"));
      Assert.That(source, Does.Match(@"constexpr std::array<std::uint32_t, 3> ply_\w_viewed = \{7u, 11u, 13u\};\n"));
      Assert.That(source, Does.Contain("  static constexpr std::array<std::int32_t, 3> t = {1, 2, (-2147483647 - 1)};\n"));
      Assert.That(Lists(source), Is.Empty);
    });
  }

  /// <summary>Test design 3 and 7: any other use, and elements that are no constant numbers.</summary>
  [Test, Category("Slow")]
  public void ATableWithAnotherUse_StaysAnArrayOfItsOwn([Values] CppStandard standard) {
    var source = Check(Changed, standard);
    Assert.That(source, Does.Not.Contain("constexpr std::array"));
    Assert.That(Lists(source), Is.Not.Empty);
  }

  /// <summary>Test design 8: the variables of two functions have nothing to do with each other.</summary>
  [Test]
  public void VariablesOfOneName_AreDecidedInEachFunction() {
    var source = Source(ImportCSharp("""
      public static class Pair {
        public static int Read(int i) { int[] t = { 1, 2, 3 }; return t[i]; }
        public static int Write(int i) { int[] t = { 1, 2, 3 }; t[0] = i; return t[i]; }
      }
      """), CppProfile.Cpp20);
    Assert.That(Regex.Count(source, "constexpr std::array<std::int32_t, 3> t = "), Is.EqualTo(1));
    Assert.That(Regex.Count(source, "^  std::array<std::int32_t, 3> t = ", RegexOptions.Multiline), Is.EqualTo(1));
  }

  /// <summary>One of two variables of a name in blocks beside each other has an element that is no constant (#4395).</summary>
  [Test]
  public void VariablesOfOneName_AreTablesWhereEachIsOne() {
    static string Of(string second) => Source(ImportCSharp($$"""
      public static class Arms {
        public static int Read(int i) {
          if (i > 0) { int[] t = { 1, 2, 3 }; return t[i]; }
          else { int[] t = { 4, {{second}}, 6 }; return t[-i]; }
        }
      }
      """), CppProfile.Cpp20);
    Assert.Multiple(() => {
      Assert.That(Regex.Count(Of("5"), "constexpr std::array<std::int32_t, 3> t"), Is.EqualTo(2));
      Assert.That(Regex.Count(Of("i"), "constexpr std::array<std::int32_t, 3> t"), Is.Zero);
    });
  }

  /// <summary>Test design 1 and 3: a global of the module, which no source above makes, by its uses.</summary>
  [TestCase("read", true)]
  [TestCase("length", true)]
  [TestCase("copied", true)]
  [TestCase("stored", false)]
  [TestCase("stepped", false)]
  [TestCase("given", false)]
  [TestCase("unused", false)]
  [TestCase("initializer", false)]
  [TestCase("computed", false)]
  [Category("Slow")]
  public void AGlobal_IsATableWhereItIsOnlyRead(string use, bool isTable) {
    var array = IrType.Array(IrType.U32);
    var table = new IrGlobal("table", array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [U(3), use == "computed" ? new IrUnary(IrUnaryOp.BitNot, U(5)) : U(5)]));
    var element = new IrArrayLoad(new IrGlobalRef(table), I(1));
    var second = new IrGlobal("second", array, new IrGlobalRef(table));
    var number = new IrGlobal("number", IrType.U32, U(1));
    var other = L("other", array);
    IrStmt[] body = use switch {
      "read" or "computed" => [new IrReturn(element)],
      "length" => [new IrReturn(new IrConvert(IrType.U32, new IrArrayLength(new IrGlobalRef(table))))],
      "copied" => [
        new IrDeclare(other, new IrNewArray(array, I(3))),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [new IrGlobalRef(table), I(0), R(other), I(1), I(2)])),
        new IrReturn(new IrArrayLoad(R(other), I(2)))
      ],
      "stored" => [new IrStore(new IrGlobalRef(table), I(1), U(9)), new IrReturn(element)],
      "stepped" => [new IrReturn(new IrStep(element, true, false, false))],
      "given" => [new IrDeclare(other, new IrGlobalRef(table)), new IrReturn(new IrArrayLoad(R(other), I(1)))],
      "initializer" => [new IrReturn(new IrArrayLoad(new IrGlobalRef(second), I(1)))],
      _ => [new IrReturn(new IrGlobalRef(number))]
    };
    var module = new IrModule("Globals", [Function("f", IrType.U32, [], body)]) { Globals = use switch { "initializer" => [table, second], "unused" => [table, number], _ => [table] } };

    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("constexpr std::array<std::uint32_t, 2> ply_g_table = {3u, 5u};", StringComparison.Ordinal), Is.EqualTo(isTable), source);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"globals.hpp\"\n#include <iostream>\nint main() { std::cout << globals::f(); }\n"),
      Is.EqualTo(Convert.ToString(Eval(module, "f"), CultureInfo.InvariantCulture)));
  }

  /// <summary>Test design 1: truth values, of which no frontend of the tests makes a table.</summary>
  [Test, Category("Slow")]
  public void ATableOfTruthValues_IsAConstant([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var flags = new IrModuleConst("flags", IrType.Array(IrType.Bool), [1, 0, 1]);
    var i = L("i", IrType.I32);
    var module = new IrModule("Flags", [Function("f", IrType.Bool, [i], new IrReturn(new IrArrayLoad(new IrConstRef(flags), R(i))))]) { Constants = [flags] };

    Assert.That(Source(module, profile), Does.Contain("constexpr std::array<bool, 3> ply_c_flags = {true, false, true};\n"));
    Assert.That(CompileAndRun(module, profile, "#include \"flags.hpp\"\n#include <iostream>\nint main() { std::cout << flags::f(0) << flags::f(1) << flags::f(2); }\n"), Is.EqualTo("101"));
  }

  /// <summary>A static field is declared in the header and stays what it is, for a copy from it too.</summary>
  [Test, Category("Slow")]
  public void AStaticFieldOfAClass_StaysAnArray([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var array = IrType.Array(IrType.I32);
    var table = new IrGlobal("Table", array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [I(4), I(5)]));
    var box = new IrClassType("Box");
    box.Define([]);
    box.DefineMembers([], [], [], [table]);
    var other = L("other", array);
    var module = new IrModule("Statics", [Function("f", IrType.I32, [],
      new IrDeclare(other, new IrNewArray(array, I(2))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [new IrGlobalRef(table), I(0), R(other), I(0), I(2)])),
      new IrReturn(new IrArrayLoad(R(other), I(1))))]) { Globals = [table], Types = [box] };

    Assert.That(Source(module, profile), Does.Not.Contain("constexpr std::array").And.Contain("ply_array_copy(Box::"));
    Assert.That(CompileAndRun(module, profile, "#include \"statics.hpp\"\n#include <iostream>\nint main() { std::cout << statics::f(); }\n"), Is.EqualTo("5"));
  }

  /// <summary>The arrays of numbers the C++ makes of a list of constants when it runs.</summary>
  private static List<string> Lists(string source) => [.. Regex.Matches(source, @"std::vector<[^>]*>( \w+ = )?\{-?\d[^}]*\}").Select(match => match.Value)];

  private static string Source(IrModule module, CppProfile profile) => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Calls every public function of a source with the indices around the bounds of its tables, and gives the C++.</summary>
  private static string Check(string text, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(text), profile);
    var name = Regex.Match(text, @"static class (\w+)").Groups[1].Value.ToLowerInvariant();
    var calls = new StringBuilder();
    var expected = new List<string>();
    foreach (var function in module.Functions.Where(function => function.IsPublic))
      for (var index = -1; index <= 6; ++index) {
        calls.Append(CultureInfo.InvariantCulture, $"  show([] {{ return {name}::{Regex.Replace(function.Name, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant()}({index}); }});\n");
        expected.Add($"{Value(module, function.Name, index)}");
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>
      #include <stdexcept>

      template <typename F>
      void show(F call) {
        try {
          std::cout << +call() << '\n';
        } catch (const std::out_of_range&) {
          std::cout << "out of range\n";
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
      return "out of range";
    }
  }

}
