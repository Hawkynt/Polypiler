using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptBigIntTests;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>The bits of a floating-point number and the number of its bits in VBScript (#3550), held to the interpreter, which asks .NET.</summary>
[TestFixture]
[Category("EndToEnd")]
public sealed class VBScriptFloatBitsTests {

  private const long LargestBits = 0x7FEFFFFFFFFFFFFF;

  private static IrFunction F(string name, IrLocal parameter, IrExpr result) => Function(name, result.Type, [parameter], new IrReturn(result));

  private static IrIntrinsic Number(IrType type, IrExpr bits) => new(IrIntrinsicOp.BitsFloat, type, [bits]);

  private static IrIntrinsic Bits(IrType type, IrExpr number) => new(IrIntrinsicOp.FloatBits, type, [number]);

  /// <summary>The number of some bits, whether it is negative, which a zero shows by nothing else, and its bits again.</summary>
  private static IrModule Module() {
    var (wide, narrow) = (L("b", IrType.I64), L("b", IrType.I32));
    var x = L("x", IrType.F64);
    var (number, single) = (Number(IrType.F64, R(wide)), Number(IrType.F32, R(narrow)));
    return new("M", [
      F("WideValue", wide, number), F("WideBelow", wide, new IrIntrinsic(IrIntrinsicOp.IsNegative, IrType.Bool, [number])), F("WideAgain", wide, Bits(IrType.I64, number)),
      F("NarrowValue", narrow, new IrConvert(IrType.F64, single)), F("NarrowBelow", narrow, new IrIntrinsic(IrIntrinsicOp.IsNegative, IrType.Bool, [single])), F("NarrowAgain", narrow, Bits(IrType.I32, single)),
      F("Of", x, Bits(IrType.I64, R(x)))
    ]);
  }

  private static readonly string[] _wide = ["WideValue", "WideBelow", "WideAgain"], _narrow = ["NarrowValue", "NarrowBelow", "NarrowAgain"];

  private static IEnumerable<(string, object[])> Calls(IEnumerable<long> wide, IEnumerable<int> narrow)
    => wide.SelectMany(bits => _wide.Select(name => (name, new object[] { bits })))
      .Concat(narrow.SelectMany(bits => _narrow.Select(name => (name, new object[] { bits }))));

  /// <summary>Test design 2 and 5: the limits of each class of numbers, in both signs but for the zero below 0, and the powers of two with their neighbours.</summary>
  [Test]
  public void EveryLimit_HasItsBits() {
    long[] wide = [
      0, 1, 2, 0xFFFFFFFF, 0x100000000, 0xFFFFFFFFFFFFF, 0x10000000000000, 0x10000000000001, 0x3FEFFFFFFFFFFFFF, 0x3FF0000000000000, 0x3FF0000000000001,
      0x4340000000000000, LargestBits - 1, LargestBits, .. Enumerable.Range(0, 41).SelectMany(at => new[] { ((long)at * 51 + 3 << 52) - 1, (long)at * 51 + 3 << 52 })
    ];
    int[] narrow = [0, 1, 2, 0x7FFFFF, 0x800000, 0x800001, 0x3F7FFFFF, 0x3F800000, 0x3F800001, 0x7F7FFFFE, 0x7F7FFFFF, .. Enumerable.Range(1, 25).SelectMany(at => new[] { (at * 10 << 23) - 1, at * 10 << 23 })];
    Compare(Module(), Calls(wide.SelectMany(bits => new[] { bits, bits | long.MinValue }), narrow.SelectMany(bits => new[] { bits, bits | int.MinValue }))
      .Where(call => call.Item2[0] is not (long.MinValue or int.MinValue)));
  }

  /// <summary>Test design 1: random numbers of every exponent.</summary>
  [Test]
  public void ARandomNumber_HasItsBits() {
    var random = new Random(3550);
    var wide = Enumerable.Range(0, 250).Select(_ => random.NextInt64(LargestBits) | (random.Next(2) == 0 ? 0 : long.MinValue));
    var narrow = Enumerable.Range(0, 120).Select(_ => random.Next(0x7F800000) | (random.Next(2) == 0 ? 0 : int.MinValue));
    double[] written = [1, 0.1, -0.1, 3.141592653589793, 1e15, 1e16, 9007199254740991, 1.7e308, -2.5e-300, 1.0 / 3];
    Compare(Module(), Calls(wide, narrow).Concat(written.Select(number => ("Of", new object[] { number }))));
  }

  /// <summary>Test design 5: a -0 has its sign bit where the host tells it from 0, which Wine's cscript does not.</summary>
  [Test]
  public void AZeroBelowZero_HasTheSignTheHostTells() {
    var lines = RunLines(Emit(Module()), """
      Dim told : told = (Left(CStr(-0.0), 1) = "-")
      WScript.Echo CStr(WideBelow(Array(-1, 0, 0, 32768)) = told)
      WScript.Echo CStr(NarrowBelow(-2147483647 - 1) = told)
      WScript.Echo CStr(IsArray(WideAgain(Array(-1, 0, 0, 32768))) = told)
      WScript.Echo CStr((NarrowAgain(-2147483647 - 1) < 0) = told)
      WScript.Echo CStr(WideValue(Array(-1, 0, 0, 32768)) = 0)
      """);
    Assert.That(lines, Is.EqualTo(Enumerable.Repeat("True", 5)));
  }

  /// <summary>Test design 3: an infinity is the largest <c>Double</c> of its sign; its bits of 32 are the infinity's again.</summary>
  [Test]
  public void AnInfinity_IsTheLargestDouble() {
    var module = Module();
    var lines = RunLines(Emit(module), """
      WScript.Echo CStr(WideValue(Array(1, 0, 0, 32752)) = 1.7976931348623157E+308)
      WScript.Echo CStr(WideValue(Array(-1, 0, 0, 16)) = -1.7976931348623157E+308)
      WScript.Echo CStr(NarrowValue(2139095040) = 1.7976931348623157E+308)
      WScript.Echo NarrowAgain(2139095040)
      WScript.Echo NarrowAgain(-8388608)
      """);
    Assert.That(lines, Is.EqualTo(new[] { "True", "True", "True", "2139095040", "-8388608" }));
  }

  /// <summary>Test design 4: the first and the last NaN pattern of each sign.</summary>
  [Test]
  public void ANaN_RaisesAnError() {
    var module = Module();
    const string Driver = """
      Sub nan_of(ByVal f, ByVal b)
        Dim v
        On Error Resume Next
        v = f(b)
        WScript.Echo Err.Source
      End Sub
      nan_of GetRef("WideValue"), Array(1, 1, 0, 32752)
      nan_of GetRef("WideValue"), Array(1, 16777215, 16777215, 32767)
      nan_of GetRef("WideValue"), Array(-1, 16777215, 16777215, 15)
      nan_of GetRef("WideValue"), -1
      nan_of GetRef("NarrowValue"), 2139095041
      nan_of GetRef("NarrowValue"), 2147483647
      nan_of GetRef("NarrowValue"), -8388607
      nan_of GetRef("NarrowValue"), -1
      """;
    Assert.That(RunLines(Emit(module), Driver), Is.EqualTo(Enumerable.Repeat("OverflowException", 8)));
  }

  /// <summary>Test design 6: the logarithms and the exponential of the IR library, bit for bit.</summary>
  [Test]
  public void TheLibraryOnTheBits_GivesTheSameNumber([Values(IrIntrinsicOp.Log2, IrIntrinsicOp.Log, IrIntrinsicOp.Exp)] IrIntrinsicOp op) {
    var x = L("x", IrType.F64);
    var module = VBScriptEmitter.Legalize(new("M", [F("Library", x, new IrIntrinsic(op, IrType.F64, [R(x)]))]), () => PrecomputedImplementations.Module);
    double[] numbers = [1, 2, 3, 0.5, 0.1, 10, 62, 64, 700, 0.6931471805599453];
    Compare(module, numbers.Select(number => ("Library", new object[] { number })));
  }

}
