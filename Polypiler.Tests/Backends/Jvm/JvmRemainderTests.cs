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
/// The remainder of a small dividend by a constant takes no division (#4748): it is the dividend, a mask, or one or two
/// comparisons with a subtraction. The oracles are the remainder of .NET and the verifier of java.
/// </summary>
[TestFixture]
public sealed class JvmRemainderTests {

  private static readonly string[] _divisions = ["irem", "lrem", "invokestatic"];

  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);

  private static IrConst Const(IrType type, long value) => new(type, value);

  private static IrBinary Mod(IrExpr left, long divisor) => Bin(IrBinaryOp.Remainder, left, Const(left.Type, divisor));

  private static IrBinary Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrAssign Raise(IrLocal local, int by) => new(local, Plus(R(local), I(by)));

  private static string[] Lines(string printed) => printed.Split('\n', StringSplitOptions.TrimEntries);

  private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

  // --------------------------------------------------------- Checksums

  /// <summary>Two sums over the bytes of an array, each with its remainder at once as in Fletcher's, or behind both as in Adler's.</summary>
  private static IrFunction Sums(string name, IrType type, long divisor, bool isAdler) {
    var (data, at, a, b, value) = (L("data", IrType.Array(IrType.U8)), L("at", IrType.I32), L("a", type), L("b", type), L("value", type));
    IrStmt[] steps = isAdler
      ? [new IrAssign(a, Plus(R(a), R(value))), new IrAssign(b, Plus(R(b), R(a))), new IrAssign(a, Mod(R(a), divisor)), new IrAssign(b, Mod(R(b), divisor))]
      : [new IrAssign(a, Mod(Plus(R(a), R(value)), divisor)), new IrAssign(b, Mod(Plus(R(b), R(a)), divisor))];
    return Function(name, IrType.I64, [data],
      new IrDeclare(a, Const(type, 1)),
      new IrDeclare(b, Const(type, 0)),
      new IrDeclare(at, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(at), new IrArrayLength(R(data))), Block([new IrDeclare(value, new IrConvert(type, new IrArrayLoad(R(data), R(at)), IrConversion.Wrap)), .. steps]), Block(Raise(at, 1))),
      new IrReturn(Plus(Bin(IrBinaryOp.Multiply, new IrConvert(IrType.I64, R(b), IrConversion.Wrap), I64(1L << 32)), new IrConvert(IrType.I64, R(a), IrConversion.Wrap))));
  }

  private static long Sums(byte[] data, long divisor, bool isAdler) {
    var (a, b) = (1L, 0L);
    foreach (var value in data)
      if (isAdler) {
        a += value;
        b += a;
        a %= divisor;
        b %= divisor;
      } else {
        a = (a + value) % divisor;
        b = (b + a) % divisor;
      }

    return (b << 32) + a;
  }

  /// <summary>Test design 1: the sums of Fletcher and Adler are those of .NET and take no division.</summary>
  [Test]
  public void TheSumsOfAChecksum_TakeNoDivision() {
    var cases = new[] { IrType.I32, IrType.U32, IrType.I64, IrType.U64 }.SelectMany(type => new long[] { 255, 257, 65_521 }.SelectMany(divisor => new[] { false, true }.Select(isAdler => (type, divisor, isAdler)))).ToList();
    var module = new IrModule("Sums", [.. cases.Select((entry, index) => Sums($"f{index}", entry.type, entry.divisor, entry.isAdler))]);
    byte[][] inputs = [[], [255], [.. Enumerable.Repeat((byte)255, 300)], [.. Enumerable.Range(0, 300).Select(index => (byte)(index * index * 7 + index))]];
    var expected = cases.SelectMany(entry => inputs.Select(input => Text(Sums(input, entry.divisor, entry.isAdler))));
    Assert.That(JvmMethodLengths.Instructions(module).Where(method => method.Key[0] == 'f').SelectMany(method => method.Value).Intersect(_divisions), Is.Empty);
    Assert.That(Lines(RunHarness(JvmEmitter.Emit(module), $$"""
      public class Harness {
        public static void main(String[] args) throws Exception {
          String[] inputs = { {{string.Join(", ", inputs.Select(input => $"\"{Convert.ToHexString(input)}\""))}} };
          for (int f = 0; f < {{cases.Count}}; ++f)
            for (String input : inputs)
              System.out.println(Sums.class.getMethod("f" + f, byte[].class).invoke(null, (Object)java.util.HexFormat.of().parseHex(input)));
        }
      }
      """)), Is.EqualTo(expected));
  }

  // --------------------------------------------------------- Limits

  /// <summary><c>x % divisor</c> where <c>x</c> is from 0 to the limit, and -1 elsewhere.</summary>
  private static IrFunction Below(string name, IrType type, ulong limit, ulong divisor) {
    var x = L("x", type);
    var isSmall = Bin(IrBinaryOp.LessOrEqual, R(x), Const(type, unchecked((long)limit)));
    return Function(name, IrType.I64, [x],
      new IrIf(type.IsSigned ? Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.GreaterOrEqual, R(x), Const(type, 0)), isSmall) : isSmall, Block(new IrReturn(new IrConvert(IrType.I64, Mod(R(x), unchecked((long)divisor)), IrConversion.Wrap))), null),
      new IrReturn(I64(-1)));
  }

  private static IEnumerable<TestCaseData> Limits() {
    const ulong Large = (1UL << 30) + 1, Wide = (1UL << 62) + 1;
    (IrType Type, ulong Limit, ulong Divisor, string Code)[] cases = [
      .. ((IrType[])[IrType.I32, IrType.U32, IrType.I64, IrType.U64]).SelectMany(type => new (IrType, ulong, ulong, string)[] {
        (type, 4, 5, ""), (type, 5, 5, "sub"), (type, 9, 5, "sub"), (type, 10, 5, "sub sub"), (type, 14, 5, "sub sub"), (type, 15, 5, "rem"),
        (type, 7, 1, "and"), (type, 7, 8, ""), (type, 8, 8, "and"), (type, 1_000, 8, "and")
      }),
      (IrType.U32, int.MaxValue, Large, "sub"), (IrType.U32, 1UL << 31, Large, "rem"), (IrType.U32, uint.MaxValue, 1UL << 31, "and"),
      (IrType.U32, (1UL << 31) + 4, (1UL << 31) + 5, ""), (IrType.U64, long.MaxValue, Wide, "sub"), (IrType.U64, 1UL << 63, Wide, "invokestatic")
    ];
    return cases.Select(entry => new TestCaseData(entry.Type, entry.Limit, entry.Divisor, entry.Code).SetArgDisplayNames(entry.Type.ToString(), Text(unchecked((long)entry.Limit)), Text(unchecked((long)entry.Divisor))));
  }

  /// <summary>Test design 2, 3 and 4: the largest dividend on each side of every limit, and the values around the multiples of the divisor.</summary>
  [TestCaseSource(nameof(Limits))]
  public void TheLargestDividend_ChoosesTheInstructions(object of, ulong limit, ulong divisor, string code) {
    var type = (IrType)of;
    var module = new IrModule("Limits", [Below("f", type, limit, divisor)]);
    ulong[] values = [.. ((ulong[])[0, 1, divisor - 1, divisor, divisor + 1, 2 * divisor - 1, 2 * divisor, 2 * divisor + 1, 3 * divisor - 1, limit - 1, limit]).Where(value => value <= limit).Distinct()];
    var instructions = JvmMethodLengths.Instructions(module).Single(method => method.Key[0] == 'f').Value;
    // The comparison of an unsigned number with the limit is a call too, the first one.
    var behind = type.IsSigned ? instructions : instructions.SkipWhile(instruction => instruction != "invokestatic").Skip(1);
    var (java, parse) = type.IsLong ? ("long", "Long.parseUnsignedLong") : ("int", "Integer.parseUnsignedInt");
    Assert.Multiple(() => {
      Assert.That(string.Join(' ', behind.Where(instruction => instruction is "isub" or "lsub" or "irem" or "lrem" or "iand" or "invokestatic" || (instruction == "land" && code == "and")).Select(instruction => instruction == "invokestatic" ? instruction : instruction[1..])), Is.EqualTo(code));
      Assert.That(Lines(RunHarness(JvmEmitter.Emit(module), $$"""
        public class Harness {
          public static void main(String[] args) {
            for (String value : "{{string.Join(' ', values)}}".split(" "))
              System.out.println(Limits.f(({{java}}){{parse}}(value)));
          }
        }
        """)), Is.EqualTo(values.Select(value => Text((long)(value % divisor)))));
    });
  }

  /// <summary>Test design 4: a constant of the module is the number it stands for, as the divisor of a sum too.</summary>
  [Test]
  public void ANamedConstant_IsItsNumber() {
    var modulus = new IrModuleConst("Modulus", IrType.I32, [251]);
    var sum = L("sum", IrType.I32);
    var module = new IrModule("Named", [Function("f", IrType.I32, [_n],
      new IrDeclare(sum, I(0)),
      new IrDeclare(_i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), R(_n)), Block(new IrAssign(sum, Bin(IrBinaryOp.Remainder, Plus(R(sum), I(250)), new IrConstRef(modulus)))), Block(Raise(_i, 1))),
      new IrReturn(R(sum)))]) { Constants = [modulus] };
    Assert.That(JvmMethodLengths.Instructions(module).SelectMany(method => method.Value).Intersect(_divisions), Is.Empty);
    Assert.That(Lines(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) { for (int n : new int[] { 0, 1, 2, 300 }) System.out.println(Named.f(n)); }
      }
      """)), Is.EqualTo(new[] { 0, 1, 2, 300 }.Select(n => Text(250L * n % 251))));
  }

  // --------------------------------------------------------- Places

  private static IEnumerable<TestCaseData> Places() {
    var (run, twice) = (L("run", IrType.Function(new IrFunctionType([], IrType.Void))), Mod(R(_n), 5));
    var counts = new IrAssign(_n, Plus(R(_n), I(1)));
    IEnumerable<(string Name, IrStmt[] Body, int Expected)> cases = [
      // n counts the passes of a loop that ends when i, 3 in front of it, is a multiple of 5: 12, 21, 30.
      ("the condition of a while", [new IrDeclare(_i, I(3)), new IrAssign(_n, I(0)), new IrWhile(Bin(IrBinaryOp.NotEqual, Mod(R(_i), 5), I(0)), Block(Raise(_i, 9), counts)), new IrReturn(R(_n))], 3),
      ("the condition of a do", [new IrDeclare(_i, I(3)), new IrAssign(_n, I(0)), new IrDoWhile(Block(Raise(_i, 9), counts), Bin(IrBinaryOp.NotEqual, Mod(R(_i), 5), I(0))), new IrReturn(R(_n))], 3),
      ("the condition of a for", [new IrDeclare(_i, I(3)), new IrAssign(_n, I(0)), new IrFor(Bin(IrBinaryOp.NotEqual, Mod(R(_i), 5), I(0)), Block(counts), Block(Raise(_i, 9))), new IrReturn(R(_n))], 3),
      ("behind a write beside it", [new IrDeclare(_i, I(4)), new IrReturn(Plus(Bin(IrBinaryOp.Multiply, new IrStep(R(_i), true, true, false), I(10)), Mod(R(_i), 5)))], 40),
      ("a variable a closure writes", [
        new IrDeclare(_i, I(1)), new IrDeclare(run, IrLambda.Of([], IrType.Void, [], Block(Raise(_i, 15)))), new IrExprStmt(new IrInvoke(IrType.Void, R(run), [])), new IrReturn(Mod(R(_i), 5))], 1),
      ("the filter of a handler", [
        new IrDeclare(_i, I(1)),
        new IrTry(Block(Raise(_i, 15), new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("")]))), [new(IrExceptionClass.Exception, null, Bin(IrBinaryOp.Equal, Mod(R(_i), 5), I(1)), Block(new IrReturn(I(7))))], null),
        new IrReturn(I(8))], 7),
      ("one that stands twice", [new IrAssign(_n, I(33)), new IrIf(Bin(IrBinaryOp.Equal, new IrArrayLength(new IrNewArray(IrType.Array(IrType.I32), I(1))), I(0)), Block(new IrAssign(_n, I(3)), new IrReturn(twice)), null), new IrReturn(twice)], 3)
    ];
    return cases.Select(entry => new TestCaseData(entry.Body, entry.Expected).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design 5: what holds in front of a statement is not taken for what holds where the remainder runs.</summary>
  [TestCaseSource(nameof(Places))]
  public void WhereAnotherValueArrives_TheRemainderIsTheOneOfDotNet(object[] body, int expected)
    => Assert.That(RunHarness(JvmEmitter.Emit(new("Places", [Function("f", IrType.I32, [_n], [.. body.Cast<IrStmt>()])])), """
      public class Harness { public static void main(String[] args) { System.out.println(Places.f(0)); } }
      """), Is.EqualTo(Text(expected)));

  /// <summary>Test design 5: a closure that captures knows nothing of what it reads, one that does not is a method of its own.</summary>
  [Test]
  public void AClosure_KnowsItsOwnVariablesAlone() {
    var (own, other) = (L("own", IrType.I32), L("seen", IrType.I32));
    IrLambda Of(IrExpr value, params IrStmt[] before) => IrLambda.Of([], IrType.I32, [.. before.OfType<IrDeclare>().Select(declare => declare.Local)], Block([.. before, new IrReturn(value)]));
    var first = L("first", IrType.Function(new IrFunctionType([], IrType.I32)));
    var (captures, alone) = (Of(Mod(R(other), 5)), Of(Mod(Plus(R(own), I(4)), 5), new IrDeclare(own, I(4))));
    var module = new IrModule("Closures", [Function("f", IrType.I32, [],
      new IrDeclare(other, I(2)),
      new IrDeclare(first, captures),
      new IrAssign(other, I(39)),
      new IrReturn(Plus(Bin(IrBinaryOp.Multiply, new IrInvoke(IrType.I32, R(first), []), I(10)), new IrInvoke(IrType.I32, alone, []))))]);
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness { public static void main(String[] args) { System.out.println(Closures.f()); } }
      """), Is.EqualTo("43"));
  }

  // --------------------------------------------------------- Refusals

  /// <summary>Test design 6: a remainder by a constant zero throws, whatever is known of the dividend.</summary>
  [Test]
  public void AConstantZero_Throws() => Assert.That(RunHarness(JvmEmitter.Emit(new("Zero", [Function("f", IrType.I32, [_n], new IrReturn(Mod(Bin(IrBinaryOp.And, R(_n), I(3)), 0)))])), """
    public class Harness {
      public static void main(String[] args) { try { System.out.println(Zero.f(1)); } catch (ArithmeticException thrown) { System.out.println("thrown"); } }
    }
    """), Is.EqualTo("thrown"));

  /// <summary>Test design 7: a method that is longer than the analysis may take, or has none of them, knows no dividend.</summary>
  [Test]
  public void WithoutAnAnswer_NothingIsKnown() {
    var remainder = Mod(R(_i), 5);
    var body = Block(new IrDeclare(_i, I(3)), new IrReturn(remainder));
    var negative = Block(new IrDeclare(_i, I(-3)), new IrReturn(remainder));
    Assert.Multiple(() => {
      Assert.That(new JvmDividends([], [_i], body).Of(remainder), Is.EqualTo(3));
      Assert.That(new JvmDividends([], [_i], body, 1).Of(remainder), Is.Null);
      Assert.That(new JvmDividends([], [_i], negative).Of(remainder), Is.Null);
      Assert.That(new JvmDividends([], [_i], Block(new IrReturn(R(_i)))).Of(remainder), Is.Null);
      Assert.That(new JvmDividends().Of(remainder), Is.Null);
    });
  }

  /// <summary>Statements inside of an expression are no points the analysis knows.</summary>
  [Test]
  public void AMethodWithStatementsInAnExpression_KnowsNothing() {
    var remainder = Mod(R(_i), 5);
    var body = Block(new IrDeclare(_i, I(3)), new IrReturn(Plus(remainder, new IrBlockValue(Block(Raise(_i, 1)), R(_i)))));
    Assert.That(new JvmDividends([], [_i], body).Of(remainder), Is.Null);
  }

  /// <summary>Test design 4: a remainder written with <c>int</c> has the dividend of the one of <c>long</c>.</summary>
  [Test]
  public void ALongThatFitsAnInt_IsSubtractedOnInt() {
    var module = new IrModule("Low", [Function("f", IrType.I32, [_n],
      new IrIf(Bin(IrBinaryOp.LogicalOr, Bin(IrBinaryOp.Less, R(_n), I(0)), Bin(IrBinaryOp.Greater, R(_n), I(9))), Block(new IrReturn(I(-1))), null),
      new IrReturn(new IrConvert(IrType.I32, Mod(new IrConvert(IrType.I64, R(_n)), 5), IrConversion.Wrap)))]);
    Assert.That(JvmMethodLengths.Instructions(module).Single(method => method.Key[0] == 'f').Value, Does.Contain("isub").And.Not.Contain("i2l").And.Not.Contain("irem"));
  }

}
