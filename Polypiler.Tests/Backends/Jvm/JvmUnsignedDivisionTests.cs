using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// An unsigned number divided by a constant is a shift, a mask or a division of <c>long</c> (#4279), which HotSpot
/// compiles to a multiplication. The oracles are the unsigned arithmetic of .NET and the verifier of java.
/// </summary>
[TestFixture]
public sealed class JvmUnsignedDivisionTests {

  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _w = L("w", IrType.U64);

  private static readonly uint[] _divisors = [1, 2, 3, 4, 10, 65_521, int.MaxValue, 1U << 31, (1U << 31) + 1, uint.MaxValue];
  private static readonly ulong[] _wideDivisors = [1, 2, 3, 1UL << 32, long.MaxValue, 1UL << 63, (1UL << 63) + 1, ulong.MaxValue];

  /// <summary>Test design 1: every quotient and remainder at the ends of the types and around each divisor.</summary>
  [Test]
  public void EveryQuotient_IsTheOneOfDotNet() {
    uint[] values = [0, 1, int.MaxValue, 1U << 31, uint.MaxValue, .. _divisors.SelectMany(divisor => new[] { divisor - 1, divisor, unchecked(divisor + 1) })];
    ulong[] wideValues = [0, 1, long.MaxValue, 1UL << 63, ulong.MaxValue, .. _wideDivisors.SelectMany(divisor => new[] { divisor - 1, divisor, unchecked(divisor + 1) })];
    var functions = new List<IrFunction>();
    var expected = new List<string>();
    foreach (var (divisor, index) in _divisors.Select((divisor, index) => (divisor, index))) {
      functions.Add(Function($"d{index}", IrType.U32, [_u], new IrReturn(Bin(IrBinaryOp.Divide, R(_u), U32(divisor)))));
      functions.Add(Function($"r{index}", IrType.U32, [_u], new IrReturn(Bin(IrBinaryOp.Remainder, R(_u), U32(divisor)))));
      expected.AddRange(values.Select(value => string.Create(CultureInfo.InvariantCulture, $"{value} {divisor} {value / divisor} {value % divisor}")));
    }

    foreach (var (divisor, index) in _wideDivisors.Select((divisor, index) => (divisor, index))) {
      functions.Add(Function($"q{index}", IrType.U64, [_w], new IrReturn(Bin(IrBinaryOp.Divide, R(_w), new IrConst(IrType.U64, unchecked((long)divisor))))));
      functions.Add(Function($"m{index}", IrType.U64, [_w], new IrReturn(Bin(IrBinaryOp.Remainder, R(_w), new IrConst(IrType.U64, unchecked((long)divisor))))));
      expected.AddRange(wideValues.Select(value => string.Create(CultureInfo.InvariantCulture, $"{value} {divisor} {value / divisor} {value % divisor}")));
    }

    var printed = RunHarness(JvmEmitter.Emit(new("Quotients", functions)), $$"""
      public class Harness {
        public static void main(String[] args) throws Exception {
          String[] divisors = "{{string.Join(' ', _divisors)}}".split(" "), wide = "{{string.Join(' ', _wideDivisors)}}".split(" ");
          for (int i = 0; i < divisors.length; ++i)
            for (String value : "{{string.Join(' ', values)}}".split(" "))
              System.out.println(value + " " + divisors[i] + " " + of("d" + i, value) + " " + of("r" + i, value));
          for (int i = 0; i < wide.length; ++i)
            for (String value : "{{string.Join(' ', wideValues)}}".split(" "))
              System.out.println(value + " " + wide[i] + " " + ofWide("q" + i, value) + " " + ofWide("m" + i, value));
        }
        static String of(String name, String value) throws Exception {
          return Integer.toUnsignedString((int)Quotients.class.getMethod(name, int.class).invoke(null, Integer.parseUnsignedInt(value)));
        }
        static String ofWide(String name, String value) throws Exception {
          return Long.toUnsignedString((long)Quotients.class.getMethod(name, long.class).invoke(null, Long.parseUnsignedLong(value)));
        }
      }
      """);
    Assert.That(printed.Split('\n', StringSplitOptions.TrimEntries), Is.EqualTo(expected));
  }

