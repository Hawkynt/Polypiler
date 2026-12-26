using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tests.Prototype;
using Polypiler.Tests.String;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The number of a text (#3423), <c>docs/reference/number-text.md</c>: <c>Parse</c> of .NET against the
/// runtime itself, <c>Number</c> and <c>parseFloat</c> against what node 22 gives.
/// </summary>
[TestFixture]
public sealed class CppNumberParseTests {

  /// <summary>The texts with the bits of <c>Number(s)</c> and of <c>parseFloat(s)</c> of node 22.</summary>
  private static readonly (string Text, string Number, string ParseFloat)[] _ecma = [
    ("", "0000000000000000", "nan"),
    ("  ", "0000000000000000", "nan"),
    ("\u0009\u000a\u000b\u000c\u000d 7\u00a0", "401c000000000000", "401c000000000000"),
    ("\u00857", "nan", "nan"),
    ("0", "0000000000000000", "0000000000000000"),
    ("-0", "8000000000000000", "8000000000000000"),
    ("+5", "4014000000000000", "4014000000000000"),
    ("12", "4028000000000000", "4028000000000000"),
    (" 12 ", "4028000000000000", "4028000000000000"),
    (".5", "3fe0000000000000", "3fe0000000000000"),
    ("5.", "4014000000000000", "4014000000000000"),
    (".", "nan", "nan"),
    ("-", "nan", "nan"),
    ("+.e1", "nan", "nan"),
    ("1e3", "408f400000000000", "408f400000000000"),
    ("1E+3", "408f400000000000", "408f400000000000"),
    ("1.5e-3", "3f589374bc6a7efa", "3f589374bc6a7efa"),
    ("1e", "nan", "3ff0000000000000"),
    ("1e+", "nan", "3ff0000000000000"),
    ("e5", "nan", "nan"),
    ("12px", "nan", "4028000000000000"),
    ("-1.5.5", "nan", "bff8000000000000"),
    ("0x1A", "403a000000000000", "0000000000000000"),
    ("0X1a", "403a000000000000", "0000000000000000"),
    ("0x", "nan", "0000000000000000"),
    ("0xg", "nan", "0000000000000000"),
    ("-0x10", "nan", "8000000000000000"),
    ("0o17", "402e000000000000", "0000000000000000"),
    ("0O8", "nan", "0000000000000000"),
    ("0b101", "4014000000000000", "0000000000000000"),
    ("0b102", "nan", "0000000000000000"),
    ("0x20000000000001", "4340000000000000", "0000000000000000"),
    ("0x20000000000003", "4340000000000002", "0000000000000000"),
    ("0b1e1", "nan", "0000000000000000"),
    ("1,000", "nan", "3ff0000000000000"),
    ("1_000", "nan", "3ff0000000000000"),
    ("Infinity", "7ff0000000000000", "7ff0000000000000"),
    ("-Infinity", "fff0000000000000", "fff0000000000000"),
    ("+Infinity", "7ff0000000000000", "7ff0000000000000"),
    (" Infinity ", "7ff0000000000000", "7ff0000000000000"),
    ("Infinityx", "nan", "7ff0000000000000"),
    ("infinity", "nan", "nan"),
    ("NaN", "nan", "nan"),
    ("1\u0000", "nan", "3ff0000000000000"),
    ("1e400", "7ff0000000000000", "7ff0000000000000"),
    ("-1e400", "fff0000000000000", "fff0000000000000"),
    ("-1e-400", "8000000000000000", "8000000000000000"),
    ("1e99999999999999999999", "7ff0000000000000", "7ff0000000000000"),
    ("1e-99999999999999999999", "0000000000000000", "0000000000000000"),
    ("0e99999999999999999999", "0000000000000000", "0000000000000000"),
    ("123456789012345678901234567890", "45f8ee90ff6c373e", "45f8ee90ff6c373e"),
    ("0.1", "3fb999999999999a", "3fb999999999999a"),
    ("9007199254740993", "4340000000000000", "4340000000000000"),
    ("9007199254740993.00000000000000000001", "4340000000000001", "4340000000000001"),
    ("1.7976931348623157e308", "7fefffffffffffff", "7fefffffffffffff"),
    ("1.7976931348623159e308", "7ff0000000000000", "7ff0000000000000"),
    ("4.9406564584124654e-324", "0000000000000001", "0000000000000001"),
    ("2.4703282292062327e-324", "0000000000000000", "0000000000000000"),
    ("2.4703282292062328e-324", "0000000000000001", "0000000000000001"),
    ("2.2250738585072011e-308", "000fffffffffffff", "000fffffffffffff"),
    ("0.000000000000000000000000000001e30", "3ff0000000000000", "3ff0000000000000"),
    ("100000000000000000000000000000e-29", "3ff0000000000000", "3ff0000000000000"),
    ("0005", "4014000000000000", "4014000000000000"),
    ("--1", "nan", "nan"),
    ("1 2", "nan", "3ff0000000000000")
  ];

  private static readonly (string Name, IrType Type)[] _net = [
    ("Double", IrType.F64), ("Single", IrType.F32), ("Int8", IrType.I8), ("Uint8", IrType.U8), ("Int16", IrType.I16), ("Uint16", IrType.U16),
    ("Int32", IrType.I32), ("Uint32", IrType.U32), ("Int64", IrType.I64), ("Uint64", IrType.U64)
  ];

  /// <summary>The texts of the shared test design a byte holds, and what the grammar of .NET has of its own.</summary>
  private static readonly string[] _netTexts = [
    .. NumberTextModules.Texts.Where(text => text.All(unit => unit <= 0xFF)),
    .. _ecma.Select(row => row.Text).Except(NumberTextModules.Texts),
    "1,,0", "1,", "1,.5", "1.5,0", "1,0e1", "- 1", "+-1", "1-", "(1)", "1 \0\0", "1\0 ", "1\0x", "\0", " +12\t", "+", "-00", "-0x", "\u00A01", "1\u00A0", "1\u0085",
    "\u00A0NaN\u0085", "+nan", "-inFINity ", "+-Infinity", "Infinit", "- NaN", "NaN\0", "127", "128", "-128", "32767", "32768", "-32768", "-32769", "65536", "-256",
    "4294967295 ", "-4294967295", "16777217", "16777217.000000001", "1.00000017881393421514957253748434595763683319091796875001",
    "7.0064923216240853546186479164495806564013097093825788587e-46", "7.0064923216240853546186479164495806564013097093825788588e-46"
  ];

  private static IrFunction Parse(string name, IrIntrinsicOp op, IrType type) {
    var text = L("text", IrType.String);
    return Function(name, type, [text], new IrReturn(new IrIntrinsic(op, type, [R(text)])));
  }

  private static readonly IrModule _module = new("Parses", [
    Parse("Number", IrIntrinsicOp.ParseNumberEcma, IrType.F64),
    Parse("ParseFloat", IrIntrinsicOp.ParseFloatEcma, IrType.F64),
    .. _net.Select(row => Parse("Net" + row.Name, IrIntrinsicOp.ParseDotNet, row.Type))
  ]);

  /// <summary>A C++ text of code units up to U+00FF, each a byte, and its length, as it may hold a NUL.</summary>
  private static string Literal(string text)
    => $"\"{string.Concat(text.Select(unit => "\\" + Convert.ToString(unit, 8).PadLeft(3, '0')))}\", {text.Length}";

  private static string Bits(double value) => double.IsNaN(value) ? "nan" : BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

  /// <summary>Has every C++ standard write one outcome per line, under a locale with a decimal comma where the machine has it.</summary>
  private static void Gives(IReadOnlyList<(string Function, string Text, string Outcome)> rows, IrModule? module = null) {
    var driver = $$"""
      #include "parses.hpp"
      #include <clocale>
      #include <cinttypes>
      #include <cstdio>
      #include <cstring>
      #include <stdexcept>
      #include <type_traits>

      template <auto Parse>
      static void print(const std::string& text) {
        try {
          const auto value = Parse(text);
          using T = std::remove_const_t<decltype(value)>;
          if constexpr (std::is_floating_point_v<T>) {
            const double wide = value;
            std::uint64_t bits;
            std::memcpy(&bits, &wide, sizeof bits);
            if (value != value)
              std::puts("nan");
            else
              std::printf("%016" PRIx64 "\n", bits);
          } else {
            std::puts(std::to_string(value).c_str());
          }
        } catch (const std::invalid_argument& error) {
          std::puts(error.what());
        } catch (const std::overflow_error& error) {
          std::puts(error.what());
        }
      }

      static const struct { void (*print)(const std::string&); const char* text; std::size_t size; } rows[] = {
      {{string.Join('\n', rows.Select(row => $"  {{ print<parses::{row.Function}>, {Literal(row.Text)} }},"))}}
      };

      int main() {
        if (std::setlocale(LC_ALL, "de_DE.UTF-8") == nullptr)
          std::setlocale(LC_ALL, "");
        for (const auto& row : rows)
          row.print(std::string(row.text, row.size));
      }
      """;
    CompileAndRunAllStandards(module ?? _module, driver, output => {
      var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
      Assert.That(rows.Zip(lines, (row, line) => (row.Function, row.Text, line)), Is.EqualTo(rows));
    });
  }

  /// <summary>What <c>Parse</c> of this runtime gives, through the interpreter, which calls it.</summary>
  private static string DotNet(string name, string text) {
    try {
      return Eval(_module, "Net" + name, text) switch {
        double real => Bits(real),
        float single => Bits(single),
        var whole => Convert.ToString(whole, CultureInfo.InvariantCulture)!
      };
    } catch (IrTrapException trap) {
      return trap.Trap == IrTrap.InvalidFormat ? "invalid format" : "integer overflow";
    }
  }

  [Test, Category("Slow")]
  public void ATextOfEcma262_GivesWhatNodeGives()
    => Gives([.. _ecma.SelectMany(row => new[] { ("number", row.Text, row.Number), ("parse_float", row.Text, row.ParseFloat) })]);

  [Test, Category("Slow")]
  public void ATextOfDotNet_GivesWhatDotNetGives()
    => Gives([.. from type in _net from text in _netTexts select ($"net_{type.Name.ToLowerInvariant()}", text, DotNet(type.Name, text))]);

  /// <summary>The limits of the types, by hand: the runtime is the oracle of the test above, and this says what it is expected to say.</summary>
  [TestCase("Int32", "2147483647", "2147483647")]
  [TestCase("Int32", "2147483648", "integer overflow")]
  [TestCase("Int32", "99999999999x", "invalid format")]
  [TestCase("Uint32", "-0", "0")]
  [TestCase("Uint32", "-1", "integer overflow")]
  [TestCase("Uint64", "18446744073709551616", "integer overflow")]
  [TestCase("Double", "1,000.5", "408f440000000000")]
  [TestCase("Double", "0x10", "invalid format")]
  [TestCase("Single", "3.4028236e38", "7ff0000000000000")]
  public void TheExpectations_AreDotNets(string type, string text, string outcome) => Assert.That(DotNet(type, text), Is.EqualTo(outcome));

  /// <summary>An integer needs no part of the floating-point grammar, and no text reaches the locale with a point.</summary>
  [Test]
  public void AProgram_HoldsOnlyTheHelpersItUses() {
    static string Source(params IrFunction[] functions) => CppEmitter.Emit(new IrModule("One", functions), CppProfile.Cpp17)[1].Content;
    var whole = Source(Parse("Whole", IrIntrinsicOp.ParseDotNet, IrType.I32));
    var real = Source(Parse("Real", IrIntrinsicOp.ParseFloatEcma, IrType.F64));
    Assert.Multiple(() => {
      Assert.That(whole, Does.Contain("return ply_parse_net<std::int32_t>(text);").And.Not.Contain("strtod").And.Not.Contain("ply_parse_number_ecma"));
      Assert.That(real, Does.Contain("return ply_parse_float_ecma(text);").And.Not.Contain("ply_parse_net").And.Not.Contain("stream"));
    });
  }

  /// <summary>Each operation compiles without the others: a helper names no helper its program does not hold.</summary>
  [TestCase("Number", "12", "4028000000000000")]
  [TestCase("ParseFloat", "12px", "4028000000000000")]
  [TestCase("NetDouble", "12", "4028000000000000")]
  [TestCase("NetInt32", "12", "12")]
  [Category("Slow")]
  public void EachOperation_CompilesByItself(string name, string text, string outcome)
    => Gives([(CppNaming.Snake(name), text, outcome)], new("Parses", [.. _module.Functions.Where(function => function.Name == name)]));

  [Test]
  public void TheTextOfVisualBasic_StaysRefused() {
    var x = L("x", IrType.F64);
    var module = new IrModule("Texts", [Function("Text", IrType.String, [x], new IrReturn(NumberTextOperations.VisualBasic(R(x), '.')))]);
    Assert.That(CppEmitter.Check(module, CppProfile.Cpp20).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1452" }));
  }

}
