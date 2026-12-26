using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// ECMA-262's <c>ToInt32</c>, <c>ToUint32</c>, <c>Math.round</c> and <c>parseInt</c> in C++ (#3204): the
/// forms, and the values of node from the interpreter and from g++ in C++17, C++20 and C++23.
/// </summary>
[TestFixture]
public sealed class CppEcmaNumberTests {

  private const string Script = """
    /** @param {number} x @returns {number} */
    export function int32(x) { return x | 0; }

    /** @param {number} x @returns {number} */
    export function uint32(x) { return x >>> 0; }

    /** @param {number} x @returns {number} */
    export function round(x) { return Math.round(x); }

    /** @param {string} s @returns {number} */
    export function parse(s) { return parseInt(s); }
    """;

  /// <summary>
  /// The function, the text or the bits of the number it is given, the radix (0: none is given) and the
  /// bits of the number node gave (<c>nan</c> for any NaN), recorded by node.
  /// </summary>
  private static readonly (string Function, string Argument, int Radix, string Value)[] _cases = [
    ("int32", "0000000000000000", 0, "0000000000000000"),
    ("int32", "8000000000000000", 0, "0000000000000000"),
    ("int32", "3fe0000000000000", 0, "0000000000000000"),
    ("int32", "bfe0000000000000", 0, "0000000000000000"),
    ("int32", "3ffe666666666666", 0, "3ff0000000000000"),
    ("int32", "bffe666666666666", 0, "bff0000000000000"),
    ("int32", "41dfffffffc00000", 0, "41dfffffffc00000"),
    ("int32", "41e0000000000000", 0, "c1e0000000000000"),
    ("int32", "c1e0000000000000", 0, "c1e0000000000000"),
    ("int32", "c1e0000000200000", 0, "41dfffffffc00000"),
    ("int32", "41efffffffe00000", 0, "bff0000000000000"),
    ("int32", "41f0000000000000", 0, "0000000000000000"),
    ("int32", "41f0000000100000", 0, "3ff0000000000000"),
    ("int32", "c1f0000000100000", 0, "bff0000000000000"),
    ("int32", "4340000000000000", 0, "0000000000000000"),
    ("int32", "433fffffffffffff", 0, "bff0000000000000"),
    ("int32", "43e0000000000000", 0, "0000000000000000"),
    ("int32", "c3e0000000000000", 0, "0000000000000000"),
    ("int32", "43e0000000000001", 0, "40a0000000000000"),
    ("int32", "c3e0000000000001", 0, "c0a0000000000000"),
    ("int32", "43dfffffffffffff", 0, "c090000000000000"),
    ("int32", "43f0000000000001", 0, "40b0000000000000"),
    ("int32", "4530000000000000", 0, "0000000000000000"),
    ("int32", "4520000000000001", 0, "c1e0000000000000"),
    ("int32", "c520000000000001", 0, "c1e0000000000000"),
    ("int32", "7fefffffffffffff", 0, "0000000000000000"),
    ("int32", "0000000000000001", 0, "0000000000000000"),
    ("int32", "7ff8000000000000", 0, "0000000000000000"),
    ("int32", "7ff0000000000000", 0, "0000000000000000"),
    ("int32", "fff0000000000000", 0, "0000000000000000"),
    ("uint32", "0000000000000000", 0, "0000000000000000"),
    ("uint32", "8000000000000000", 0, "0000000000000000"),
    ("uint32", "3fe0000000000000", 0, "0000000000000000"),
    ("uint32", "bfe0000000000000", 0, "0000000000000000"),
    ("uint32", "3ffe666666666666", 0, "3ff0000000000000"),
    ("uint32", "bffe666666666666", 0, "41efffffffe00000"),
    ("uint32", "41dfffffffc00000", 0, "41dfffffffc00000"),
    ("uint32", "41e0000000000000", 0, "41e0000000000000"),
    ("uint32", "c1e0000000000000", 0, "41e0000000000000"),
    ("uint32", "c1e0000000200000", 0, "41dfffffffc00000"),
    ("uint32", "41efffffffe00000", 0, "41efffffffe00000"),
    ("uint32", "41f0000000000000", 0, "0000000000000000"),
    ("uint32", "41f0000000100000", 0, "3ff0000000000000"),
    ("uint32", "c1f0000000100000", 0, "41efffffffe00000"),
    ("uint32", "4340000000000000", 0, "0000000000000000"),
    ("uint32", "433fffffffffffff", 0, "41efffffffe00000"),
    ("uint32", "43e0000000000000", 0, "0000000000000000"),
    ("uint32", "c3e0000000000000", 0, "0000000000000000"),
    ("uint32", "43e0000000000001", 0, "40a0000000000000"),
    ("uint32", "c3e0000000000001", 0, "41efffff00000000"),
    ("uint32", "43dfffffffffffff", 0, "41efffff80000000"),
    ("uint32", "43f0000000000001", 0, "40b0000000000000"),
    ("uint32", "4530000000000000", 0, "0000000000000000"),
    ("uint32", "4520000000000001", 0, "41e0000000000000"),
    ("uint32", "c520000000000001", 0, "41e0000000000000"),
    ("uint32", "7fefffffffffffff", 0, "0000000000000000"),
    ("uint32", "0000000000000001", 0, "0000000000000000"),
    ("uint32", "7ff8000000000000", 0, "0000000000000000"),
    ("uint32", "7ff0000000000000", 0, "0000000000000000"),
    ("uint32", "fff0000000000000", 0, "0000000000000000"),
    ("round", "0000000000000000", 0, "0000000000000000"),
    ("round", "8000000000000000", 0, "8000000000000000"),
    ("round", "3fe0000000000000", 0, "3ff0000000000000"),
    ("round", "bfe0000000000000", 0, "8000000000000000"),
    ("round", "3fdfffffffffffff", 0, "0000000000000000"),
    ("round", "bfdfffffffffffff", 0, "8000000000000000"),
    ("round", "bfc999999999999a", 0, "8000000000000000"),
    ("round", "3ff8000000000000", 0, "4000000000000000"),
    ("round", "bff8000000000000", 0, "bff0000000000000"),
    ("round", "4004000000000000", 0, "4008000000000000"),
    ("round", "c004000000000000", 0, "c000000000000000"),
    ("round", "c004000000000001", 0, "c008000000000000"),
    ("round", "432fffffffffffff", 0, "4330000000000000"),
    ("round", "c32fffffffffffff", 0, "c32ffffffffffffe"),
    ("round", "4330000000000001", 0, "4330000000000001"),
    ("round", "c330000000000001", 0, "c330000000000001"),
    ("round", "7fefffffffffffff", 0, "7fefffffffffffff"),
    ("round", "7ff8000000000000", 0, "nan"),
    ("round", "7ff0000000000000", 0, "7ff0000000000000"),
    ("round", "fff0000000000000", 0, "fff0000000000000"),
    ("parse", "", 0, "nan"),
    ("parse", "-", 0, "nan"),
    ("parse", "0", 0, "0000000000000000"),
    ("parse", "-0", 0, "8000000000000000"),
    ("parse", "42", 0, "4045000000000000"),
    ("parse", "+42", 0, "4045000000000000"),
    ("parse", "-42abc", 0, "c045000000000000"),
    ("parse", "abc", 0, "nan"),
    ("parse", "0x", 0, "nan"),
    ("parse", "0xfF", 0, "406fe00000000000"),
    ("parse", "-0X10", 0, "c030000000000000"),
    ("parse", "08", 0, "4020000000000000"),
    ("parse", "1e3", 0, "3ff0000000000000"),
    ("parse", "12.9", 0, "4028000000000000"),
    ("parse", "+-1", 0, "nan"),
    ("parse", "\u0009\u000a\u000b\u000c\u000d \u00a07", 0, "401c000000000000"),
    ("parse", "\u00857", 0, "nan"),
    ("parse", "7 ", 0, "401c000000000000"),
    ("parse", "9999999999", 0, "4202a05f1ff80000"),
    ("parse", "10000000000", 0, "4202a05f20000000"),
    ("parse", "9007199254740993", 0, "4340000000000000"),
    ("parse", "18446744073709551616", 10, "43f0000000000000"),
    ("parse", "1" + new string('0', 400), 0, "7ff0000000000000"),
    ("parse", "ff", 16, "406fe00000000000"),
    ("parse", "0xff", 16, "406fe00000000000"),
    ("parse", "0xff", 10, "0000000000000000"),
    ("parse", "0xff", 36, "40e5276000000000"),
    ("parse", "zz", 36, "40943c0000000000"),
    ("parse", "Zz", 36, "40943c0000000000"),
    ("parse", "zz", 35, "nan"),
    ("parse", "101", 2, "4014000000000000"),
    ("parse", "102", 2, "4000000000000000"),
    ("parse", "2", 2, "nan"),
    ("parse", "777", 8, "407ff00000000000"),
    ("parse", "vv", 32, "408ff80000000000"),
    ("parse", "33", 4, "402e000000000000"),
    ("parse", "11", -1, "nan"),
    ("parse", "11", 1, "nan"),
    ("parse", "11", 2, "4008000000000000"),
    ("parse", "11", 36, "4042800000000000"),
    ("parse", "11", 37, "nan"),
    ("parse", "11", 3, "4010000000000000"),
    ("parse", "g", 16, "nan"),
    ("parse", "@", 16, "nan"),
    ("parse", "[", 36, "nan"),
    ("parse", "{", 36, "nan"),
    ("parse", "/", 10, "nan"),
    ("parse", ":", 10, "nan"),
    ("parse", "100000000000000000000000000000000000000000000000000001", 2, "4340000000000000"),
    ("parse", "1000000000000000000000000000000000000000000000000000001", 2, "4350000000000000"),
    ("parse", "1000000000000000000000000000000000000000000000000000011", 2, "4350000000000001"),
    ("parse", "1000000000000000000000000000000000000000000000000000001000000000000000000000000000000000000000000000000000000000000000000000000000000001", 2, "4860000000000000"),
    ("parse", "100000000000000000000000000000000000000000000000000000100000000000000000000000000000000000000000000000000000000000000000000000000000000", 2, "4850000000000000"),
    ("parse", "20000000000001", 16, "4340000000000000"),
    ("parse", "20000000000003", 16, "4340000000000002"),
    ("parse", "200000000000010000000001", 16, "45c0000000000001"),
    ("parse", "10000000000000000", 16, "43f0000000000000"),
    ("parse", new string('f', 300), 16, "7ff0000000000000"),
    ("parse", "0000000000zzzzzzzzzzzzzzzzzz", 36, "45c0a9f2345c8e37"),
    ("parse", "-2101201021012010210120102101201", 3, "c2fc0d12d1d848c0"),
    ("parse", "00000000000000000000", 7, "0000000000000000"),
    ("parse", "00000000000012", 7, "4022000000000000")
  ];

