// Prints the .NET runtime's results for tests/fixtures/types/netdecimal/vectors.tsv: 400 hand-picked
// cases in full, and 100 000 cases drawn by SplitMix64 from the seed 211 (the generator of
// Polypiler.Core.Verification.Generators.SeededRandom), the first 256 in full and the SHA-256 of all of
// them. Polypiler.Tests/Types/NetDecimalTests.cs draws the same cases. Run: dotnet run Vectors.cs
// Columns: operation, operands, result. A decimal is written as 32 hex digits: flags, hi, mid, lo
// (decimal.GetBits from the top); f64, f32 and integers as hex bits; a failure as the exception's name.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

const ulong Seed = 211;
const int Count = 100_000;
const int Listed = 256;

Console.WriteLine("# System.Decimal of the .NET runtime, run by tests/fixtures/types/netdecimal/Vectors.cs; see its header for the format.");
Console.WriteLine($"# runtime {Environment.Version}");

decimal[] picked = [
  0m, new decimal(0, 0, 0, true, 0), 0.0m, 0.00m, 1m, -1m, 0.1m, 0.2m, 0.3m, 1.10m, 1.90m, 1.5m, 3m, 8m, -2.5m,
  0.0000000000000000000000000001m, 0.5m, 0.4m, 79228162514264337593543950335m, -79228162514264337593543950335m
];
string[] binary = ["add", "sub", "mul", "div", "rem"];
var index = 0;
foreach (var a in picked)
  foreach (var b in picked)
    Console.WriteLine(Case.Binary(binary[index++ % binary.Length], a, b));

var random = new SplitMix64(Seed);
var outputs = new StringBuilder();
for (var i = 0; i < Count; ++i) {
  var line = Case.Draw(random);
  outputs.Append(line).Append('\n');
  if (i < Listed)
    Console.WriteLine(line);
}

Console.WriteLine($"digest\t{Count}\t{Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(outputs.ToString())))}");

static class Case {

  public static readonly string[] Operations = ["add", "sub", "mul", "div", "rem", "neg", "cmp", "to-i32", "to-i64", "to-u64", "from-i32", "from-i64", "from-u64", "to-f32", "to-f64", "from-f32", "from-f64"];

  public static string Hex(decimal value) {
    var bits = decimal.GetBits(value);
    return $"{(uint)bits[3]:X8}{(uint)bits[2]:X8}{(uint)bits[1]:X8}{(uint)bits[0]:X8}";
  }

  private static string Run(Func<string> body) {
    try {
      return body();
    } catch (OverflowException) {
      return "Overflow";
    } catch (DivideByZeroException) {
      return "DivideByZero";
    }
  }

  public static string Binary(string op, decimal a, decimal b) => $"{op}\t{Hex(a)}\t{Hex(b)}\t" + Run(() => op switch {
    "add" => Hex(a + b),
    "sub" => Hex(a - b),
    "mul" => Hex(a * b),
    "div" => Hex(a / b),
    _ => Hex(a % b)
  });

  public static decimal Decimal(SplitMix64 random) {
    var width = (int)(random.Next() % 97);
    var coefficient = width == 0 ? UInt128.Zero : (((UInt128)random.Next() << 64) | random.Next()) >> (128 - width);
    var scale = (byte)(random.Next() % 29);
    var negative = (random.Next() & 1) != 0;
    return new decimal((int)(uint)coefficient, (int)(uint)(coefficient >> 32), (int)(uint)(coefficient >> 64), negative, scale);
  }

  public static double Double(SplitMix64 random) {
    var draw = random.Next();
    if (draw % 32 == 0)
      return ((draw >> 8) % 5) switch { 0 => double.NaN, 1 => double.PositiveInfinity, 2 => -0.0, 3 => double.Epsilon * (draw >> 20), _ => 0.0 };
    var exponent = (int)((draw >> 8) % 221) - 110;
    return BitConverter.UInt64BitsToDouble((draw & 0x8000000000000000UL) | ((ulong)(exponent + 1023) << 52) | (random.Next() >> 12));
  }

  public static float Single(SplitMix64 random) {
    var draw = random.Next();
    if (draw % 32 == 0)
      return ((draw >> 8) % 4) switch { 0 => float.NaN, 1 => float.NegativeInfinity, 2 => -0.0f, _ => float.Epsilon * ((draw >> 20) % 1000) };
    var exponent = (int)((draw >> 8) % 211) - 110;
    return BitConverter.UInt32BitsToSingle((uint)(draw >> 63 << 31) | ((uint)(exponent + 127) << 23) | (uint)(random.Next() >> 41));
  }

  public static string Draw(SplitMix64 random) {
    var op = Operations[random.Next() % (ulong)Operations.Length];
    switch (op) {
      case "add" or "sub" or "mul" or "div" or "rem":
        return Binary(op, Decimal(random), Decimal(random));
      case "neg": {
        var a = Decimal(random);
        return $"{op}\t{Hex(a)}\t{Hex(-a)}";
      }
      case "cmp": {
        var a = Decimal(random);
        var b = (random.Next() & 1) == 0 ? Decimal(random) : decimal.Round(a, (int)(random.Next() % 29));
        return $"{op}\t{Hex(a)}\t{Hex(b)}\t{a.CompareTo(b)}";
      }
      case "to-i32": {
        var a = Decimal(random);
        return $"{op}\t{Hex(a)}\t" + Run(() => ((uint)(int)a).ToString("X8", CultureInfo.InvariantCulture));
      }
      case "to-i64": {
        var a = Decimal(random);
        return $"{op}\t{Hex(a)}\t" + Run(() => ((ulong)(long)a).ToString("X16", CultureInfo.InvariantCulture));
      }
      case "to-u64": {
        var a = Decimal(random);
        return $"{op}\t{Hex(a)}\t" + Run(() => ((ulong)a).ToString("X16", CultureInfo.InvariantCulture));
      }
      case "from-i32": {
        var v = (int)(uint)random.Next();
        return $"{op}\t{(uint)v:X8}\t{Hex(v)}";
      }
      case "from-i64": {
        var v = (long)random.Next();
        return $"{op}\t{(ulong)v:X16}\t{Hex(v)}";
      }
      case "from-u64": {
        var v = random.Next();
        return $"{op}\t{v:X16}\t{Hex(v)}";
      }
      case "to-f32": {
        var a = Decimal(random);
        return $"{op}\t{Hex(a)}\t{BitConverter.SingleToUInt32Bits((float)a):X8}";
      }
      case "to-f64": {
        var a = Decimal(random);
        return $"{op}\t{Hex(a)}\t{BitConverter.DoubleToUInt64Bits((double)a):X16}";
      }
      case "from-f32": {
        var v = Single(random);
        return $"{op}\t{BitConverter.SingleToUInt32Bits(v):X8}\t" + Run(() => Hex((decimal)v));
      }
      default: {
        var v = Double(random);
        return $"{op}\t{BitConverter.DoubleToUInt64Bits(v):X16}\t" + Run(() => Hex((decimal)v));
      }
    }
  }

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
