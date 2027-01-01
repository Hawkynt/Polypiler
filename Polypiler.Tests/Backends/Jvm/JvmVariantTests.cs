using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Frontends.VisualBasic;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Values of the dynamic type on the JVM (#4881), run by <c>java -Xverify:all</c> and compared with the interpreter and with what node
/// gives.
/// </summary>
[TestFixture]
public sealed class JvmVariantTests {

  private static IReadOnlyList<string> Outcomes(IrModule module, JvmProfile profile, IReadOnlyList<PrototypeCall> calls) {
    var legalized = JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile);
    Assert.That(JvmEmitter.Check(legalized, profile), Is.Empty);
    var path = Path.Combine(Path.GetTempPath(), "polypiler-jvm-calls-" + Guid.NewGuid().ToString("N") + ".txt");
    JvmNumberTextCases.Write(path, calls);
    try {
      return JvmVariantCases.Outcomes(RunHarness(JvmEmitter.Emit(legalized, profile), JvmNumberTextCases.Program(module.Name, path)), module, calls);
    } finally {
      File.Delete(path);
    }
  }

  private static IEnumerable<TestCaseData> Modules()
    => GoVariantCases.Modules.Keys.SelectMany(values => JvmProfile.Names.Select(profile => new TestCaseData(values, profile)));

  /// <summary>Test design 1 to 8: every kind, in every place, in every profile.</summary>
  [TestCaseSource(nameof(Modules))]
  public void EveryCall_GivesWhatTheInterpreterGives(string values, string profile) {
    var (make, cases) = GoVariantCases.Modules[values];
    var module = make();
    var calls = GoVariantCases.Calls(module, cases);
    Assert.That(calls, Is.Not.Empty);
    Assert.That(Outcomes(module, JvmProfile.Parse(profile), calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"),
      Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

  /// <summary>Test design 7: what is read after a test of its kind is the payload too, of every kind, and of a reference that names nothing.</summary>
  [Test]
  public void ATestedPayload_IsThePayload() {
    var which = L("which", IrType.I32);
    var (v, text) = (L("v", IrType.Variant), L("text", IrType.String));
    IrFunction Of(string name, IrExpr made, IrVariantTag tag, Func<IrExpr, IrExpr> read)
      => Function(name, IrType.I32, [which], new IrDeclare(v, made), new IrReturn(new IrConditional(read(new IrVariantValue(R(v), tag) { IsTested = true }), I(1), I(0))));
    IrBinary Same(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Equal, left, right);
    var module = new IrModule("Tested", [
      Of("Number", new IrVariantOf(IrVariantTag.U8, C(IrType.U8, 255)), IrVariantTag.U8, read => Same(new IrConvert(IrType.I32, read, IrConversion.Wrap), I(255))),
      Of("Word", new IrVariantOf(IrVariantTag.U64, U64(ulong.MaxValue)), IrVariantTag.U64, read => Same(read, U64(ulong.MaxValue))),
      Of("Text", new IrVariantOf(IrVariantTag.String, new IrStrConst("a")), IrVariantTag.String, read => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [read, new IrStrConst("a")])),
      Of("NoText", new IrVariantOf(IrVariantTag.String, new IrNull(IrType.String)), IrVariantTag.String, read => new IrIsNull(read)),
      Function("Given", IrType.I32, [which], new IrDeclare(text, new IrStrConst("b")), new IrReturn(new IrVariantTagOf(new IrVariantOf(IrVariantTag.String, R(text)))))
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Outcomes(module, JvmProfile.Default, GoVariantCases.Calls(module, 1)), Is.EqualTo(new[] { "1", "1", "1", "1", "8" }));
  }

  /// <summary>Test design 9: Visual Basic's operators and texts over its variants, against the values Microsoft documents for each expression.</summary>
  [TestCase("Variants.bas", "Variants", "en-US")]
  [TestCase("Bitwise.bas", "Bitwise", "en-US")]
  [TestCase("CurrencyDate.bas", "CurrencyDate", "en-US")]
  [TestCase("Inference.bas", "Inference", "en-US")]
  [TestCase("Numeric.bas", "Numeric", "en-US")]
  [TestCase("Locale.bas", "Locale", "en-US")]
  [TestCase("Locale.bas", "Locale.de-DE", "de-DE")]
  [Category("Slow")]
  public void VisualBasic_GivesTheDocumentedValues(string fixture, string cases, string locale) {
    Assert.That(VisualBasicLocale.TryParse(locale, out var parsed), Is.True);
    var module = ClassicCases.Import(fixture, cases + ".cases.txt", parsed) with { Name = "Classic" };
    var expected = ClassicCases.Lines(cases + ".expected.txt");
    Assert.That(Outcomes(module, JvmProfile.Default, [.. expected.Select((_, index) => new PrototypeCall(ClassicCases.Name(index), []))]), Is.EqualTo(expected));
  }

  /// <summary>Test design 10: JavaScript's operators over values of two kinds, as node computes them.</summary>
  [Test]
  public void JavaScript_GivesWhatNodeGives() {
    var module = JavaScriptFrontend.Import("Kinds.js", """
      export function f(n) { let x = n; if (n > 1) x = 'a' + n; return typeof x + x; }
      export function g(n) { let x = n; if (n > 1) x = '7'; return String(x == 7) + String(x === 7); }
      """).Module! with { Name = "Kinds" };
    Assert.That(Outcomes(module, JvmProfile.Default, [new("f", [1.0]), new("f", [2.0]), new("g", [1.0]), new("g", [2.0]), new("g", [7.0])]),
      Is.EqualTo(new[] { "number1", "stringa2", "falsefalse", "truefalse", "truefalse" }));
  }

  /// <summary>A Java program reads the kind of a value by the class of the module, which is written only where a value is made that needs it or is asked for its kind.</summary>
  [Test]
  public void TheClass_IsWrittenOnlyWhereItIsUsed() {
    var x = L("x", IrType.I32);
    IrModule Made(string name, IrExpr value) => new(name, [Function("F", IrType.Variant, [x], new IrReturn(value))]);
    IReadOnlyList<GeneratedFile> Files(IrModule module) => JvmEmitter.Emit(module, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
    Assert.That(Files(Made("Plain", new IrVariantOf(IrVariantTag.I32, R(x)))).Select(file => file.Path), Is.EqualTo(new[] { "Plain.class" }));
    var held = Files(Made("Held", new IrVariantOf(IrVariantTag.Null, null)));
    Assert.That(held.Select(file => file.Path), Is.EquivalentTo(new[] { "Held.class", "Held$Variant.class" }));
    Assert.That(RunHarness(held, """
      public class Harness {
        public static void main(String[] args) {
          Object none = Held.F(1);
          System.out.println((none == Held$Variant.NULL) + " " + Held$Variant.tagOf(none) + " " + Held$Variant.tagOf(Held$Variant.UNDEFINED) + " " + Held$Variant.tagOf(new Object()));
        }
      }
      """), Is.EqualTo("true 1 256 9"));
  }

}