  /// <summary>The functions of <see cref="Script"/>, and <c>parseIn(s, radix)</c> with a radix known only at run time, which the frontend takes as a literal alone.</summary>
  private static IrModule Module() {
    var imported = JavaScriptFrontend.Import("numbers.js", Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    var text = L("s", IrType.String);
    var radix = L("radix", IrType.I32);
    return imported.Module! with {
      Functions = [.. imported.Module.Functions, Function("parseIn", IrType.F64, [text, radix], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [R(text), R(radix)])))]
    };
  }

  private static double Number(string bits) => BitConverter.UInt64BitsToDouble(ulong.Parse(bits, NumberStyles.HexNumber, CultureInfo.InvariantCulture));

  private static string Bits(double value) => double.IsNaN(value) ? "nan" : BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

  /// <summary>A C++ literal of a text of code units up to U+00FF, each a byte.</summary>
  private static string Literal(string text) => "\"" + string.Concat(text.Select(unit => "\\" + Convert.ToString(unit, 8).PadLeft(3, '0'))) + "\"";

  private static string Call((string Function, string Argument, int Radix, string Value) entry) => entry switch {
    ("parse", _, 0, _) => $"parse({Literal(entry.Argument)})",
    ("parse", _, _, _) => $"parse_in({Literal(entry.Argument)}, {entry.Radix})",
    _ => $"{entry.Function}(number(0x{entry.Argument}ULL))"
  };

  [Test]
  public void Interpreter_GivesWhatNodeGives() {
    var module = Module();
    foreach (var entry in _cases) {
      var value = entry.Function != "parse" ? Eval(module, entry.Function, Number(entry.Argument))
        : entry.Radix == 0 ? Eval(module, "parse", entry.Argument)
        : Eval(module, "parseIn", entry.Argument, entry.Radix);
      Assert.That(Bits(Convert.ToDouble(value, CultureInfo.InvariantCulture)), Is.EqualTo(entry.Value), entry.ToString());
    }
  }

  [Test, Category("Slow")]
  public void Program_GivesWhatNodeGives_InEveryStandard() {
    var driver = new StringBuilder("""
      #include "numbers.hpp"
      #include <cinttypes>
      #include <cstdio>
      #include <cstring>
      using namespace numbers;
      static double number(std::uint64_t bits) {
        double value;
        std::memcpy(&value, &bits, sizeof value);
        return value;
      }
      static void print(double value) {
        std::uint64_t bits;
        std::memcpy(&bits, &value, sizeof bits);
        if (value != value)
          std::puts("nan");
        else
          std::printf("%016" PRIx64 "\n", bits);
      }
      int main() {

      """);
    foreach (var entry in _cases)
      driver.Append("  print(").Append(Call(entry)).Append(");\n");

    driver.Append("}\n");
    CompileAndRunAllStandards(Module(), driver.ToString(), output => {
      var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
      Assert.That(_cases.Zip(lines, (entry, line) => (entry.Function, entry.Argument, entry.Radix, line)), Is.EqualTo(_cases));
    });
  }

  /// <summary><c>Math.round</c> of a binary32 number stays one: the sum of a floor and 1 is exact below 2^23, and nothing above has a fraction.</summary>
  [Test, Category("Slow")]
  public void RoundHalfUp_OfABinary32_GivesWhatTheInterpreterGives() {
    var x = L("x", IrType.F32);
    var module = new IrModule("Rounds", [Function("roundSingle", IrType.F32, [x], new IrReturn(new IrIntrinsic(IrIntrinsicOp.RoundHalfUp, IrType.F32, [R(x)])))]);
    float[] values = [0.5f, -0.5f, 0.49999997f, 2.5f, -2.5f, -0.2f, 8388607.5f, 8388609f, -8388607.5f, float.MaxValue];
    var expected = values.Select(value => (float)Eval(module, "roundSingle", value)!).ToList();
    Assert.That(expected, Is.EqualTo(new[] { 1f, -0f, 0f, 3f, -2f, -0f, 8388608f, 8388609f, -8388607f, float.MaxValue }));

    static string Hex(float value) => BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);
    var driver = $$"""
      #include "rounds.hpp"
      #include <initializer_list>
      #include <cinttypes>
      #include <cstdio>
      #include <cstring>
      int main() {
        for (std::uint32_t bits : { {{string.Join(", ", values.Select(value => $"0x{Hex(value)}U"))}} }) {
          float value;
          std::memcpy(&value, &bits, sizeof value);
          value = rounds::round_single(value);
          std::memcpy(&bits, &value, sizeof bits);
          std::printf("%08" PRIx32 "\n", bits);
        }
      }
      """;
    CompileAndRunAllStandards(module, driver, output => Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(expected.Select(Hex))));
  }

  [Test]
  public void Forms_CallOneHelperEach_AndOnlyTheOnesUsed() {
    foreach (var profile in AllProfiles) {
      var source = CppEmitter.Emit(Legalize(Module(), profile), profile)[1].Content;
      Assert.That(source, Does.Contain("static_cast<std::uint32_t>(ply_to_int32(x))"));
      Assert.That(source, Does.Contain("ply_round_half_up(x)"));
      Assert.That(source, Does.Contain("ply_parse_int_ecma(s, 0)"));
      Assert.That(source, Does.Contain("ply_parse_int_ecma(s, radix)"));
    }

    var x = L("x", IrType.F64);
    var alone = new IrModule("Word", [Function("word", IrType.I32, [x], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [R(x)])))]);
    Assert.That(CppEmitter.Emit(alone)[1].Content, Does.Contain("return ply_to_int32(x);").And.Not.Contain("ply_round_half_up").And.Not.Contain("ply_parse_int_ecma"));
  }

  [Test]
  public void ParseFloat_IsStillRefused() {
    var s = L("s", IrType.String);
    var module = new IrModule("Reals", [Function("real", IrType.F64, [s], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseFloatEcma, IrType.F64, [R(s)])))]);
    Assert.That(CppEmitter.Check(module).Select(problem => problem.Code), Is.EqualTo(new[] { CppEmitter.UnsupportedIntrinsicCode }));
  }

}
