using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// A conversion of a float that traps outside its integer type is a call of one method of the module (#3141). The
/// oracles are the checked conversions of .NET and the verifier of java.
/// </summary>
[TestFixture]
public sealed class JvmCheckedFloatTests {

  private const string Prefix = "$checked_";

  private static readonly IrLocal _x = L("x", IrType.F64);

  private static readonly IrType[] _types = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Trap) => new(type, value, contract);

  /// <summary>The names of the methods of the module's class and the bytes of code each has, read by the JDK.</summary>
  private static Dictionary<string, int> Methods(IrModule module) => RunHarness(JvmEmitter.Emit(module, null, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }), $$"""
    import java.lang.classfile.Attributes;
    import java.lang.classfile.ClassFile;
    public class Harness {
      public static void main(String[] args) throws Exception {
        try (var stream = Harness.class.getResourceAsStream("{{module.Name}}.class")) {
          for (var method : ClassFile.of().parse(stream.readAllBytes()).methods())
            System.out.println(method.methodName().stringValue() + method.methodType().stringValue() + " " + method.findAttribute(Attributes.code()).get().codeLength());
        }
      }
    }
    """).Split('\n').Select(line => line.Split(' ')).ToDictionary(parts => parts[0], parts => int.Parse(parts[1], CultureInfo.InvariantCulture));

  private static string[] Checks(IrModule module) => [.. Methods(module).Keys.Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

  private static string DotNet(IrType type, double value) {
    try {
      IFormattable converted = type.Kind switch {
        IrTypeKind.I8 => checked((sbyte)value),
        IrTypeKind.U8 => checked((byte)value),
        IrTypeKind.I16 => checked((short)value),
        IrTypeKind.U16 => checked((ushort)value),
        IrTypeKind.I32 => checked((int)value),
        IrTypeKind.U32 => checked((uint)value),
        IrTypeKind.I64 => checked((long)value),
        _ => checked((ulong)value)
      };
      return converted.ToString(null, CultureInfo.InvariantCulture);
    } catch (OverflowException) {
      return $"Floating-point value out of range for '{type}'.";
    }
  }

  /// <summary>The limits of a type, the numbers next to them, fractions beyond them, and the special values.</summary>
  private static IEnumerable<double> Values(IrType type) {
    double[] limits = [(double)IrOperators.Minimum(type), (double)IrOperators.Maximum(type), (double)IrOperators.Minimum(type) - 1, (double)IrOperators.Maximum(type) + 1];
    return limits.SelectMany(limit => new[] { limit, Math.BitDecrement(limit), Math.BitIncrement(limit), limit - 0.5, limit + 0.5 })
      .Concat([0, -0.0, 3.7, -0.9, double.Epsilon, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue]);
  }

  /// <summary>Test design 2, 3 and 4: every type at its limits, from both floats.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryType_ConvertsAsDotNet(string profile) {
    var single = L("x", IrType.F32);
    // The bits of the result are given as a long, as Java has no unsigned types.
    var module = new IrModule("Checks", [.. _types.SelectMany(type => new[] {
      Function("D" + type, IrType.I64, [_x], new IrReturn(To(IrType.I64, To(type, R(_x)), IrConversion.Wrap))),
      Function("F" + type, IrType.I64, [single], new IrReturn(To(IrType.I64, To(type, R(single)), IrConversion.Wrap)))
    })]);
    var calls = new List<string>();
    var expected = new List<string>();
    foreach (var type in _types)
      foreach (var value in Values(type)) {
        var text = type == IrType.U64 ? "Long.toUnsignedString" : "Long.toString";
        calls.Add($"{text}(Checks.D{type}(Double.longBitsToDouble({BitConverter.DoubleToInt64Bits(value)}L)))");
        expected.Add(DotNet(type, value));
        calls.Add($"{text}(Checks.F{type}(Float.intBitsToFloat({BitConverter.SingleToInt32Bits((float)value)})))");
        expected.Add(DotNet(type, (float)value));
      }

    var target = JvmProfile.Parse(profile);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    var printed = RunHarness(JvmEmitter.Emit(module, target), $$"""
      public class Harness {
        interface Body { String run(); }
        static void print(Body body) {
          try { System.out.println(body.run()); } catch (ArithmeticException thrown) { System.out.println(thrown.getMessage()); }
        }
        public static void main(String[] args) {
          {{string.Join("\n    ", calls.Select(call => $"print(() -> {call});"))}}
        }
      }
      """).Split('\n');
    Assert.That(printed, Is.EqualTo(expected));
  }

  /// <summary>Test design 1 and 8: two indices computed as doubles call one method, small enough to be inlined.</summary>
  [Test]
  public void TwoIndices_CallOneMethod() {
    var table = L("t", IrType.Array(IrType.I32));
    var module = new IrModule("Index", [Function("Sum", IrType.I32, [table, _x], new IrReturn(Bin(IrBinaryOp.Add,
      new IrArrayLoad(R(table), To(IrType.I32, Bin(IrBinaryOp.Add, R(_x), F64(1)))), new IrArrayLoad(R(table), To(IrType.I32, R(_x))))))]);

    var methods = Methods(module);
    Assert.That(methods.Keys, Is.EquivalentTo(new[] { "<init>()V", "Sum([ID)I", Prefix + "i32(D)I" }));
    Assert.That(methods[Prefix + "i32(D)I"], Is.LessThanOrEqualTo(35));
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) { System.out.println(Index.Sum(new int[] { 1, 20, 300 }, 1.0)); }
      }
      """), Is.EqualTo("320"));
  }

  /// <summary>Test design 7: only a conversion that traps, to a type the module converts to, has a method.</summary>
  [Test]
  public void OtherContracts_HaveNoMethod() {
    IrModule Of(params IrConversion[] contracts) => new("Kinds", [.. contracts.Select((contract, index) => Function("F" + index, IrType.I32, [_x], new IrReturn(To(IrType.I32, R(_x), contract))))]);
    Assert.That(Checks(Of(IrConversion.Saturate)), Is.Empty);
    Assert.That(Checks(Of(IrConversion.Saturate, IrConversion.Trap)), Is.EqualTo(new[] { Prefix + "i32(D)I" }));
  }

  /// <summary>Test design 5 and 6: a function, a method and a closure call it, and each handler takes its own failure.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryBody_CallsTheMethod(string profile) {
    var imported = CSharpFrontend.Import("Bodies.cs", """
      using System;
      public class Holder {
        private double _value;
        public Holder(double value) { _value = value; }
        public int Whole() { return checked((int)_value); }
      }
      public static class Bodies {
        public static int Plain(double x) { return checked((int)x); }
        public static int Method(double x) { return new Holder(x).Whole(); }
        public static int Closure(double x) { Func<int> whole = () => checked((int)x); return whole(); }
        public static int Handled(double x, int d) {
          try { return checked((int)x) / d; } catch (DivideByZeroException) { return -1; } catch (OverflowException) { return -2; }
        }
      }
      """);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    var module = imported.Module! with { Name = "Bodies" };
    var target = JvmProfile.Parse(profile);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    Assert.That(Checks(module), Is.EqualTo(new[] { Prefix + "i32(D)I" }));
    Assert.That(RunHarness(JvmEmitter.Emit(module, target), """
      import java.util.function.DoubleUnaryOperator;
      public class Harness {
        static void print(DoubleUnaryOperator body) {
          for (double x : new double[] { 3.7, 1e10 })
            try { System.out.print((int) body.applyAsDouble(x) + " "); } catch (RuntimeException thrown) { System.out.print("! "); }
        }
        public static void main(String[] args) {
          print(Bodies::Plain); print(Bodies::Method); print(Bodies::Closure);
          System.out.print(Bodies.Handled(Double.NaN, 1) + " " + Bodies.Handled(5.5, 0) + " " + Bodies.Handled(9.5, 2));
        }
      }
      """), Is.EqualTo("3 ! 3 ! 3 ! -2 -1 4"));
  }

}
