using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tooling.Report;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The handlers that tell a division by zero, an overflow, a changed collection, a format error and the exceptions without a class
/// in the JDK apart (#3094), run by <c>java -Xverify:all</c>. The expected values are those .NET 10 prints for the same source;
/// where C# has none, those of the interpreter.
/// </summary>
[TestFixture]
public sealed class JvmHandlerClassesTests {

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static IrModule CSharp(string source) {
    var imported = CSharpFrontend.Import("Traps.cs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Traps" };
  }

  private static string[] Classes(IrModule module, JvmProfile? profile = null) => [.. JvmEmitter.Emit(module, profile, _class).Select(file => file.Path)];

  /// <summary>What Java prints for the expressions, one line each; the class of the exception where one throws.</summary>
  private static string[] Java(IrModule module, JvmProfile? profile, IEnumerable<string> expressions) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var calls = new StringBuilder();
    foreach (var expression in expressions)
      calls.Append(CultureInfo.InvariantCulture, $"    try {{ System.out.println({expression}); }} catch (Exception problem) {{ System.out.println(problem.getClass().getName()); }}\n");
    return RunHarness(JvmEmitter.Emit(module, profile), $"public class Harness {{\n  static void raise() throws Exception {{ }}\n  public static void main(String[] args) {{\n{calls.Replace("try { System", "try { raise(); System")}  }}\n}}\n").Split('\n');
  }

  /// <summary>
  /// Thirty-eight failures against eight sets of handlers: a digit is the handler that ran, 0 none, <c>!</c> an exception no
  /// handler took.
  /// </summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryFailure_ReachesTheHandlerOfDotNet(string profile) {
    var module = CSharp("""
      using System; using System.Collections.Generic;
      public static class Traps {
      static int Zero(int i) { return i - i; }
      static void Act(int kind, int i) {
        int z = Zero(i); long lz = z; uint uz = (uint)z; ulong ulz = (ulong)z; int big = int.MaxValue - z; long lbig = long.MaxValue - z; uint ubig = uint.MaxValue - uz; ulong ulbig = ulong.MaxValue - ulz; double d = 1e300 + z; long keep = 0;
        switch (kind) {
          case 0: keep = 5 / z; break;
          case 1: keep = 5 % z; break;
          case 2: keep = 5L / lz; break;
          case 3: keep = 5L % lz; break;
          case 4: keep = 5u / uz; break;
          case 5: keep = 5u % uz; break;
          case 6: keep = (long)(5ul / ulz); break;
          case 7: keep = (long)(5ul % ulz); break;
          case 8: keep = checked(big + 1); break;
          case 9: keep = checked(-big - 2); break;
          case 10: keep = checked(big * 2); break;
          case 11: keep = checked(lbig + 1); break;
          case 12: keep = checked(lbig * 2); break;
          case 13: keep = checked(ubig + 1u); break;
          case 14: keep = checked(uz - 1u); break;
          case 15: keep = (long)checked(ulbig + 1ul); break;
          case 16: keep = (long)checked(ulbig * 2ul); break;
          case 17: keep = checked((int)lbig); break;
          case 18: keep = checked((byte)big); break;
          case 19: keep = checked((int)d); break;
          case 20: keep = checked(-(-big - 1)); break;
          case 21: keep = (-big - 1) / (z - 1); break;
          case 22: keep = new int[z - 1].Length; break;
          case 23: keep = Math.Abs(-big - 1); break;
          case 24: keep = Math.Sign(double.NaN + z); break;
          case 25: { var l = new List<string> { "a", "b" }; foreach (var x in l) l.Add(x); break; }
          case 26: { var l = new List<int> { 1, 2 }; foreach (var x in l) l.Add(x); break; }
          case 27: { var m = new Dictionary<int, int> { [1] = 1, [2] = 2 }; foreach (var x in m) m[x.Key + 9] = 1; break; }
          case 28: { int? n = null; if (i > 99) n = 1; keep = n.Value; break; }
          case 29: throw new FormatException();
          case 30: throw new ArgumentException();
          case 31: throw new NotSupportedException();
          case 32: throw new InvalidOperationException();
          case 33: throw new ArithmeticException();
          case 34: throw new DivideByZeroException();
          case 35: throw new OverflowException();
          case 36: throw new Exception("m");
          case 37: throw new KeyNotFoundException();
        }
        if (keep == 123456789) throw new Exception("never");
      }
      public static int Zero_(int k) { try { Act(k, 1); } catch (DivideByZeroException) { return 1; } return 0; }
      public static int Over(int k) { try { Act(k, 1); } catch (OverflowException) { return 1; } return 0; }
      public static int Arith(int k) { try { Act(k, 1); } catch (ArithmeticException) { return 1; } return 0; }
      public static int Oper(int k) { try { Act(k, 1); } catch (InvalidOperationException) { return 1; } return 0; }
      public static int Arg(int k) { try { Act(k, 1); } catch (ArgumentException) { return 1; } return 0; }
      public static int Form(int k) { try { Act(k, 1); } catch (FormatException) { return 1; } return 0; }
      public static int Supp(int k) { try { Act(k, 1); } catch (NotSupportedException) { return 1; } return 0; }
      public static int All(int k) { try { Act(k, 1); } catch (DivideByZeroException) { return 1; } catch (OverflowException) { return 2; } catch (ArithmeticException) { return 3; } catch (InvalidOperationException) { return 4; } catch (FormatException) { return 5; } catch (ArgumentException) { return 6; } catch (NotSupportedException) { return 7; } catch (KeyNotFoundException) { return 8; } catch (Exception) { return 9; } return 0; }
      }
      """);
    var harness = new StringBuilder("public class Harness {\n  public static void main(String[] args) {\n    StringBuilder line;\n");
    foreach (var function in new[] { "Zero_", "Over", "Arith", "Oper", "Arg", "Form", "Supp", "All" })
      harness.Append(CultureInfo.InvariantCulture, $"    line = new StringBuilder();\n    for (int k = 0; k < 38; ++k) try {{ line.append(Traps.{function}(k)); }} catch (Throwable problem) {{ line.append('!'); }}\n    System.out.println(line);\n");
    harness.Append("  }\n}\n");

    var selected = JvmProfile.Parse(profile);
    Assert.That(JvmEmitter.Check(module, selected), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(module, selected), harness.ToString()).Split('\n'), Is.EqualTo(new[] {
      "11111111!!!!!!!!!!!!!!!!!!!!!!!!!!1!!!",
      "!!!!!!!!1111111111111111!!!!!!!!!!!1!!",
      "1111111111111111111111111!!!!!!!!111!!",
      "!!!!!!!!!!!!!!!!!!!!!!!!!1111!!!1!!!!!",
      "!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!1!!!!!!!",
      "!!!!!!!!!!!!!!!!!!!!!!!!!!!!!1!!!!!!!!",
      "!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!1!!!!!!",
      "11111111222222222222222234444567431298"
    }));
  }

  /// <summary>The divisors around zero and the results around the limits of each type: 77 is a division by zero, 88 an overflow.</summary>
  [Test]
  public void Boundaries_AreThoseOfDotNet() {
    const string handlers = "catch (DivideByZeroException) { return 77; } catch (OverflowException) { return 88; }";
    var module = CSharp($$"""
      using System;
      public static class Traps {
        public static int Div(int a, int b) { try { return a / b; } {{handlers}} }
        public static int Rem(int a, int b) { try { return a % b; } {{handlers}} }
        public static uint DivU(uint a, uint b) { try { return a / b; } {{handlers}} }
        public static uint RemU(uint a, uint b) { try { return a % b; } {{handlers}} }
        public static long DivL(long a, long b) { try { return a / b; } {{handlers}} }
        public static long RemL(long a, long b) { try { return a % b; } {{handlers}} }
        public static ulong DivUL(ulong a, ulong b) { try { return a / b; } {{handlers}} }
        public static int Add(int a, int b) { try { return checked(a + b); } {{handlers}} }
        public static long SubL(long a, long b) { try { return checked(a - b); } {{handlers}} }
        public static int Neg(int a) { try { return checked(-a); } {{handlers}} }
        public static long NegL(long a) { try { return checked(-a); } {{handlers}} }
        public static int Narrow(long a) { try { return checked((int)a); } {{handlers}} }
      }
      """);
    (string Call, string Value)[] expected = [
      ("Div(7, -1)", "-7"), ("Div(7, 0)", "77"), ("Div(7, 1)", "7"), ("Div(-2147483648, -1)", "88"), ("Div(-2147483648, 0)", "77"),
      ("Rem(7, -2)", "1"), ("Rem(7, 0)", "77"), ("Rem(-2147483648, -1)", "88"),
      ("DivU(-1, 1)", "-1"), ("DivU(-1, -1)", "1"), ("DivU(-1, 0)", "77"), ("RemU(-1, 2)", "1"), ("RemU(5, 0)", "77"),
      ("DivL(7L, -1L)", "-7"), ("DivL(7L, 0L)", "77"), ("DivL(Long.MIN_VALUE, -1L)", "88"), ("DivL(1L, 4294967296L)", "0"), ("RemL(7L, 0L)", "77"), ("RemL(7L, 4L)", "3"),
      ("DivUL(-1L, -1L)", "1"), ("DivUL(-1L, 0L)", "77"),
      ("Add(2147483646, 1)", "2147483647"), ("Add(2147483647, 1)", "88"), ("SubL(Long.MIN_VALUE + 1, 1L)", "-9223372036854775808"), ("SubL(Long.MIN_VALUE, 1L)", "88"),
      ("Neg(2147483647)", "-2147483647"), ("Neg(-2147483648)", "88"), ("NegL(Long.MIN_VALUE)", "88"), ("Narrow(2147483647L)", "2147483647"), ("Narrow(2147483648L)", "88")
    ];
    Assert.That(Java(module, null, expected.Select(item => "Traps." + item.Call)), Is.EqualTo(expected.Select(item => item.Value)));
  }

  /// <summary>A constant other than zero needs no check; the constant zero has one, as every divisor that is no constant.</summary>
  [TestCase(7, false)]
  [TestCase(-1, false)]
  [TestCase(0, true)]
  [TestCase(null, true)]
  public void Divisor_IsCheckedUnlessItIsAConstantOtherThanZero(int? divisor, bool isChecked) {
    IrModule Module(IrType type, IrExpr? constant) {
      var (a, b) = (L("a", type), L("b", type));
      return new("Traps", [Function("Div", type, [a, b], new IrTry(Block(new IrReturn(Bin(IrBinaryOp.Divide, R(a), constant ?? R(b)))),
        [new IrCatch(IrExceptionClass.DivideByZeroException, null, null, Block(new IrReturn(R(a))))], null))]);
    }

    var integers = Module(IrType.I32, divisor is { } value ? I(value) : null);
    var large = Module(IrType.BigInt, divisor is { } big ? new IrBigConst(big) : null);
    foreach (var module in new[] { integers, large })
      Assert.That(JvmDisassembler.DisassembleJar(JvmEmitter.Emit(module)[0].GetBytes()).Contains("$divisor"), Is.EqualTo(isChecked));

    var result = (21 / (divisor is null or 0 ? 1 : divisor.Value)).ToString(CultureInfo.InvariantCulture);
    Assert.That(Java(integers, null, ["Traps.Div(21, 0)"]), Is.EqualTo(new[] { result }));
    Assert.That(Java(large, null, ["Traps.Div(java.math.BigInteger.valueOf(21), java.math.BigInteger.ZERO)"]), Is.EqualTo(new[] { result }));
  }

  /// <summary>An arbitrary-precision integer: 77 is a division by zero, 88 a conversion outside its type; both also in the method of a class.</summary>
  [Test]
  public void BigIntegers_ReachTheirHandlers() {
    var (a, b) = (L("a", IrType.BigInt), L("b", IrType.BigInt));
    IrFunction Guarded(string name, IrLocal[] parameters, IrExpr value) => Function(name, IrType.String, parameters,
      new IrTry(Block(new IrReturn(value)), [
        new IrCatch(IrExceptionClass.DivideByZeroException, null, null, Block(new IrReturn(new IrStrConst("77")))),
        new IrCatch(IrExceptionClass.OverflowException, null, null, Block(new IrReturn(new IrStrConst("88"))))
      ], null));
    IrExpr Done(IrExpr value, IrType type) => new IrConditional(Bin(IrBinaryOp.Equal, value, value), new IrStrConst(type.ToString()), new IrStrConst("never"));
    IrType[] types = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];
    var module = new IrModule("Traps", [
      Guarded("Div", [a, b], Done(Bin(IrBinaryOp.Divide, R(a), R(b)), IrType.BigInt)),
      Guarded("Rem", [a, b], Done(Bin(IrBinaryOp.Remainder, R(a), R(b)), IrType.BigInt)),
      .. types.Select(type => Guarded("To" + type, [a], Done(new IrConvert(IrType.BigInt, new IrConvert(type, R(a), IrConversion.Trap), IrConversion.Wrap), type)))
    ]);
    static string Big(BigInteger value) => $"new java.math.BigInteger(\"{value}\")";
    var calls = new List<(string Call, string Value)> {
      ($"Div({Big(5)}, {Big(0)})", "77"), ($"Div({Big(5)}, {Big(2)})", "bigint"), ($"Rem({Big(5)}, {Big(0)})", "77"), ($"Rem({Big(5)}, {Big(-2)})", "bigint")
    };
    foreach (var type in types) {
      calls.Add(($"To{type}({Big(IrOperators.Maximum(type))})", type.ToString()));
      calls.Add(($"To{type}({Big(IrOperators.Maximum(type) + 1)})", "88"));
      calls.Add(($"To{type}({Big(IrOperators.Minimum(type))})", type.ToString()));
      calls.Add(($"To{type}({Big(IrOperators.Minimum(type) - 1)})", "88"));
    }

    Assert.That(Java(module, null, calls.Select(item => "Traps." + item.Call)), Is.EqualTo(calls.Select(item => item.Value)));
  }

  /// <summary>The same operations in a class of the source, whose class file has a constant pool of its own, and in a function value.</summary>
  [Test]
  public void ClassesAndFunctionValues_CallTheMethodsOfTheModule() {
    var module = CSharp("""
      using System; using System.Collections.Generic;
      public sealed class Box { public long Of(long a, int b, List<string> l) { return checked(a / b + long.MaxValue - 1) + l[b].Length; } }
      public static class Traps {
        public static int Method(long a, int b) { var l = new List<string> { "a", "b" }; try { return (int)(new Box().Of(a, b, l) % 10); } catch (DivideByZeroException) { return 77; } catch (OverflowException) { return 88; } catch (ArgumentOutOfRangeException) { return 99; } }
        public static int Value(int a, int b) { Func<int, int> f = x => checked(x / b + int.MaxValue); try { return f(a); } catch (DivideByZeroException) { return 77; } catch (OverflowException) { return 88; } }
      }
      """);
    Assert.That(Java(module, null, ["Traps.Method(0L, 1)", "Traps.Method(3L, 0)", "Traps.Method(3L, 1)", "Traps.Method(0L, 2)", "Traps.Value(0, 1)", "Traps.Value(1, 0)", "Traps.Value(1, 1)"]),
      Is.EqualTo(new[] { "7", "77", "88", "99", "2147483647", "77", "88" }));
  }

  /// <summary>The traps of <see cref="IrTrap.InvalidOperation"/>: an <c>ArithmeticException</c> that is no overflow and no invalid state.</summary>
  [Test]
  public void OperationsWithoutAResult_AreArithmeticExceptions() {
    var pointer = IrType.Pointer(IrType.I32);
    var (x, y) = (L("x", IrType.I32), L("y", IrType.I32));
    IrExpr At(IrLocal local) => new IrIntrinsic(IrIntrinsicOp.AddressOf, pointer, [R(local)]);
    IrFunction Guarded(string name, IrExpr value) {
      IrCatch Clause(IrClassType type, int answer) => new(type, null, null, Block(new IrReturn(I(answer))));
      return Function(name, IrType.I32, [], new IrDeclare(x, I(1)), new IrDeclare(y, I(2)), new IrTry(Block(new IrExprStmt(value), new IrReturn(I(0))),
        [Clause(IrExceptionClass.InvalidOperationException, 1), Clause(IrExceptionClass.OverflowException, 2), Clause(IrExceptionClass.ArithmeticException, 3)], null));
    }

    IrExpr Clamp(IrType type, IrExpr low, IrExpr high) => new IrIntrinsic(IrIntrinsicOp.Clamp, type, [low, high, low]);
    IrExpr Replace(string needle) => new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [new IrStrConst("abc"), new IrStrConst(needle), new IrStrConst("x")]);
    var module = new IrModule("Traps", [
      Guarded("Int", Clamp(IrType.I32, I(1), I(2))),
      Guarded("Long", Clamp(IrType.I64, I64(1), I64(2))),
      Guarded("Unsigned", Clamp(IrType.U32, U32(1), U32(2))),
      Guarded("Float", Clamp(IrType.F64, F64(1), F64(2))),
      Guarded("Replaced", Replace("")),
      Guarded("Good", Replace("b")),
      Guarded("Difference", new IrIntrinsic(IrIntrinsicOp.PointerDifference, IrType.I64, [At(x), At(y)])),
      Guarded("Order", new IrIntrinsic(IrIntrinsicOp.PointerLess, IrType.Bool, [At(x), At(y)]))
    ]);
    var names = module.Functions.Select(function => function.Name).ToArray();
    Assert.That(names.Select(name => IrInterpreter.Call(module, name, [])), Is.EqualTo(new object[] { 3, 3, 3, 3, 3, 0, 3, 3 }));
    Assert.That(Java(module, null, names.Select(name => $"Traps.{name}()")), Is.EqualTo(new[] { "3", "3", "3", "3", "3", "0", "3", "3" }));
  }

  /// <summary>A repetition over the largest length, which Java 8 has no method for.</summary>
  [Test]
  public void RepetitionTooLong_IsAnOverflow() {
    var count = L("count", IrType.I32);
    var module = new IrModule("Traps", [Function("Repeat", IrType.I32, [count], new IrTry(
      Block(new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [new IrStrConst("ab"), R(count)])]))),
      [new IrCatch(IrExceptionClass.OverflowException, null, null, Block(new IrReturn(I(-1))))], null))]);
    Assert.That(Java(module, JvmProfile.Java8, ["Traps.Repeat(3)", "Traps.Repeat(-1)", "Traps.Repeat(1073741824)"]), Is.EqualTo(new[] { "6", "-1", "-1" }));
  }

  /// <summary>
  /// Every library exception, thrown and as the base of a class of the module, against a handler of each library class: the one
  /// that takes it is a base of its class.
  /// </summary>
  [Test]
  public void EveryLibraryException_ReachesTheHandlersOfItsBases() {
    var kind = L("kind", IrType.I32);
    var all = IrExceptionClass.All;
    var throws = new List<IrStmt>();
    for (var index = 0; index < all.Count; ++index)
      throws.Add(new IrIf(Bin(IrBinaryOp.Equal, R(kind), I(index)), Block(new IrThrow(new IrNew(IrType.Object(all[index]), IrExceptionClass.Constructor(all[index], 1), [new IrStrConst("m")]))), null));

    var module = new IrModule("Traps", [
      Function("Raise", false, IrType.Void, [kind], [.. throws]),
      .. all.Select(type => Function("On" + type.Name, IrType.I32, [kind], new IrTry(Block(new IrExprStmt(new IrCall("Raise", IrType.Void, [R(kind)]))),
        [new IrCatch(type, null, null, Block(new IrReturn(I(1))))], null), new IrReturn(I(0))))
    ]);
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    var harness = string.Concat(all.Select(type => $"    line = new StringBuilder(); for (int k = 0; k < {all.Count}; ++k) try {{ line.append(Traps.On{type.Name}(k)); }} catch (Throwable problem) {{ line.append('!'); }}\n    System.out.println(line);\n"));
    Assert.That(RunHarness(JvmEmitter.Emit(module), $"public class Harness {{\n  public static void main(String[] args) {{\n    StringBuilder line;\n{harness}  }}\n}}\n").Split('\n'),
      Is.EqualTo(all.Select(handler => string.Concat(all.Select(thrown => thrown.DerivesFrom(handler) ? '1' : '!')))));
  }

  /// <summary>Classes derived from an exception of the module's own, their messages and inner exceptions.</summary>
  [Test]
  public void DerivedClassesAndMessages_AreThoseOfDotNet() {
    var module = CSharp("""
      using System;
      public sealed class Far : OverflowException { public Far(string m, Exception e) : base(m, e) { } }
      public sealed class Odd : FormatException { public Odd(string m, Exception e) : base(m, e) { } }
      public sealed class Not : NotSupportedException { public Not(string m, Exception e) : base(m, e) { } }
      public static class Traps {
        public static string Over() { try { throw new Far("far", new Exception("why")); } catch (DivideByZeroException) { return "zero"; } catch (OverflowException e) { return e.Message + e.InnerException.Message; } }
        public static string Form() { try { throw new Odd("odd", new Exception("why")); } catch (ArgumentException) { return "argument"; } catch (FormatException e) { return e.Message + e.InnerException.Message; } }
        public static string Supp() { try { throw new Not("not", new Exception("why")); } catch (InvalidOperationException) { return "state"; } catch (NotSupportedException e) { return e.Message + e.InnerException.Message; } }
        public static string Inner() { try { throw new DivideByZeroException("m", new Exception("why")); } catch (DivideByZeroException e) { return e.Message + e.InnerException.Message; } }
        public static string Default() { try { throw new OverflowException(); } catch (OverflowException e) { return e.Message; } }
      }
      """);
    Assert.That(Java(module, null, ["Traps.Over()", "Traps.Form()", "Traps.Supp()", "Traps.Inner()", "Traps.Default()"]),
      Is.EqualTo(new[] { "farwhy", "oddwhy", "notwhy", "mwhy", "Arithmetic operation resulted in an overflow." }));
  }

  /// <summary>A class of the module's own is written where a handler, a test or a cast names the class it is told from.</summary>
  [TestCase("try { return 5 / i; } catch (DivideByZeroException) { return 1; }", "DivideByZeroException", TestName = "OwnZero_WhereAHandlerNamesIt")]
  [TestCase("try { return 5 / i; } catch (Exception e) { return e is DivideByZeroException ? 1 : 2; }", "DivideByZeroException", TestName = "OwnZero_WhereATestNamesIt")]
  [TestCase("try { return 5 / i; } catch (OverflowException) { return 1; }", "OverflowException", TestName = "OwnOverflow_WhereAHandlerNamesIt")]
  [TestCase("try { return 5 / i; } catch (Exception e) { return ((OverflowException)e).Message.Length; }", "OverflowException", TestName = "OwnOverflow_WhereACastNamesIt")]
  [TestCase("try { if (i > 0) throw new FormatException(); } catch (ArgumentException) { return 1; }", "FormatException", TestName = "OwnFormat_WhereAHandlerNamesArgumentException")]
  [TestCase("try { if (i > 0) throw new FormatException(); } catch (FormatException) { return 1; }", null, TestName = "JdkFormat_WhereAHandlerNamesItAlone")]
  [TestCase("try { return checked(5 / i + 1); } catch (ArithmeticException) { return 1; }", null, TestName = "JdkArithmetic_WhereAHandlerTakesBoth")]
  [TestCase("return checked(5 / i + 1);", null, TestName = "JdkArithmetic_WithoutAHandler")]
  public void OwnClassOrNot(string body, string? own) {
    var module = CSharp($$"""
      using System;
      public static class Traps { public static int Run(int i) { {{body}} {{(body.EndsWith('}') && !body.Contains("return 5") && !body.Contains("return checked") ? "return 0;" : "")}} } }
      """);
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    Assert.That(Classes(module), Is.EquivalentTo(own is null ? new[] { "Traps.class" } : ["Traps.class", $"Traps${own}.class"]));
  }

  /// <summary>Without a handler that asks, a Java caller sees the exceptions of the JDK, as before; the two that had no class have one.</summary>
  [Test]
  public void WithoutAHandler_TheJdkThrows() {
    var module = CSharp("""
      using System; using System.Collections.Generic;
      public static class Traps {
        public static int Div(int a, int b) { return a / b; }
        public static int Add(int a, int b) { return checked(a + b); }
        public static int Loop() { var l = new List<string> { "a" }; foreach (var x in l) l.Add(x); return 0; }
        public static int Form(int a) { if (a > 0) throw new FormatException(); return a; }
        public static int Supp(int a) { if (a > 0) throw new NotSupportedException(); return a; }
      }
      """);
    Assert.That(Java(module, null, ["Traps.Div(1, 0)", "Traps.Add(2147483647, 1)", "Traps.Loop()", "Traps.Form(1)", "Traps.Supp(1)"]), Is.EqualTo(new[] {
      "java.lang.ArithmeticException", "java.lang.ArithmeticException", "java.util.ConcurrentModificationException", "java.lang.NumberFormatException", "java.lang.UnsupportedOperationException"
    }));
  }

}