  private static IEnumerable<TestCaseData> Shapes() {
    IEnumerable<(IrLocal Value, ulong Divisor, string Quotient, string Remainder)> cases = [
      (_u, 1, "iload_0 ireturn", "iload_0 iconst_0 iand ireturn"),
      (_u, 2, "iload_0 iconst_1 iushr ireturn", "iload_0 iconst_1 iand ireturn"),
      (_u, 1UL << 31, "iload_0 bipush iushr ireturn", "iload_0 ldc iand ireturn"),
      (_u, 3, "iload_0 i2l ldc2_w land ldc2_w ldiv l2i ireturn", "iload_0 i2l ldc2_w land ldc2_w lrem l2i ireturn"),
      (_u, int.MaxValue, "iload_0 i2l ldc2_w land ldc2_w ldiv l2i ireturn", "iload_0 i2l ldc2_w land ldc2_w lrem l2i ireturn"),
      (_u, (1UL << 31) + 1, "iload_0 ldc invokestatic ireturn", "iload_0 ldc invokestatic ireturn"),
      (_w, 1UL << 32, "lload_0 bipush lushr lreturn", "lload_0 ldc2_w land lreturn"),
      (_w, 1UL << 63, "lload_0 bipush lushr lreturn", "lload_0 ldc2_w land lreturn"),
      (_w, 3, "lload_0 ldc2_w invokestatic lreturn", "lload_0 ldc2_w invokestatic lreturn"),
      (_w, ulong.MaxValue, "lload_0 ldc2_w invokestatic lreturn", "lload_0 ldc2_w invokestatic lreturn")
    ];
    return cases.Select(entry => new TestCaseData(entry.Value, entry.Divisor, entry.Quotient, entry.Remainder).SetArgDisplayNames(entry.Value.Type.ToString(), entry.Divisor.ToString(CultureInfo.InvariantCulture)));
  }

  private static string Code(IrLocal value, IrBinaryOp op, IrExpr divisor, params IrLocal[] more)
    => string.Join(' ', JvmMethodLengths.Instructions(new("Quotients", [Function("F", value.Type, [value, .. more], new IrReturn(Bin(op, R(value), divisor)))])).Single(method => method.Key.StartsWith('F')).Value);

  /// <summary>Test design 1, 2: a power of two, another constant up to the largest int, one that uses the sign bit.</summary>
  [TestCaseSource(nameof(Shapes))]
  public void AConstantDivisor_ChoosesTheInstructions(object value, ulong divisor, string quotient, string remainder) {
    var number = (IrLocal)value;
    var constant = new IrConst(number.Type, unchecked((long)divisor));
    Assert.Multiple(() => {
      Assert.That(Code(number, IrBinaryOp.Divide, constant), Is.EqualTo(quotient));
      Assert.That(Code(number, IrBinaryOp.Remainder, constant), Is.EqualTo(remainder));
    });
  }

  /// <summary>Test design 2, 3: a variable is tested for zero and goes to the library; a constant zero throws.</summary>
  [Test]
  public void AVariableAndAZero_AreDividedAsBefore() {
    var by = L("by", IrType.U32);
    Assert.That(Code(_u, IrBinaryOp.Divide, R(by), by), Does.Contain("invokestatic").And.Not.Contain("ldiv"));
    var functions = new[] { Function("F", IrType.U32, [_u, by], new IrReturn(Bin(IrBinaryOp.Remainder, R(_u), R(by)))), Function("G", IrType.U32, [_u], new IrReturn(Bin(IrBinaryOp.Divide, R(_u), U32(0)))) };
    Assert.That(RunHarness(JvmEmitter.Emit(new("Quotients", functions)), """
      public class Harness {
        public static void main(String[] args) {
          System.out.println(Quotients.F(-1, 10));
          try { Quotients.F(1, 0); } catch (ArithmeticException problem) { System.out.println("F"); }
          try { Quotients.G(1); } catch (ArithmeticException problem) { System.out.println("G"); }
        }
      }
      """).Split('\n', StringSplitOptions.TrimEntries), Is.EqualTo(new[] { "5", "F", "G" }));
  }

}
