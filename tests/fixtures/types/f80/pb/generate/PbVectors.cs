// Writes tests/fixtures/types/f80/pb/pb.tsv: PB-Compiler's Extended80 at the pin generate/regenerate.sh names,
// compiled next to this file, run on the value sets of its Extended80Tests (the samples, the pairs, the
// rounding table and the special values). Columns: operation, mode, a, b, result; an f80 is written as
// 20 hex digits (sign and exponent, then the significand with its integer bit), an f64 as 16, an f32 as
// 8, an integer in decimal, a missing value as '-'.
using System;
using System.Globalization;
using PowerBasic.Compiler.Numerics;

double[] samples = [
  0.0, -0.0, 1.0, -1.0, 2.0, 0.5, -0.5, 3.0, 10.0, 100.0, 1e10, 1e100, 1e-100,
  0.1, 0.2, 0.3, 1.0 / 3.0, 2.0 / 3.0, Math.PI, Math.E,
  32767.0, 32768.0, -32768.0, 65535.0, 1234567.89, -1234567.89,
  double.Epsilon, -double.Epsilon, 5e-324, 2.2250738585072014e-308,
  double.MaxValue, double.MinValue, 1.5, 2.5, -1.5, -2.5, 4.9999999999999991,
];
(double L, double R)[] pairs = [
  (1.0, 3.0), (2.0, 3.0), (1.0, 7.0), (10.0, 4.0), (0.1, 0.2), (1e100, 3.0),
  (1.5, 2.5), (-1.0, 3.0), (2.0, -7.0), (1234567.89, 1000.0), (Math.PI, Math.E),
  (65536.0, 65536.0), (1.0, 1048576.0), (3.0, 1e-100), (7.0, 11.0),
];
long[] integers = [0L, 1L, -1L, 32767L, -32768L, 1234567890123456789L, long.MaxValue, long.MinValue];
FloatRounding[] modes = [FloatRounding.ToNearestEven, FloatRounding.Truncate, FloatRounding.Up, FloatRounding.Down];

static string Mode(FloatRounding mode) => mode switch {
  FloatRounding.ToNearestEven => "rne",
  FloatRounding.Truncate => "rtz",
  FloatRounding.Up => "rup",
  _ => "rdn"
};

static string Hex(Extended80 value) {
  var bytes = value.ToBytes();
  return BitConverter.ToUInt16(bytes, 8).ToString("X4", CultureInfo.InvariantCulture) + BitConverter.ToUInt64(bytes, 0).ToString("X16", CultureInfo.InvariantCulture);
}

static string D(double value) => BitConverter.DoubleToUInt64Bits(value).ToString("X16", CultureInfo.InvariantCulture);

Console.WriteLine("# PB-Compiler Extended80 (Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76, LGPL-3.0-or-later) on the value sets of Extended80Tests,");
Console.WriteLine("# run by tests/fixtures/types/f80/pb/generate/regenerate.sh. Columns: operation, mode, a, b, result.");
foreach (var value in samples)
  Console.WriteLine($"FloatConvert.f80\trne\t{D(value)}\t-\t{Hex(Extended80.FromDouble(value))}");
foreach (var value in samples)
  Console.WriteLine($"FloatConvert.f80\trne\t{BitConverter.SingleToUInt32Bits((float)value):X8}\t-\t{Hex(Extended80.FromSingle((float)value))}");
foreach (var value in integers)
  Console.WriteLine($"IntToFloat.f80\trne\t{value.ToString(CultureInfo.InvariantCulture)}\t-\t{Hex(Extended80.FromInt64(value))}");
foreach (var mode in modes) {
  foreach (var (l, r) in pairs) {
    var (a, b) = (Extended80.FromDouble(l), Extended80.FromDouble(r));
    Console.WriteLine($"FAdd.f80\t{Mode(mode)}\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Add(a, b, mode))}");
    Console.WriteLine($"FSub.f80\t{Mode(mode)}\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Subtract(a, b, mode))}");
    Console.WriteLine($"FMul.f80\t{Mode(mode)}\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Multiply(a, b, mode))}");
    Console.WriteLine($"FDiv.f80\t{Mode(mode)}\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Divide(a, b, mode))}");
  }

  foreach (var value in samples) {
    var x = Extended80.FromDouble(value);
    Console.WriteLine($"FSqrt.f80\t{Mode(mode)}\t{Hex(x)}\t-\t{Hex(Extended80.SquareRoot(x, mode))}");
    var third = Extended80.Divide(x, Extended80.FromInt64(3), mode);
    Console.WriteLine($"FloatConvert.f64\t{Mode(mode)}\t{Hex(third)}\t-\t{D(third.ToDouble(mode))}");
    Console.WriteLine($"FloatConvert.f32\t{Mode(mode)}\t{Hex(third)}\t-\t{BitConverter.SingleToUInt32Bits(third.ToSingle(mode)):X8}");
    Console.WriteLine($"FloatToInt.i64\t{Mode(mode)}\t{Hex(x)}\t-\t{x.ToInt64(mode)?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
  }

  foreach (var value in new[] { 2.5, 3.5, -2.5, 2.1, 2.9, -2.1 }) {
    var x = Extended80.FromDouble(value);
    Console.WriteLine($"FloatToInt.i64\t{Mode(mode)}\t{Hex(x)}\t-\t{x.ToInt64(mode)?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
  }
}

var specials = new[] { Extended80.PositiveInfinity, Extended80.NegativeInfinity, Extended80.One, Extended80.Zero, Extended80.NegativeZero, Extended80.NaN };
foreach (var a in specials)
  foreach (var b in specials) {
    Console.WriteLine($"FAdd.f80\trne\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Add(a, b))}");
    Console.WriteLine($"FSub.f80\trne\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Subtract(a, b))}");
    Console.WriteLine($"FMul.f80\trne\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Multiply(a, b))}");
    Console.WriteLine($"FDiv.f80\trne\t{Hex(a)}\t{Hex(b)}\t{Hex(Extended80.Divide(a, b))}");
    Console.WriteLine($"FCmp\t-\t{Hex(a)}\t{Hex(b)}\t{Extended80.Compare(a, b)?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
  }
