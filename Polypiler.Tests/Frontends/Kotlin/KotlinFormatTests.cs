using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>"…".format(args)</c> and <c>String.format</c> of a constant format in the Kotlin frontend (#2920): what a
/// snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on the JVM printed for the same snippet; the
/// C#; and what is refused - every conversion whose text is the default locale's among it.
/// </summary>
[TestFixture]
public sealed class KotlinFormatTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", "import java.util.Locale\n" + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", "import java.util.Locale\n" + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("hexadecimal", "fun f(): String = \"[%5x][%-5x][%05X][%x][%x][%x]\".format(255, 255, 255, (-1).toByte(), (-1).toShort(), 0)", "[   ff][ff   ][000FF][ff][ffff][0]")]
  [TestCase("two hexadecimal digits", "fun f(): String = \"%02x\".format(10.toByte()) + \" \" + \"%02x\".format((-1).toByte()) + \" \" + \"%02x\".format(255) + \" \" + \"%02X\".format(-1) + \" \" + \"%x\".format(-1L)", "0a ff ff FFFFFFFF ffffffffffffffff")]
  [TestCase("decimal in Locale.ROOT", "fun f(): String = String.format(Locale.ROOT, \"[%+d][%05d][%-5d][%d][%5d][%+05d]\", 42, -42, 42, Long.MIN_VALUE, -7, 7)", "[+42][-0042][42   ][-9223372036854775808][   -7][+0007]")]
  [TestCase("decimal and hexadecimal", "fun f(): String = String.format(java.util.Locale.ROOT, \"%d%02X\", 3, 7)", "307")]
  [TestCase("strings, characters and percent", "fun f(): String { val n: String? = null; return \"[%s][%5s][%-5s][%s][%s][%c][%%][%s]\".format(\"ab\", \"ab\", \"ab\", 12, true, 'z', n) }", "[ab][   ab][ab   ][12][true][z][%][null]")]
  [TestCase("String.format without a locale", "fun f(): String = String.format(\"%s=%02x\", \"k\", 10)", "k=0a")]
  [TestCase("no specifier", "fun f(): String = \"plain\".format()", "plain")]
  [TestCase("an empty format", "fun f(): String = \"\".format()", "")]
  [TestCase("hex of bytes joined", "fun f(): String = byteArrayOf(1, -2, 127).joinToString(\"\") { \"%02x\".format(it) }", "01fe7f")]
  [TestCase("characters of the file and of an object", "val plain = 'k'\nval chosen = if (plain == 'k') 'x' else 'y'\nclass C(val c: Char)\nfun f(): String = \"%s%c%3s|\".format(chosen, chosen, C('h').c)", "xx  h|")]
  public void AFormat_IsWhatJavaWrites(string name, string source, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty, name);
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo(expected), name);
    });
  }

  private const string Fixed = "fun f(x: Double): String = String.format(Locale.ROOT, \"%.3f\", x) + \"|\" + String.format(Locale.ROOT, \"%.1f %.0f %.2f %f\", x, x, -x, x)\n"
    + "fun w(x: Double): String = String.format(\"[%12.3f][%-12.2f][%012.1f][%+.2f][%+010.1f][%f]\", x, x, x, x, x, x)\nfun g(x: Float): String = \"%.4f %.20f\".format(Locale.ROOT, x, x)";

  // What kotlinc 2.4.21 on JDK 27 printed (#4415): half up on the digits of Double.toString, a Float as the Double it is.
  [TestCase(23.976023976, "23.976|24.0 24 -23.98 23.976024", "[      23.976][23.98       ][0000000024.0][+23.98][+0000024.0][23.976024]", "23.9760 23.97602462768554700000")]
  [TestCase(2.0005, "2.001|2.0 2 -2.00 2.000500", "[       2.001][2.00        ][0000000002.0][+2.00][+0000002.0][2.000500]", "2.0005 2.00049996376037600000")]
  [TestCase(0.0005, "0.001|0.0 0 -0.00 0.000500", "[       0.001][0.00        ][0000000000.0][+0.00][+0000000.0][0.000500]", "0.0005 0.00050000002374872570")]
  [TestCase(1.0E-4, "0.000|0.0 0 -0.00 0.000100", "[       0.000][0.00        ][0000000000.0][+0.00][+0000000.0][0.000100]", "0.0001 0.00009999999747378752")]
  [TestCase(-0.5, "-0.500|-0.5 -1 0.50 -0.500000", "[      -0.500][-0.50       ][-000000000.5][-0.50][-0000000.5][-0.500000]", "-0.5000 -0.50000000000000000000")]
  [TestCase(0.5, "0.500|0.5 1 -0.50 0.500000", "[       0.500][0.50        ][0000000000.5][+0.50][+0000000.5][0.500000]", "0.5000 0.50000000000000000000")]
  [TestCase(1.5, "1.500|1.5 2 -1.50 1.500000", "[       1.500][1.50        ][0000000001.5][+1.50][+0000001.5][1.500000]", "1.5000 1.50000000000000000000")]
  [TestCase(2.5, "2.500|2.5 3 -2.50 2.500000", "[       2.500][2.50        ][0000000002.5][+2.50][+0000002.5][2.500000]", "2.5000 2.50000000000000000000")]
  [TestCase(999.9995, "1000.000|1000.0 1000 -1000.00 999.999500", "[    1000.000][1000.00     ][0000001000.0][+1000.00][+0001000.0][999.999500]", "999.9995 999.99951171875000000000")]
  [TestCase(1234567.891, "1234567.891|1234567.9 1234568 -1234567.89 1234567.891000", "[ 1234567.891][1234567.89  ][0001234567.9][+1234567.89][+1234567.9][1234567.891000]", "1234567.8750 1234567.87500000000000000000")]
  [TestCase(1.0E20, "100000000000000000000.000|100000000000000000000.0 100000000000000000000 -100000000000000000000.00 100000000000000000000.000000", "[100000000000000000000.000][100000000000000000000.00][100000000000000000000.0][+100000000000000000000.00][+100000000000000000000.0][100000000000000000000.000000]", "100000002004087730000.0000 100000002004087730000.00000000000000000000")]
  [TestCase(0.0, "0.000|0.0 0 -0.00 0.000000", "[       0.000][0.00        ][0000000000.0][+0.00][+0000000.0][0.000000]", "0.0000 0.00000000000000000000")]
  [TestCase(-0.0, "-0.000|-0.0 -0 0.00 -0.000000", "[      -0.000][-0.00       ][-000000000.0][-0.00][-0000000.0][-0.000000]", "-0.0000 -0.00000000000000000000")]
  [TestCase(double.NaN, "NaN|NaN NaN NaN NaN", "[         NaN][NaN         ][         NaN][NaN][       NaN][NaN]", "NaN NaN")]
  [TestCase(double.PositiveInfinity, "Infinity|Infinity Infinity -Infinity Infinity", "[    Infinity][Infinity    ][    Infinity][+Infinity][ +Infinity][Infinity]", "Infinity Infinity")]
  [TestCase(double.NegativeInfinity, "-Infinity|-Infinity -Infinity Infinity -Infinity", "[   -Infinity][-Infinity   ][   -Infinity][-Infinity][ -Infinity][-Infinity]", "-Infinity -Infinity")]
  public void AFixedFormat_IsWhatJavaWrites(double x, string plain, string flagged, string single) {
    var module = Import(Fixed);
    var interpreter = IrInterpreter.Instantiate(module);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.Multiple(() => {
      Assert.That(interpreter.Call("f", [x]), Is.EqualTo(plain));
      Assert.That(interpreter.Call("w", [x]), Is.EqualTo(flagged));
      Assert.That(interpreter.Call("g", [(float)x]), Is.EqualTo(single));
      Assert.That(compiled.Method("f").Invoke(null, [x]), Is.EqualTo(plain));
      Assert.That(compiled.Method("w").Invoke(null, [x]), Is.EqualTo(flagged));
      Assert.That(compiled.Method("g").Invoke(null, [(float)x]), Is.EqualTo(single));
    });
  }

  [Test]
  public void Formats_RunInCSharp() {
    var module = Import("fun f(): String = String.format(Locale.ROOT, \"[%+05d][%-4d][%x][%5s][%c]\", -42, 7, (-1).toByte(), \"ab\", 'q') + \"%08X\".format(-2)");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("[-0042][7   ][ff][   ab][q]FFFFFFFE"), text);
  }

  [TestCase("%d in the default locale", "fun f(): String = \"%d\".format(1)", "without Locale.ROOT")]
  [TestCase("another locale", "fun f(): String = String.format(Locale.GERMAN, \"%d\", 1)", "a locale other than")]
  [TestCase("a scientific conversion", "fun f(): String = String.format(Locale.ROOT, \"%.1e\", 1.5)", "the format specifier at 0")]
  [TestCase("a general conversion", "fun f(): String = \"%g\".format(1.5)", "the format specifier at 0")]
  [TestCase("a hexadecimal float", "fun f(): String = \"%a\".format(1.5)", "the format specifier at 0")]
  [TestCase("grouping", "fun f(): String = \"%,.2f\".format(1.5)", "the format specifier at 0")]
  [TestCase("a precision of %d", "fun f(): String = String.format(Locale.ROOT, \"%.2d\", 1)", "the format specifier at 0")]
  [TestCase("a point without a precision", "fun f(): String = \"%.f\".format(1.5)", "the format specifier at 0")]
  [TestCase("a precision of five digits", "fun f(): String = \"%.10000f\".format(1.5)", "the format specifier at 0")]
  [TestCase("%f of an Int", "fun f(): String = \"%f\".format(1)", "IllegalFormatConversionException")]
  [TestCase("%f with the flags - and 0", "fun f(): String = \"%-08.2f\".format(1.5)", "the flags '-0'")]
  [TestCase("%f with 0 and no width", "fun f(): String = \"%0.2f\".format(1.5)", "the flags '0'")]
  [TestCase("%S", "fun f(): String = \"%S\".format(\"a\")", "upper case is the locale's")]
  [TestCase("an index", "fun f(): String = \"%1\\$s\".format(\"a\")", "the format specifier at 0")]
  [TestCase("a computed format", "fun f(): String { val p = \"%s\" + \"\".length; return p.format(\"a\") }", "must be a constant")]
  [TestCase("too few arguments", "fun f(): String = \"%s %s\".format(\"a\")", "MissingFormatArgumentException")]
  [TestCase("too many arguments", "fun f(): String = \"%s\".format(\"a\", \"b\")", "more arguments")]
  [TestCase("a flag Java refuses", "fun f(): String = \"%-s\".format(\"a\")", "the flags '-'")]
  [TestCase("zero without a width", "fun f(): String = \"%0x\".format(1)", "the flags '0'")]
  [TestCase("zero of a string", "fun f(): String = \"%05s\".format(\"a\")", "the flags '0'")]
  [TestCase("plus of hexadecimal", "fun f(): String = \"%+x\".format(1)", "the flags '+'")]
  [TestCase("a repeated flag", "fun f(): String = String.format(Locale.ROOT, \"%--5d\", 1)", "the flags '--'")]
  [TestCase("percent with a width", "fun f(): String = \"%5%\".format()", "%% with flags")]
  [TestCase("%c of a number", "fun f(): String = \"%c\".format(65)", "IllegalFormatConversionException")]
  [TestCase("%x of a string", "fun f(): String = \"%x\".format(\"a\")", "IllegalFormatConversionException")]
  [TestCase("%x of an unsigned number", "fun f(): String = \"%x\".format(1u)", "IllegalFormatConversionException")]
  [TestCase("a spread argument", "fun f(): String { val a = arrayOf(\"x\"); return \"%s\".format(*a) }", "named or spread")]
  [TestCase("String.format without a format", "fun f(): String = String.format(Locale.ROOT)", "without a format")]
  public void AFormatOutsideTheSubset_IsRefused(string name, string source, string expected)
    => Assert.That(Diagnostics(source), Does.Contain(expected), name);

}
