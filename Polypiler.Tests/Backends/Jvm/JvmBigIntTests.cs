using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.BigInt;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The arbitrary-precision integer on the JVM (#2919): <c>java.math.BigInteger</c>, run by <c>java -Xverify:all</c>
/// on the operands of <see cref="BigIntCases"/> and compared with .NET's <see cref="BigInteger"/>, which CPython confirms.
/// </summary>
[TestFixture]
public sealed class JvmBigIntTests {

  /// <summary>Calls the methods of a class by name, one line of <c>calls.txt</c> each, and prints each outcome.</summary>
  private const string Harness = """
    import java.lang.reflect.*;
    import java.math.BigInteger;
    import java.nio.file.*;
    import java.util.*;
    public class Harness {
      static Object value(String text) {
        String rest = text.substring(1);
        switch (text.charAt(0)) {
          case 'b': return new BigInteger(rest);
          case 'i': return Integer.valueOf(rest);
          case 'l': return Long.valueOf(rest);
          case 'f': return Float.intBitsToFloat(Integer.parseInt(rest));
          default: return Double.longBitsToDouble(Long.parseLong(rest));
        }
      }
      public static void main(String[] args) throws Exception {
        List<String> lines = Files.readAllLines(Paths.get(Harness.class.getProtectionDomain().getCodeSource().getLocation().toURI()).resolve("calls.txt"));
        Map<String, Method> methods = new HashMap<>();
        for (Method method : Class.forName(lines.get(0)).getMethods()) methods.put(method.getName(), method);
        StringBuilder out = new StringBuilder();
        for (String line : lines.subList(1, lines.size())) {
          String[] parts = line.split(" ");
          Object[] values = new Object[parts.length - 1];
          for (int i = 0; i < values.length; ++i) values[i] = value(parts[i + 1]);
          try {
            Object result = methods.get(parts[0]).invoke(null, values);
            out.append(result instanceof Double ? "f " + Double.doubleToLongBits((Double) result) : result instanceof Character ? "" + (int) (Character) result : result).append('\n');
          } catch (InvocationTargetException e) {
            out.append("raise " + e.getCause().getClass().getSimpleName()).append('\n');
          }
        }
        System.out.print(out);
      }
    }
    """;

  private static string Argument(object value) => value switch {
    BigInteger big => "b" + big.ToString(CultureInfo.InvariantCulture),
    int number => "i" + number.ToString(CultureInfo.InvariantCulture),
    ulong number => "l" + unchecked((long)number).ToString(CultureInfo.InvariantCulture),
    float number => "f" + BitConverter.SingleToInt32Bits(number).ToString(CultureInfo.InvariantCulture),
    double number => "d" + BitConverter.DoubleToInt64Bits(number).ToString(CultureInfo.InvariantCulture),
    _ => throw new ArgumentOutOfRangeException(nameof(value))
  };

  /// <summary>The interpreter's outcome as the harness prints it: an unsigned value as the signed one of its bits (a <c>char</c> excepted), both arithmetic traps as Java's one class.</summary>
  private static string Expected(IrModule module, string function, object[] arguments) {
    try {
      return IrInterpreter.Call(module, function, arguments) switch {
        double number => "f " + BitConverter.DoubleToInt64Bits(number).ToString(CultureInfo.InvariantCulture),
        bool truth => truth ? "true" : "false",
        byte number => unchecked((sbyte)number).ToString(CultureInfo.InvariantCulture),
        uint number => unchecked((int)number).ToString(CultureInfo.InvariantCulture),
        ulong number => unchecked((long)number).ToString(CultureInfo.InvariantCulture),
        var number => ((IFormattable)number!).ToString(null, CultureInfo.InvariantCulture)
      };
    } catch (IrException exception) {
      Assert.That(exception.Class.Name, Is.AnyOf("DivideByZeroException", "OverflowException"));
      return "raise ArithmeticException";
    }
  }

  private static void Agrees(IrModule module, IReadOnlyList<(string Function, object[] Arguments)> calls, string profile) {
    var target = JvmProfile.Parse(profile);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    var lines = calls.Select(call => string.Join(' ', call.Arguments.Select(Argument).Prepend(call.Function))).Prepend(module.Name);
    var output = RunHarness([.. JvmEmitter.Emit(module, target), new GeneratedFile("calls.txt", string.Join('\n', lines) + "\n")], Harness).Split('\n');
    Assert.That(output, Has.Length.EqualTo(calls.Count));
    var mismatches = calls.Zip(output, (call, java) => (call, java, expected: Expected(module, call.Function, call.Arguments))).Where(row => row.java != row.expected)
      .Select(row => $"{row.call.Function}({string.Join(", ", row.call.Arguments.Select(BigIntCases.Show))}): java {row.java}, interpreter {row.expected}").ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
  }

  [TestCase("jvm/8"), TestCase("jvm/17"), TestCase("jvm/21")]
  public void EveryOperation_AgreesWithTheInterpreter(string profile) => Agrees(BigIntCases.Module(), [.. BigIntCases.Calls()], profile);

  private static readonly IrType[] _widths = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  [Test]
  public void ATrappingConversion_TakesTheTypesRangeAndNothingBeyond() {
    var a = L("a", IrType.BigInt);
    var module = new IrModule("Fits", [.. _widths.Select(type => Function("To" + type, type, [a], new IrReturn(new IrConvert(type, R(a), IrConversion.Trap))))]);
    var calls = _widths.SelectMany(type => {
      BigInteger least = (BigInteger)IrOperators.Minimum(type), most = (BigInteger)IrOperators.Maximum(type);
      return new[] { least - 1, least, 0, most, most + 1, BigInteger.Pow(2, 200) }.Select(value => ("To" + type, new object[] { value }));
    });
    Agrees(module, [.. calls], "jvm/21");
  }

  [Test]
  public void AConversionFromANarrowType_IsExact() {
    var x = L("x", IrType.I32);
    IrType[] narrow = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.U32];
    var module = new IrModule("Widens", [.. narrow.Select(type => Function("From" + type, IrType.BigInt, [x], new IrReturn(new IrConvert(IrType.BigInt, new IrConvert(type, R(x))))))]);
    Agrees(module, [.. narrow.SelectMany(type => new[] { 0, 1, -1, 127, 128, 65535, int.MinValue }.Select(value => ("From" + type, new object[] { value })))], "jvm/21");
  }

  [Test]
  public void AConversionFromFloatingPoint_TruncatesAndTraps() {
    var (d, f) = (L("d", IrType.F64), L("f", IrType.F32));
    var module = new IrModule("Truncates", [
      Function("Double", IrType.BigInt, [d], new IrReturn(new IrConvert(IrType.BigInt, R(d), IrConversion.Trap))),
      Function("Single", IrType.BigInt, [f], new IrReturn(new IrConvert(IrType.BigInt, R(f), IrConversion.Trap)))
    ]);
    double[] doubles = [-0.0, -2.9, Math.BitDecrement(9223372036854775808.0), 9223372036854775808.0, -9223372036854775808.0, Math.BitDecrement(-9223372036854775808.0), 1e300, double.MaxValue, double.MinValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity];
    float[] singles = [-0.0f, 2.9f, float.MaxValue, float.NaN, float.NegativeInfinity];
    Agrees(module, [.. doubles.Select(value => ("Double", new object[] { value })), .. singles.Select(value => ("Single", new object[] { value }))], "jvm/8");
  }

  [Test]
  public void AComparisonWithZero_ReadsTheSign() {
    var a = L("a", IrType.BigInt);
    IrBinaryOp[] comparisons = [IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];
    var module = new IrModule("Signs", [.. comparisons.Select(op => Function("Is" + op, IrType.Bool, [a], new IrReturn(Bin(op, R(a), new IrBigConst(0)))))]);
    Agrees(module, [.. comparisons.SelectMany(op => new BigInteger[] { 0, 1, -1, BigInteger.Pow(2, 70), -BigInteger.Pow(2, 70) }.Select(value => ("Is" + op, new object[] { value })))], "jvm/21");
    Assert.That(Text(module), Does.Contain("signum").And.Not.Contain("compareTo"));
  }

  private static string Text(IrModule module)
    => string.Concat(JvmEmitter.Emit(module, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Select(file => System.Text.Encoding.Latin1.GetString(file.GetBytes())));

  [Test]
  public void AConstant_IsMadeOnce() {
    BigInteger[] values = [0, 1, 10, 2, long.MaxValue, long.MinValue, (BigInteger)long.MaxValue + 1, (BigInteger)long.MinValue - 1];
    var functions = values.Select((value, index) => Function("C" + index, IrType.BigInt, [], new IrReturn(new IrBigConst(value)))).ToList();
    functions.Add(Function("Again", IrType.BigInt, [], new IrReturn(new IrBigConst(2))));
    var module = new IrModule("Constants", functions);
    Agrees(module, [.. functions.Select(function => (function.Name, Array.Empty<object>()))], "jvm/21");
    Assert.That(Text(module), Does.Contain("$big_5").And.Not.Contain("$big_6"), "a field for each value but 0, 1 and 10, which BigInteger has");
  }

  /// <summary>Two functions of one module share a helper and its constant.</summary>
  [Test]
  public void TwoCallsOfAHelper_WriteItOnce() {
    var (a, u, d) = (L("a", IrType.BigInt), L("u", IrType.U64), L("d", IrType.F64));
    IEnumerable<IrFunction> Pair(string name, IrLocal parameter, IrType result)
      => new[] { "First", "Second" }.Select(prefix => Function(prefix + name, result, [parameter], new IrReturn(new IrConvert(result, R(parameter), IrConversion.Trap))));
    var module = new IrModule("Helpers", [.. Pair("To", a, IrType.U64), .. Pair("From", u, IrType.BigInt), .. Pair("Cut", d, IrType.BigInt)]);
    Agrees(module, [("SecondTo", [BigInteger.Pow(2, 64) - 1]), ("SecondFrom", [ulong.MaxValue]), ("SecondCut", [1e30])], "jvm/21");
  }

  /// <summary>A module with <c>Of(u)</c>, the number of an unsigned word, and <c>Same(u, a)</c>, whether that number equals another one.</summary>
  private static IrModule Words() {
    var (u, a) = (L("u", IrType.U64), L("a", IrType.BigInt));
    return new("Words", [
      Function("Of", IrType.BigInt, [u], new IrReturn(new IrConvert(IrType.BigInt, R(u)))),
      Function("Same", IrType.Bool, [u, a], new IrReturn(Bin(IrBinaryOp.Equal, new IrConvert(IrType.BigInt, R(u)), R(a))))
    ]);
  }

  /// <summary>Each bit stands in its byte, and the number is the one its digits make (#3485).</summary>
  [TestCase("jvm/8"), TestCase("jvm/17"), TestCase("jvm/21")]
  public void AWord_IsTheNumberOfItsBits(string profile) {
    ulong[] words = [0, 1, long.MaxValue, 1UL << 63, (1UL << 63) + 1, ulong.MaxValue, 0x80FF00FE01FD02FC, 0x0123456789ABCDEF, .. Enumerable.Range(0, 64).Select(bit => 1UL << bit), .. Enumerable.Range(0, 63).Select(bit => 1UL << 63 | 1UL << bit)];
    Agrees(Words(), [.. words.Select(word => ("Of", new object[] { word })), .. words.Select(word => ("Same", new object[] { word, (BigInteger)word })), ("Same", [ulong.MaxValue, BigInteger.MinusOne])], profile);
  }

  /// <summary>The conversion adds no 2^64 (#3485); a module that computes with it has it all the same.</summary>
  [Test]
  public void AWord_NeedsNoConstant() {
    var beyond = new IrModule("Beyond", [Function("Beyond", IrType.BigInt, [], new IrReturn(new IrBigConst(BigInteger.One << 64)))]);
    Assert.Multiple(() => {
      Assert.That(Text(Words()), Does.Contain("$bigOfU64").And.Not.Contain("$big_").And.Not.Contain("18446744073709551616"));
      Assert.That(Text(beyond), Does.Contain("$big_1").And.Contain("18446744073709551616").And.Not.Contain("$bigOfU64"));
    });
  }

  /// <summary>An element, a field with and without a constructor and a global are zero, no null, until something is stored.</summary>
  [Test]
  public void TheDefault_IsZero() {
    static IrClassType Class(string name, IrField field, IrConstructor[] constructors) {
      var type = new IrClassType(name) { IsSealed = true };
      type.Define([field]);
      type.Inherit(null, []);
      type.DefineMembers(constructors, [], [], []);
      return type;
    }

    var field = new IrField("Value", IrType.BigInt, false);
    var constructor = new IrConstructor("Holder..ctor");
    var holder = Class("Holder", field, [constructor]);
    var plain = Class("Plain", new IrField("Value", IrType.BigInt, false), []);
    var self = L("this", IrType.Object(holder));
    var (cells, item) = (L("cells", IrType.Array(IrType.BigInt)), L("item", IrType.Object(holder)));
    var state = new IrGlobal("state", IrType.BigInt, null);
    var seeded = new IrGlobal("seeded", IrType.BigInt, new IrBigConst(BigInteger.Pow(2, 80)));
    IrBinary Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);
    var module = new IrModule("Defaults", [
      Function("Holder..ctor", false, IrType.Void, [self], new IrReturn(null)),
      Function("Element", IrType.BigInt, [],
        new IrDeclare(cells, new IrNewArray(IrType.Array(IrType.BigInt), I(3))),
        new IrStore(R(cells), I(1), Plus(new IrArrayLoad(R(cells), I(1)), new IrBigConst(5))),
        new IrReturn(Plus(new IrArrayLoad(R(cells), I(1)), new IrArrayLoad(R(cells), I(2))))),
      Function("Field", IrType.BigInt, [],
        new IrDeclare(item, new IrNew(IrType.Object(holder), constructor, [])),
        new IrFieldStore(R(item), field, Plus(new IrFieldLoad(R(item), field), new IrBigConst(7))),
        new IrReturn(new IrFieldLoad(R(item), field))),
      Function("Global", IrType.BigInt, [], new IrGlobalAssign(state, Plus(new IrGlobalRef(state), new IrGlobalRef(seeded))), new IrReturn(new IrGlobalRef(state)))
    ]) { Types = [holder, plain], Globals = [state, seeded] };

    Assert.That(JvmEmitter.Check(module), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          System.out.println(Defaults.Element() + " " + Defaults.Field() + " " + new Plain().Value + " " + Defaults.Global() + " " + Defaults.Global());
        }
      }
      """);
    Assert.That(output, Is.EqualTo("5 7 0 1208925819614629174706176 2417851639229258349412352"));
  }

  /// <summary>JavaScript's BigInt in a field, an array, a list and a closure; the expected numbers are what node returns.</summary>
  [Test]
  public void BigIntsOfJavaScript_RunInFieldsArraysListsAndClosures() {
    const string source = """
      class H {
        constructor() { /** @type {BigInt[]} */ this.h = [1n, 2n, 1180591620717411303424n]; /** @type {BigInt} */ this.sum = 0n; }
        /** @param {number} n @returns {number} */
        step(n) {
          /** @type {BigInt[]} */
          const w = new Array(4);
          for (let t = 0; t < 4; ++t) w[t] = BigInt(n + t) << 40n;
          this.h[0] = BigInt.asUintN(64, this.h[0] + w[3] * w[1]);
          this.sum = this.sum + this.h[0] + this.h[2];
          return Number(this.sum % 1000003n);
        }
      }
      /** @param {number} n @returns {number} */
      export function f(n) { const h = new H(); return h.step(n) + h.step(n + 1); }
      /** @param {number} n @returns {number} */
      export function g(n) {
        /** @type {BigInt[][]} */
        const rows = [];
        for (let r = 0; r < 3; ++r) {
          /** @type {BigInt[]} */
          const cells = new Array(3).fill(0n);
          rows.push(cells);
          for (let c = 0; c < 3; ++c) cells[c] = BigInt(r * 3 + c + n);
        }
        return Number(rows[2][1] * rows[1][2]);
      }
      """;
    var imported = JavaScriptFrontend.Import("big.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module);
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(module), $$"""
      public class Harness {
        public static void main(String[] args) { System.out.println((long) {{module.Name}}.f(5) + " " + (long) {{module.Name}}.g(4)); }
      }
      """);
    Assert.That(output, Is.EqualTo("1331709 99"));
  }

  [Test]
  public void ALambda_ReadsAndWritesACapturedInteger() {
    var total = L("total", IrType.BigInt);
    var type = IrType.Function(IrType.BigInt);
    var add = L("add", type);
    var lambda = IrLambda.Of([], IrType.BigInt, [], Block(new IrAssign(total, Bin(IrBinaryOp.Multiply, R(total), new IrBigConst(BigInteger.Pow(10, 20)))), new IrReturn(R(total))));
    var module = new IrModule("Captured", [
      Function("Run", IrType.BigInt, [],
        new IrDeclare(total, new IrBigConst(3)),
        new IrDeclare(add, lambda),
        new IrExprStmt(new IrInvoke(IrType.BigInt, R(add), [])),
        new IrExprStmt(new IrInvoke(IrType.BigInt, R(add), [])),
        new IrReturn(R(total)))
    ]);
    Agrees(module, [("Run", [])], "jvm/21");
  }

  [Test]
  public void TheDynamicType_IsRefusedByName() {
    var value = L("value", IrType.Variant);
    var module = new IrModule("Dynamic", [Function("Take", IrType.Void, [value], new IrReturn(null))]);
    var problems = JvmEmitter.Check(module);
    Assert.That(problems.Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] { (JvmEmitter.UnsupportedTypeCode, "type 'variant' in parameter 'value' of 'Take' is not supported by the JVM backend") }));
  }

}
