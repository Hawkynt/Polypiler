using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The wraps, saturations and checks the Perl backend leaves out where the range analysis proves a
/// value already fits (#3526), and the ones it keeps where it does not. Every function runs under
/// perl against the values node gives for the same JavaScript.
/// </summary>
[TestFixture]
public sealed class PerlIntegerRangeTests {

  private static IrModule Module() {
    var a = L("a", IrType.I32);
    var b = L("b", IrType.I32);
    var u = L("u", IrType.U32);
    var w = L("w", IrType.I64);
    var d = L("d", IrType.F64);
    var i = L("i", IrType.I32);
    var array = L("array", IrType.Array(IrType.I32));
    return new IrModule("Ranges", [
      Function("flip", IrType.I32, [a, b], new IrReturn(Bin(IrBinaryOp.Xor, R(a), R(b)))),
      Function("shl", IrType.I32, [a, b], new IrReturn(Bin(IrBinaryOp.ShiftLeft, R(a), R(b)))),
      Function("low", IrType.I32, [u], new IrReturn(new IrConvert(IrType.I32, Bin(IrBinaryOp.And, R(u), C(IrType.U32, 0xFF))))),
      Function("signed", IrType.I32, [u], new IrReturn(new IrConvert(IrType.I32, R(u)))),
      Function("narrow", IrType.I32, [w], new IrReturn(new IrConvert(IrType.I32, new IrConvert(IrType.U32, R(w))))),
      Function("clamp", IrType.I32, [w], new IrReturn(new IrConvert(IrType.I32, new IrConvert(IrType.F64, R(w)), IrConversion.Saturate))),
      Function("clampu", IrType.I32, [u], new IrReturn(new IrConvert(IrType.I32, new IrConvert(IrType.F64, R(u)), IrConversion.Saturate))),
      Function("clampd", IrType.I32, [a], new IrReturn(new IrConvert(IrType.I32,
        new IrConvert(IrType.F64, Bin(IrBinaryOp.Subtract, new IrConvert(IrType.I64, R(a)), C(IrType.I64, 3000000000))), IrConversion.Saturate))),
      Function("exact", IrType.I32, [w], new IrReturn(new IrConvert(IrType.I32, new IrConvert(IrType.F64, R(w)), IrConversion.Trap))),
      Function("single", IrType.I32, [a], new IrReturn(new IrConvert(IrType.I32, new IrConvert(IrType.F32, R(a)), IrConversion.Saturate))),
      Function("third", IrType.I32, [a], new IrReturn(Bin(IrBinaryOp.Divide, R(a), I(3)))),
      Function("negate", IrType.I32, [a], new IrReturn(Bin(IrBinaryOp.Divide, R(a), I(-1)))),
      Function("twice", IrType.Bool, [i], new IrReturn(Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, R(i)), new IrConvert(IrType.F64, R(i))))),
      Function("bounded", IrType.Bool, [i], new IrReturn(IndexTest(Bin(IrBinaryOp.And, R(i), I(1023))))),
      Function("unbounded", IrType.Bool, [i], new IrReturn(IndexTest(R(i)))),
      Function("nan", IrType.Bool, [d], new IrReturn(Bin(IrBinaryOp.Equal, R(d), R(d)))),
      Function("at", IrType.I32, [array, i], new IrReturn(new IrArrayLoad(R(array), R(i)))),
      Bitwise("xoru", IrBinaryOp.Xor), Bitwise("andu", IrBinaryOp.And), Bitwise("oru", IrBinaryOp.Or),
    ]);
  }

  /// <summary>The NaN test of the index <c>t + 1</c>, computed in i64: <c>(double)(int)(t + 1) == (double)(t + 1)</c>.</summary>
  private static IrBinary IndexTest(IrExpr t) {
    var next = Bin(IrBinaryOp.Add, new IrConvert(IrType.I64, t), C(IrType.I64, 1));
    return new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.F64, new IrConvert(IrType.I32, next)), new IrConvert(IrType.F64, next));
  }

  /// <summary>u32(op_i32(i32(p), i32(q))) of two u32, as <c>(p ^ q) &gt;&gt;&gt; 0</c> imports: the wraps O0001 drops (#3648).</summary>
  private static IrFunction Bitwise(string name, IrBinaryOp op) {
    var p = L("p", IrType.U32);
    var q = L("q", IrType.U32);
    return Function(name, IrType.U32, [p, q], new IrReturn(new IrConvert(IrType.U32, Bin(op, new IrConvert(IrType.I32, R(p)), new IrConvert(IrType.I32, R(q))))));
  }

  /// <summary>The body of one emitted sub, from its <c>sub</c> line to the next.</summary>
  private static string Sub(string source, string name) {
    var start = source.IndexOf($"sub {name} ", StringComparison.Ordinal);
    Assert.That(start, Is.GreaterThanOrEqualTo(0), source);
    var end = source.IndexOf("\nsub ", start + 1, StringComparison.Ordinal);
    return end < 0 ? source[start..] : source[start..end];
  }

  [Test]
  public void Emission_DropsTheWrapsTheRangesProve_AndKeepsTheOthers() {
    var source = Legalized(Module());
    TestContext.Out.WriteLine(source);
    Assert.Multiple(() => {
      Assert.That(Sub(source, "flip"), Does.Not.Contain("0xFFFFFFFF"), "^ of two int32 stays int32");
      Assert.That(Sub(source, "shl"), Does.Contain("0xFFFFFFFF"), "<< leaves the range");
      Assert.That(Sub(source, "low"), Does.Not.Contain("0x80000000"), "a byte is an int32");
      Assert.That(Sub(source, "signed"), Does.Contain("0x80000000"), "a uint32 is not");
      Assert.That(Sub(source, "twice"), Does.Contain("return 1;"), "an integer is never NaN");
      Assert.That(Sub(source, "bounded"), Does.Contain("return 1;"), "a computed index that fits is itself");
      Assert.That(Sub(source, "unbounded"), Does.Contain(" == "), "one that may wrap is compared");
      Assert.That(Sub(source, "nan"), Does.Contain("$d == $d"), "a double may be");
      Assert.That(Sub(source, "third"), Does.Not.Contain("-2147483648"), "only -1 overflows a quotient");
      Assert.That(Sub(source, "negate"), Does.Contain("-2147483648"), "-1 does");
      Assert.That(Sub(source, "narrow").Split("0xFFFFFFFF").Length, Is.EqualTo(2), "one wrap of the two");
      Assert.That(Sub(source, "clampu"), Does.Not.Contain("int("), "a double of an integer saturates as the integer");
      Assert.That(Sub(source, "clampd"), Does.Not.Contain("int("), "below int32 as well");
      Assert.That(Sub(source, "clamp"), Does.Contain("int("), "a long beyond 2^53 is not exact as a double");
      foreach (var bitwise in new[] { "xoru", "andu", "oru" })
        Assert.That(Sub(source, bitwise), Does.Not.Contain("0x80000000").And.Not.Contain("0xFFFFFFFF"), $"{bitwise}: the operator on the words (#3648)");
    });
  }

  [Test]
  public void Values_AgreeWithNode() {
    var module = Module();
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    // The expected values are what node prints for the same JavaScript: (0x7fffffff ^ -1), (0x40000000 << 1),
    // (0x12345678 & 0xFF) | 0, 0xFFFFFFFF | 0, (2**32 + 5) | 0, (-7 / 3) | 0. The IR's division traps on
    // the quotient int32 cannot hold, and so does a load outside the array, where JavaScript reads undefined.
    RunPerl(Legalized(module), "Ranges", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
      sub dies { my ($code, $what) = @_; die "$what: did not die\n" if eval { $code->(); 1 }; }
      is(Ranges::flip(0x7fffffff, -1), -2147483648, 'xor');
      is(Ranges::flip(-2147483648, -1), 2147483647, 'xor min');
      is(Ranges::shl(0x40000000, 1), -2147483648, 'shl wraps');
      is(Ranges::shl(3, 30), -1073741824, 'shl wraps 3');
      is(Ranges::shl(1, 30), 1073741824, 'shl inside');
      is(Ranges::low(0x12345678), 120, 'low byte');
      is(Ranges::low(0xFFFFFFFF), 255, 'low byte of the max');
      is(Ranges::signed(0xFFFFFFFF), -1, 'uint32 max');
      is(Ranges::signed(0x7FFFFFFF), 2147483647, 'int32 max');
      is(Ranges::signed(0x80000000), -2147483648, 'int32 max + 1');
      is(Ranges::narrow(4294967301), 5, '2^32 + 5');
      is(Ranges::narrow(0xFFFFFFFF), -1, '2^32 - 1');
      is(Ranges::narrow(-1), -1, 'minus one');
      is(Ranges::clamp(2**40), 2147483647, 'saturate up');
      is(Ranges::clamp(-2**40), -2147483648, 'saturate down');
      is(Ranges::clamp(2147483647), 2147483647, 'int32 max');
      is(Ranges::clamp(2147483648), 2147483647, 'int32 max + 1');
      is(Ranges::clamp(-2147483649), -2147483648, 'int32 min - 1');
      is(Ranges::clamp(5), 5, 'inside');
      is(Ranges::clampu(0xFFFFFFFF), 2147483647, 'uint32 max saturates');
      is(Ranges::clampu(2147483647), 2147483647, 'int32 max');
      is(Ranges::clampu(2147483648), 2147483647, 'int32 max + 1');
      is(Ranges::clampu(7), 7, 'small');
      is(Ranges::clampd(0), -2147483648, 'saturates down');
      is(Ranges::clampd(852516351), -2147483648, 'int32 min - 1');
      is(Ranges::clampd(852516352), -2147483648, 'int32 min');
      is(Ranges::clampd(852516353), -2147483647, 'int32 min + 1');
      is(Ranges::clampd(2147483647), -852516353, 'inside');
      is(Ranges::exact(-2147483648), -2147483648, 'exact min');
      dies(sub { Ranges::exact(2147483648) }, 'exact max + 1');
      dies(sub { Ranges::exact(-2147483649) }, 'exact min - 1');
      is(Ranges::single(16777216), 16777216, 'a float holds 2^24');
      is(Ranges::single(16777217), 16777216, 'a float rounds 2^24 + 1');
      is(Ranges::single(-16777217), -16777216, 'a float rounds -2^24 - 1');
      is(Ranges::single(2147483647), 2147483647, 'int32 max rounds up to 2^31 and saturates');
      is(Ranges::third(-7), -2, 'truncates toward zero');
      is(Ranges::third(2147483647), 715827882, 'third of the max');
      is(Ranges::third(-2147483648), -715827882, 'third of the min');
      dies(sub { Ranges::negate(-2147483648) }, 'min / -1 traps, as the IR says');
      is(Ranges::negate(5), -5, 'negate');
      is(Ranges::twice(7), 1, 'an integer equals itself');
      is(Ranges::bounded(-1), 1, 'the last bounded index');
      is(Ranges::unbounded(2147483646) ? 1 : 0, 1, 'the last index of int32');
      is(Ranges::unbounded(2147483647) ? 1 : 0, 0, 'one more wraps');
      is(Ranges::nan(1.5), 1, 'a number equals itself');
      is(Ranges::nan(unpack('d', pack('Q', 9221120237041090560))) ? 1 : 0, 0, 'NaN does not');
      is(Ranges::at([1, 2, 3], 2), 3, 'last element');
      is(Ranges::at([1, 2, 3], 0), 1, 'first element');
      dies(sub { Ranges::at([1, 2, 3], 3) }, 'one past the end');
      dies(sub { Ranges::at([1, 2, 3], -1) }, 'one before the start');
      is(Ranges::xoru(0, 0), 0, "xoru 0 0");
      is(Ranges::xoru(0, 2147483647), 2147483647, "xoru 0 2147483647");
      is(Ranges::xoru(0, 2147483648), 2147483648, "xoru 0 2147483648");
      is(Ranges::xoru(0, 4294967295), 4294967295, "xoru 0 4294967295");
      is(Ranges::xoru(2147483647, 0), 2147483647, "xoru 2147483647 0");
      is(Ranges::xoru(2147483647, 2147483647), 0, "xoru 2147483647 2147483647");
      is(Ranges::xoru(2147483647, 2147483648), 4294967295, "xoru 2147483647 2147483648");
      is(Ranges::xoru(2147483647, 4294967295), 2147483648, "xoru 2147483647 4294967295");
      is(Ranges::xoru(2147483648, 0), 2147483648, "xoru 2147483648 0");
      is(Ranges::xoru(2147483648, 2147483647), 4294967295, "xoru 2147483648 2147483647");
      is(Ranges::xoru(2147483648, 2147483648), 0, "xoru 2147483648 2147483648");
      is(Ranges::xoru(2147483648, 4294967295), 2147483647, "xoru 2147483648 4294967295");
      is(Ranges::xoru(4294967295, 0), 4294967295, "xoru 4294967295 0");
      is(Ranges::xoru(4294967295, 2147483647), 2147483648, "xoru 4294967295 2147483647");
      is(Ranges::xoru(4294967295, 2147483648), 2147483647, "xoru 4294967295 2147483648");
      is(Ranges::xoru(4294967295, 4294967295), 0, "xoru 4294967295 4294967295");
      is(Ranges::andu(0, 0), 0, "andu 0 0");
      is(Ranges::andu(0, 2147483647), 0, "andu 0 2147483647");
      is(Ranges::andu(0, 2147483648), 0, "andu 0 2147483648");
      is(Ranges::andu(0, 4294967295), 0, "andu 0 4294967295");
      is(Ranges::andu(2147483647, 0), 0, "andu 2147483647 0");
      is(Ranges::andu(2147483647, 2147483647), 2147483647, "andu 2147483647 2147483647");
      is(Ranges::andu(2147483647, 2147483648), 0, "andu 2147483647 2147483648");
      is(Ranges::andu(2147483647, 4294967295), 2147483647, "andu 2147483647 4294967295");
      is(Ranges::andu(2147483648, 0), 0, "andu 2147483648 0");
      is(Ranges::andu(2147483648, 2147483647), 0, "andu 2147483648 2147483647");
      is(Ranges::andu(2147483648, 2147483648), 2147483648, "andu 2147483648 2147483648");
      is(Ranges::andu(2147483648, 4294967295), 2147483648, "andu 2147483648 4294967295");
      is(Ranges::andu(4294967295, 0), 0, "andu 4294967295 0");
      is(Ranges::andu(4294967295, 2147483647), 2147483647, "andu 4294967295 2147483647");
      is(Ranges::andu(4294967295, 2147483648), 2147483648, "andu 4294967295 2147483648");
      is(Ranges::andu(4294967295, 4294967295), 4294967295, "andu 4294967295 4294967295");
      is(Ranges::oru(0, 0), 0, "oru 0 0");
      is(Ranges::oru(0, 2147483647), 2147483647, "oru 0 2147483647");
      is(Ranges::oru(0, 2147483648), 2147483648, "oru 0 2147483648");
      is(Ranges::oru(0, 4294967295), 4294967295, "oru 0 4294967295");
      is(Ranges::oru(2147483647, 0), 2147483647, "oru 2147483647 0");
      is(Ranges::oru(2147483647, 2147483647), 2147483647, "oru 2147483647 2147483647");
      is(Ranges::oru(2147483647, 2147483648), 4294967295, "oru 2147483647 2147483648");
      is(Ranges::oru(2147483647, 4294967295), 4294967295, "oru 2147483647 4294967295");
      is(Ranges::oru(2147483648, 0), 2147483648, "oru 2147483648 0");
      is(Ranges::oru(2147483648, 2147483647), 4294967295, "oru 2147483648 2147483647");
      is(Ranges::oru(2147483648, 2147483648), 2147483648, "oru 2147483648 2147483648");
      is(Ranges::oru(2147483648, 4294967295), 4294967295, "oru 2147483648 4294967295");
      is(Ranges::oru(4294967295, 0), 4294967295, "oru 4294967295 0");
      is(Ranges::oru(4294967295, 2147483647), 4294967295, "oru 4294967295 2147483647");
      is(Ranges::oru(4294967295, 2147483648), 4294967295, "oru 4294967295 2147483648");
      is(Ranges::oru(4294967295, 4294967295), 4294967295, "oru 4294967295 4294967295");
      """);
  }

  private static void RunPerl(string moduleSource, string packageName, string driverBody) {
    var dir = Path.Combine(Path.GetTempPath(), "polypiler-perl-ranges-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try {
      File.WriteAllText(Path.Combine(dir, packageName + ".pm"), moduleSource);
      var script = Path.Combine(dir, "run.pl");
      File.WriteAllText(script, $"use strict;\nuse warnings;\nuse lib '.';\nuse {packageName};\n{driverBody}\nprint \"ok\\n\";\n");
      var psi = new ProcessStartInfo(PerlTool.Executable) {
        WorkingDirectory = dir,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
      };
      psi.ArgumentList.Add(script);
      using var process = Process.Start(psi)!;
      var stdout = process.StandardOutput.ReadToEnd();
      var stderr = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, stdout.Trim(), stderr), Is.EqualTo((0, "ok", "")), $"{stderr}\n--- pm ---\n{moduleSource}");
    } finally {
      Directory.Delete(dir, true);
    }
  }

}
