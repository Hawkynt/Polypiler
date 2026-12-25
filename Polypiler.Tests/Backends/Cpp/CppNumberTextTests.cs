using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tests.String;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The text of a floating-point number (#3309) and <c>toFixed</c> (#3283), <c>docs/reference/number-text.md</c>:
/// the 30 000 reference vectors of .NET and node, the layout thresholds, and ties between two texts; the fixed notation of .NET (#3409).
/// </summary>
[TestFixture]
public sealed class CppNumberTextTests {

  private static readonly int[] _digits = [0, 1, 2, 3, 4, 5, 20, 100];

  private static readonly int[] _netDigits = [0, 1, 2, 3, 5, 15];

  private static readonly IrModule _module = new("Texts", [
    .. new[] { ("Ecma", IrType.F64, IrIntrinsicOp.FormatEcma), ("Net", IrType.F64, IrIntrinsicOp.FormatDotNet), ("NetSingle", IrType.F32, IrIntrinsicOp.FormatDotNet) }.Select(row => {
      var x = L("x", row.Item2);
      return Function(row.Item1, IrType.String, [x], new IrReturn(new IrIntrinsic(row.Item3, IrType.String, [R(x)])));
    }),
    .. _digits.Select(digits => {
      var x = L("x", IrType.F64);
      return Function($"Fixed{digits}", IrType.String, [x], new IrReturn(NumberTextOperations.Fixed(IrIntrinsicOp.FixedEcma, R(x), digits)));
    }),
    .. _netDigits.Select(digits => {
      var x = L("x", IrType.F64);
      return Function($"NetFixed{digits}", IrType.String, [x], new IrReturn(NumberTextOperations.Fixed(IrIntrinsicOp.FixedDotNet, R(x), digits)));
    })
  ]);

  /// <summary>Has every C++ standard write one text per line and compares the lines.</summary>
  private static void Writes(IEnumerable<(string Function, double Value, string Text)> rows) {
    var all = rows.ToArray();
    var driver = $$"""
      #include "texts.hpp"
      #include <cstdint>
      #include <cstring>
      #include <iostream>

      static std::string single(double value) { return texts::net_single(static_cast<float>(value)); }

      static const struct { std::string (*write)(double); std::uint64_t bits; } rows[] = {
      {{string.Join('\n', all.Select(row => $"  {{ {(row.Function == "single" ? "" : "texts::")}{row.Function}, 0x{BitConverter.DoubleToUInt64Bits(row.Value):x}u }},"))}}
      };

      int main() {
        static_cast<void>(single);
        for (const auto& row : rows) {
          double value;
          std::memcpy(&value, &row.bits, sizeof(value));
          std::cout << row.write(value) << '\n';
        }
      }
      """;
    CompileAndRunAllStandards(_module, driver, output => Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(all.Select(row => row.Text))));
  }

  [Test]
  public void TheReferenceVectors_AreWrittenAsDotNetAndNodeWriteThem() {
    var driver = $$"""
      #include "texts.hpp"
      #include <cstdint>
      #include <cstring>
      #include <fstream>
      #include <iostream>
      #include <sstream>

      int main() {
        std::ifstream file("{{NumberTextModules.VectorsPath.Replace('\\', '/')}}");
        std::string line;
        int count = 0;
        while (std::getline(file, line)) {
          std::istringstream parts(line);
          std::string kind, net, ecma;
          std::uint64_t bits = 0;
          parts >> kind;
          if (kind == "#")
            continue;
          parts >> std::hex >> bits >> net >> ecma;
          ++count;
          if (kind == "f64") {
            double value;
            std::memcpy(&value, &bits, sizeof(value));
            if (texts::net(value) != net || texts::ecma(value) != ecma)
              std::cout << line << " but " << texts::net(value) << ' ' << texts::ecma(value) << '\n';
          } else {
            const auto half = static_cast<std::uint32_t>(bits);
            float value;
            std::memcpy(&value, &half, sizeof(value));
            if (texts::net_single(value) != net)
              std::cout << line << " but " << texts::net_single(value) << '\n';
          }
        }
        std::cout << count << '\n';
      }
      """;
    CompileAndRunAllStandards(_module, driver, output => Assert.That(output.Trim(), Is.EqualTo("30000")));
  }

  [Test]
  public void TheLayout_ChangesAtTheThresholdsOfEachLanguage()
    => Writes([
      .. NumberTextModules.Doubles.SelectMany(value => new[] {
        ("ecma", value, NumberTextOperations.FormatEcma(value)), ("net", value, value.ToString(CultureInfo.InvariantCulture))
      }),
      .. NumberTextModules.Singles.Select(value => ("single", (double)value, value.ToString(CultureInfo.InvariantCulture)))
    ]);

  /// <summary>The texts <c>String(x)</c> of node 22 gives.</summary>
  [Test]
  public void TheShortestDigits_AreNodes()
    => Writes(new[] {
      (0.1 + 0.2, "0.30000000000000004"), (1.0 / 3, "0.3333333333333333"), (123456789012345680000.0, "123456789012345680000"), (1e20, "100000000000000000000"),
      (1e21, "1e+21"), (-1.5e21, "-1.5e+21"), (1e-6, "0.000001"), (1e-7, "1e-7"), (1.5e-7, "1.5e-7"), (5e-324, "5e-324"),
      (double.MaxValue, "1.7976931348623157e+308"), (9007199254740992, "9007199254740992"), (-0.0, "0"), (1234567.125, "1234567.125")
    }.Select(row => ("ecma", row.Item1, row.Item2)));

  /// <summary>The texts <c>toFixed</c> of node 22 gives.</summary>
  [Test]
  public void ToFixed_WritesNodesText()
    => Writes(new[] {
      (0.5, 0, "1"), (1.5, 0, "2"), (2.5, 0, "3"), (-2.5, 0, "-3"), (99.5, 0, "100"), (0, 0, "0"), (0.125, 2, "0.13"), (0.375, 2, "0.38"), (-0.125, 2, "-0.13"),
      (1.005, 2, "1.00"), (1.45, 1, "1.4"), (8.345, 2, "8.35"), (9.995, 2, "9.99"), (1125899906842624.25, 1, "1125899906842624.3"),
      (1125899906842624.75, 1, "1125899906842624.8"), (-0.0, 2, "0.00"), (-0.001, 2, "-0.00"), (999999999999999868928.0, 2, "999999999999999868928.00"),
      (1e21, 2, "1e+21"), (double.NaN, 1, "NaN"), (double.NegativeInfinity, 3, "-Infinity"), (5e-324, 100, "0." + new string('0', 100)),
      (0.1, 20, "0.10000000000000000555"), (123.456, 1, "123.5")
    }.Select(row => ($"fixed{row.Item2}", row.Item1, row.Item3)));

  /// <summary>Every multiple of 1/64 up to 4, both signs, and the neighbours of the ties: a tie at up to five digits, and what is next to one.</summary>
  [Test]
  public void ToFixed_TakesATieToTheLargerMagnitude()
    => Writes([
      .. from step in Enumerable.Range(-256, 513)
      from digits in new[] { 0, 1, 2, 5 }
      select ($"fixed{digits}", step / 64.0, NumberTextOperations.FixedEcma(step / 64.0, digits)),
      .. from tie in new[] { 0.5, 2.5, 0.25, 0.75, 0.125, 0.0625, 1048576.5 }
      from value in new[] { Math.BitDecrement(tie), Math.BitIncrement(tie) }
      from digits in new[] { 0, 1, 2, 3 }
      select ($"fixed{digits}", value, NumberTextOperations.FixedEcma(value, digits)),
      .. from value in NumberTextModules.Doubles
      from digits in new[] { 0, 3, 20, 100 }
      select ($"fixed{digits}", value, NumberTextOperations.FixedEcma(value, digits))
    ]);

  [Test]
  public void TheNumberText_UsesNoStreamAndNoLocale() {
    var code = CppEmitter.Emit(_module, CppProfile.Cpp17).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.Multiple(() => {
      Assert.That(code, Does.Contain("return ply_to_fixed(x, 2);"));
      Assert.That(code, Does.Not.Contain("stream").And.Not.Contain("<locale>").And.Not.Contain("<iomanip>"));
    });
  }

  /// <summary>The texts <c>ToString("F2")</c> and its kind of .NET 10 give (#3409): a tie to the even digit, the sign of every negative number.</summary>
  [Test]
  public void TheFixedNotationOfDotNet_IsDotNets()
    => Writes(new[] {
      (0.5, 0, "0"), (1.5, 0, "2"), (2.5, 0, "2"), (-2.5, 0, "-2"), (0.125, 2, "0.12"), (0.375, 2, "0.38"), (-0.125, 2, "-0.12"), (99.5, 0, "100"),
      (1.005, 2, "1.00"), (8.345, 2, "8.35"), (9.995, 2, "9.99"), (123.456, 1, "123.5"), (0.1, 15, "0.100000000000000"),
      (0, 2, "0.00"), (-0.0, 2, "-0.00"), (-0.0, 0, "-0"), (-0.001, 2, "-0.00"), (5e-324, 15, "0.000000000000000"), (1e21, 0, "1000000000000000000000"),
      (double.NaN, 2, "NaN"), (double.PositiveInfinity, 2, "Infinity"), (double.NegativeInfinity, 2, "-Infinity")
    }.Select(row => ($"net_fixed{row.Item2}", row.Item1, row.Item3)));

  /// <summary>Every multiple of 1/64 up to 4, the neighbours of ties, and the largest magnitudes, whose text is 326 characters long.</summary>
  [Test]
  public void TheFixedNotationOfDotNet_TakesATieToTheEvenDigit()
    => Writes([
      .. from value in Enumerable.Range(-256, 513).Select(step => step / 64.0)
        .Concat(new[] { 0.5, 2.5, 0.25, 0.75, 0.125, 0.0625, 1048576.5 }.SelectMany(tie => new[] { Math.BitDecrement(tie), Math.BitIncrement(tie) }))
        .Concat(NumberTextModules.Doubles)
        .Concat([double.MaxValue, double.MinValue])
      from digits in _netDigits
      select ($"net_fixed{digits}", value, value.ToString($"F{digits}", CultureInfo.InvariantCulture))
    ]);

  [Test]
  public void TheNumberOfADotNetText_StaysRefused() {
    var text = L("text", IrType.String);
    var module = new IrModule("Texts", [Function("Net", IrType.F64, [text], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F64, [R(text)])))]);
    Assert.That(CppEmitter.Check(module, CppProfile.Cpp20).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1452" }));
  }

}
