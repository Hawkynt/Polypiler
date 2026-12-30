using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The casts of floating-point numbers to integers in C++ (#4447): two comparisons and a cast for a number that
/// fits, and what .NET gives for all of them, the ones around the limits of every type among them.
/// </summary>
[TestFixture]
public sealed class CppFloatCastTests {

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  /// <summary>Whole numbers, fractions, the numbers around both limits of each type, and those that are no number of any.</summary>
  private static readonly double[] _numbers = [.. new[] { 0, -0.0, 0.5, -0.5, 1.9, -1.9, 100.5, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity }
    .Concat(new[] { 7, 8, 15, 16, 31, 32, 63, 64 }.Select(bits => Math.Pow(2, bits)).SelectMany(limit => new[] { limit, -limit })
      .SelectMany(limit => new[] { limit, limit - 1, limit - 0.5, limit + 0.5, limit + 1, Math.BitDecrement(limit), Math.BitIncrement(limit) }))];

  private static string Name(IrType type, bool isWide, IrConversion contract) => $"{type.Kind}_{(isWide ? "wide" : "narrow")}_{contract}".ToLowerInvariant();

  private static IrModule Casts() {
    var functions =
      from type in _integers
      from isWide in new[] { true, false }
      from contract in new[] { IrConversion.Trap, IrConversion.Saturate }
      let x = L("x", isWide ? IrType.F64 : IrType.F32)
      select Function(Name(type, isWide, contract), type, [x], new IrReturn(new IrConvert(type, R(x), contract)));
    return new("casts", [.. functions]);
  }

  /// <summary>What .NET makes of a number.</summary>
  private static string Of(IrType type, double number, bool isWide, IrConversion contract) {
    return type.Kind switch {
      IrTypeKind.I8 => Cast<sbyte>(),
      IrTypeKind.U8 => Cast<byte>(),
      IrTypeKind.I16 => Cast<short>(),
      IrTypeKind.U16 => Cast<ushort>(),
      IrTypeKind.I32 => Cast<int>(),
      IrTypeKind.U32 => Cast<uint>(),
      IrTypeKind.I64 => Cast<long>(),
      _ => Cast<ulong>()
    };

    string Cast<T>() where T : INumber<T> {
      try {
        var value = contract == IrConversion.Saturate
          ? isWide ? T.CreateSaturating(number) : T.CreateSaturating((float)number)
          : isWide ? T.CreateChecked(number) : T.CreateChecked((float)number);
        return value.ToString(null, CultureInfo.InvariantCulture);
      } catch (OverflowException) {
        return "overflow";
      }
    }
  }

  [TestCaseSource(typeof(CppTestHarness), nameof(AllProfiles))]
  public void EveryNumberIsWhatDotNetGives(CppProfile profile) {
    var casts = (from type in _integers from isWide in new[] { true, false } from contract in new[] { IrConversion.Trap, IrConversion.Saturate } select (type, isWide, contract)).ToList();
    var bits = string.Join(", ", _numbers.Select(number => $"0x{BitConverter.DoubleToInt64Bits(number):x16}ULL"));
    var calls = string.Join("\n", casts.Select(cast => $"  run(\"{Name(cast.type, cast.isWide, cast.contract)}\", [](double x) {{ return casts::{Name(cast.type, cast.isWide, cast.contract)}({(cast.isWide ? "x" : "static_cast<float>(x)")}); }});"));
    var driver = $$"""
      #include "casts.hpp"
      #include <cstdint>
      #include <cstring>
      #include <iostream>
      #include <stdexcept>
      #include <string>

      template <typename F>
      void run(const char* name, F cast) {
        std::cout << name;
        for (const std::uint64_t bits : { {{bits}} }) {
          double x;
          std::memcpy(&x, &bits, sizeof x);
          try {
            const std::string text = std::to_string(cast(x));
            std::cout << ' ' << text;
          } catch (const std::overflow_error&) {
            std::cout << " overflow";
          }
        }
        std::cout << '\n';
      }

      int main() {
      {{calls}}
      }
      """;

    var expected = casts.Select(cast => string.Join(' ', _numbers.Select(number => Of(cast.type, number, cast.isWide, cast.contract)).Prepend(Name(cast.type, cast.isWide, cast.contract))));
    Assert.That(CompileAndRun(Legalize(Casts(), profile), profile, driver).TrimEnd('\n').Split('\n'), Is.EqualTo(expected));
  }

  [TestCaseSource(typeof(CppTestHarness), nameof(AllProfiles))]
  public void ANumberThatFitsIsCastBehindTwoComparisons(CppProfile profile) {
    var text = CppEmitter.Emit(Legalize(Casts(), profile), profile).Single(file => file.Path == "casts.cpp").Content.ReplaceLineEndings("\n");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("  if (number >= lo && number < hi_excl)\n    return static_cast<Dst>(number);"));
      Assert.That(text, Does.Not.Contain("std::trunc"), "the cast cuts the fraction off");
      Assert.That(text, Does.Contain("return ply_float_to_int<std::int32_t, true>(x);"));
    });
  }

}
