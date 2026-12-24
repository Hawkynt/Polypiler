using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// O0030 on the JVM (#3018): arithmetic of doubles that only ever hold whole numbers computed with integers, run by
/// <c>java -Xverify:all</c>, and the checked conversions of integers it leaves.
/// </summary>
[TestFixture]
public sealed class JvmIntegralFloatsTests {

  private const string Source = """
    const T = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3, 2];
    function a(i) { return (i * 13 + 16) % 17; }
    export function f(i) { i = i | 0; return T[a(i + 9)]; }
    export function g(x) { const p = (x | 0) % 17; return 1 / p; }
    export function half(i) { i = i | 0; return (i * 0.5) | 0; }
    export function cube(i) { i = i | 0; return i * i * i > 9007199254740992 ? 1 : 0; }
    """;

  private static readonly Lazy<IrModule> _module = new(() => JavaScriptFrontend.Import("Whole.mjs", Source).Module! with { Name = "Whole" });

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  private static IrModule Legalized(IrModule module, JvmProfile? profile = null, TargetPassOptions? passes = null)
    => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate, passes);

  private static bool Narrows(TargetPassOptions? passes) => Legalized(_module.Value, null, passes).Functions.Any(function => function.Name == "a$integral");

  /// <summary>Test design 1, 2, 5 and 6: the values of node, narrowed or not, whether or not the pass runs.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Values_AreThoseOfTheDoubles(JvmProfile profile) {
    const string harness = """
      public class Harness {
        public static void main(String[] args) {
          StringBuilder line = new StringBuilder();
          for (int i = -3; i <= 40; i++) line.append(Whole.f(i)).append(',');
          line.append(Whole.g(-17)).append(',').append(Whole.g(17)).append(',').append(Whole.g(-2));
          for (int i : new int[] { -3, 3, 2147483647, -2147483648 }) line.append(',').append(Whole.half(i));
          for (int i : new int[] { 208063, 208064, 208065 }) line.append(',').append(Whole.cube(i));
          System.out.println(line);
        }
      }
      """;
    int[] table = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3, 2];
    var expected = string.Join(',', Enumerable.Range(-3, 44).Select(i => table[(int)(((i + 9.0) * 13 + 16) % 17)]))
      // 208063^3 = 9007091372906047 is below 2^53, 208064^3 = 9007221244166144 above it.
      + ",-Infinity,Infinity,-0.5,-1,1,1073741823,-1073741824,0,1,1";
    foreach (var passes in new[] { TargetPassOptions.Default, TargetPassOptions.None })
      Assert.That(RunHarness(JvmEmitter.Emit(Legalized(_module.Value, profile, passes), profile), harness), Is.EqualTo(expected));
  }

  /// <summary>Test design 2 and 5: the index is computed by the integer copy; what shows the sign of its zero stays a double.</summary>
  [Test]
  public void TheIndex_IsComputedByTheIntegerCopy() {
    var legalized = Legalized(_module.Value);
    Assert.That(legalized.Functions.Single(function => function.Name == "a$integral").ReturnType, Is.EqualTo(IrType.I32));
    Assert.That(legalized.Functions.Single(function => function.Name == "g").Locals.Single(local => local.Name == "p").Type, Is.EqualTo(IrType.F64));
  }

  /// <summary>Test design 7: the level and the number of the pass switch it off, another number does not.</summary>
  [Test]
  public void TheOptions_SwitchThePassOff() {
    Assert.That(JvmEmitter.IntegralFloats, Is.EqualTo(new PassEntry("O0030", "integral float narrowing", PassStage.Target, PassKind.Optional)));
    Assert.That(Narrows(null), Is.True);
    Assert.That(Narrows(TargetPassOptions.Default), Is.True);
    Assert.That(Narrows(TargetPassOptions.None), Is.False);
    Assert.That(Narrows(new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Is.False);
    Assert.That(Narrows(new TargetPassOptions { Disabled = new HashSet<string> { "O0500" } }), Is.True);
  }

  /// <summary>Test design 7: the command line passes its switches on.</summary>
  [TestCase("--opt", "default", true), TestCase("--opt", "none", false), TestCase("--disable-opt", "O0030", false)]
  public void TheCommandLine_SwitchesThePass(string option, string value, bool narrowed) {
    var legalized = TranslateCommand.Legalize(_module.Value, new Dictionary<string, string> { ["--to"] = "jvm", [option] = value });
    Assert.That(legalized.Functions.Any(function => function.Name == "a$integral"), Is.EqualTo(narrowed));
  }

  /// <summary>Test design 9: a legalized module, the helpers of the library included, has nothing left to narrow.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void ALegalizedModule_IsLegalizedToItself(JvmProfile profile) {
    var module = JavaScriptFrontend.Import("Most.mjs", "export function most(a, b) { a = a | 0; b = b | 0; return Math.max(a, b) | 0; }").Module!;
    var once = Legalized(module, profile);
    Assert.That(IrText.Of(Legalized(once, profile)), Is.EqualTo(IrText.Of(once)));
  }

  /// <summary>Test design 3, 4 and 8: the checked conversions on, just inside and just outside of their range.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void CheckedConversions_ThrowOutsideOfTheirRange(JvmProfile profile) {
    static IrFunction Checked(string name, IrType from, IrType to) {
      var value = L("value", from);
      return Function(name, IrType.I64, [value], new IrReturn(new IrConvert(IrType.I64, new IrConvert(to, R(value), IrConversion.Trap), IrConversion.Wrap)));
    }

    var module = new IrModule("Checks", [
      Checked("LongToInt", IrType.I64, IrType.I32), Checked("UlongToInt", IrType.U64, IrType.I32),
      Checked("LongToUint", IrType.I64, IrType.U32), Checked("LongToShort", IrType.I64, IrType.I16)
    ]);
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var printed = RunHarness(JvmEmitter.Emit(module, profile), """
      import java.util.function.LongUnaryOperator;
      public class Harness {
        static void run(LongUnaryOperator op, long... values) {
          for (long value : values)
            try { System.out.print(op.applyAsLong(value) + " "); } catch (ArithmeticException e) { System.out.print("! "); }
          System.out.println();
        }
        public static void main(String[] args) {
          run(Checks::LongToInt, -2147483649L, -2147483648L, 0L, 2147483647L, 2147483648L, Long.MIN_VALUE, Long.MAX_VALUE);
          run(Checks::UlongToInt, 0L, 2147483647L, 2147483648L, -1L);
          run(Checks::LongToUint, -1L, 0L, 4294967295L, 4294967296L);
          run(Checks::LongToShort, -32769L, -32768L, 32767L, 32768L);
        }
      }
      """);
    Assert.That(printed.Split('\n').Select(line => line.Trim()), Is.EqualTo(new[] {
      "! -2147483648 0 2147483647 ! ! !", "0 2147483647 ! !", "! 0 4294967295 !", "! -32768 32767 !"
    }));
  }

  /// <summary>Test design 10.</summary>
  [Test]
  public void NoModule_IsRefused() => Assert.That(() => Legalized(null!), Throws.ArgumentNullException);

}
