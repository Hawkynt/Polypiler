// Writes the oracle half of tests/fixtures/types/legacyfloat/vectors.tsv: FrameworkExtensions' IbmFloat32
// and VaxFloat at the pin regenerate.sh names, compiled next to this file, run on the reference values and
// on 100 000 seeded inputs per type and direction. The inputs are those Polypiler.Tests/Types/LegacyFloatTests.cs
// draws: SplitMix64 from the seed 208, the generator of Polypiler.Core.Verification.Generators.SeededRandom.
using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

const int Count = 100_000;
const int Listed = 64;
const ulong Seed = 208;

Console.WriteLine("# FrameworkExtensions IbmFloat32 and VaxFloat (Hawkynt/C--FrameworkExtensions@be3e13cbbe28dd54cc973c64b84cd71e1147f95f, LGPL-3.0-or-later),");
Console.WriteLine("# run by tests/fixtures/types/legacyfloat/generate/regenerate.sh. Columns: type, direction, input bits, output bits (hex).");
Console.WriteLine("# 'digest' rows: the SHA-256 of the outputs of all inputs of the direction, each written as hex and a line feed.");
Console.WriteLine("# Inputs: SplitMix64 from the seed 208, one stream per type and direction; vaxf patterns that are the reserved operand,");
Console.WriteLine("# f64 values outside the format's range and f32 NaNs and infinities are drawn again (the oracle maps them to zero).");

foreach (var (type, bits) in new (string, uint)[] { ("ibm32", 0x41100000), ("ibm32", 0xC276A000), ("ibm32", 0x40280000), ("ibm32", 0x42010000), ("ibm32", 0x7FFFFFFF), ("ibm32", 0x00100000), ("ibm32", 0x00000000), ("vaxf", 0x00004080), ("vaxf", 0x00000000), ("vaxf", 0x00000080), ("vaxf", 0xFFFF7FFF) })
  Console.WriteLine($"{type}\tto-f64\t{bits:X8}\t{BitConverter.DoubleToUInt64Bits(Decode(type, bits)):X16}");

Run("ibm32", "to-f64", 1, random => Pattern("ibm32", random), input => BitConverter.DoubleToUInt64Bits(Decode("ibm32", (uint)input)), 16);
Run("ibm32", "to-f32", 2, random => Pattern("ibm32", random), input => BitConverter.SingleToUInt32Bits((float)Decode("ibm32", (uint)input)), 8);
Run("ibm32", "from-f64", 3, random => Double(random, -260, 250), input => IbmFloat32.FromDouble(BitConverter.UInt64BitsToDouble(input)).RawValue, 8);
Run("ibm32", "from-f32", 4, Single, input => IbmFloat32.FromSingle(BitConverter.UInt32BitsToSingle((uint)input)).RawValue, 8);
Run("vaxf", "to-f64", 5, random => Pattern("vaxf", random), input => BitConverter.DoubleToUInt64Bits(Decode("vaxf", (uint)input)), 16);
Run("vaxf", "to-f32", 6, random => Pattern("vaxf", random), input => BitConverter.SingleToUInt32Bits((float)Decode("vaxf", (uint)input)), 8);
Run("vaxf", "from-f64", 7, random => Double(random, -128, 126), input => VaxFloat.FromDouble(BitConverter.UInt64BitsToDouble(input)).RawValue, 8);
Run("vaxf", "from-f32", 8, Single, input => VaxFloat.FromSingle(BitConverter.UInt32BitsToSingle((uint)input)).RawValue, 8);

static double Decode(string type, uint bits) => type == "ibm32" ? IbmFloat32.FromRaw(bits).ToDouble() : VaxFloat.FromRaw(bits).ToDouble();

static ulong Pattern(string type, SplitMix64 random) {
  while (true) {
    var bits = (uint)(random.Next() >> 32);
    if (type == "ibm32" || (bits & 0xFF80) != 0x8000)
      return bits;
  }
}

static ulong Double(SplitMix64 random, int minExponent, int maxExponent) {
  var draw = random.Next();
  var exponent = minExponent + (int)((draw >> 53) % (ulong)(maxExponent - minExponent + 1));
  return (draw & 0x8000000000000000UL) | ((ulong)(exponent + 1023) << 52) | (random.Next() >> 12);
}

static ulong Single(SplitMix64 random) {
  while (true) {
    var bits = (uint)(random.Next() >> 32);
    if ((bits & 0x7F800000) != 0x7F800000)
      return bits;
  }
}

static void Run(string type, string direction, ulong stream, Func<SplitMix64, ulong> draw, Func<ulong, ulong> oracle, int digits) {
  var random = new SplitMix64(Seed * 16 + stream);
  var outputs = new StringBuilder();
  for (var i = 0; i < Count; ++i) {
    var input = draw(random);
    var output = oracle(input).ToString(digits == 16 ? "X16" : "X8", CultureInfo.InvariantCulture);
    outputs.Append(output).Append('\n');
    if (i < Listed)
      Console.WriteLine($"{type}\t{direction}\t{input.ToString(direction is "from-f64" ? "X16" : "X8", CultureInfo.InvariantCulture)}\t{output}");
  }

  Console.WriteLine($"{type}\t{direction}\tdigest\t{Count}\t{Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(outputs.ToString())))}");
}

sealed class SplitMix64(ulong seed) {
  private ulong _state = seed;

  public ulong Next() {
    var z = this._state += 0x9E3779B97F4A7C15UL;
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
    return z ^ (z >> 31);
  }
}

namespace Utilities {
  static class MethodImplOptions {
    public const System.Runtime.CompilerServices.MethodImplOptions AggressiveInlining = System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining;
  }
}
