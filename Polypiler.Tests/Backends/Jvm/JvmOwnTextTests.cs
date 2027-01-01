using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The text a source gives the objects of a class is the <c>toString()</c> of the class (#4396), which the JVM writes of an
/// exception nothing catches. The texts of the errors are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JvmOwnTextTests {

  private const string Errors = """
    class MyErr extends Error { constructor(m) { super(m); this.name = 'Custom'; } }
    class Sub extends MyErr { constructor(m) { super(m); } }
    class Blank extends Error { constructor(m) { super(m); this.name = ''; } }
    /** @param {int32} k @returns {number} */
    export function f(k) {
      if (k === 0) throw new MyErr('boom');
      if (k === 1) { const e = new MyErr('x'); e.name = 'Set'; throw e; }
      if (k === 2) throw new MyErr('');
      if (k === 3) throw new Blank('q');
      if (k === 4) throw new Sub('s');
      return k;
    }
    """;

  private static IrModule Imported(string source, string profile) {
    var imported = JavaScriptFrontend.Import("M.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module, JvmProfile.Parse(profile));
  }

  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void Error_ThatNamesItself_HasTheTextOfNode(string profile) {
    var output = RunHarness(JvmEmitter.Emit(Imported(Errors, profile), JvmProfile.Parse(profile)), """
      public class Harness {
        public static void main(String[] args) {
          for (int k = 0; k < 5; k++)
            try { M.f(k); } catch (RuntimeException e) { System.out.println(e + "|" + e.getMessage()); }
        }
      }
      """);

    Assert.That(output, Is.EqualTo("Custom: boom|boom\nSet: x|x\nCustom|\nq|q\nCustom: s|s"));
  }

  [Test]
  public void Error_NothingCatches_IsWrittenAsNodeWritesIt() {
    var module = Imported("""
      class MyErr extends Error { constructor(m) { super(m); this.name = 'Custom'; } }
      /** @returns {void} */
      export function main() { throw new MyErr('boom'); }
      """, "jvm/21");

    var run = RunJar(JvmEmitter.Emit(module, JvmProfile.Parse("jvm/21")).Single());

    Assert.That(run.ExitCode, Is.Not.Zero);
    Assert.That(new StringReader(run.Stderr).ReadLine(), Is.EqualTo("Exception in thread \"main\" Custom: boom"));
  }

  /// <summary>A class of the source that has a <c>toString()</c> of its own keeps it, one with another <c>toString</c> gets the text beside it.</summary>
  [TestCase(false, "text")]
  [TestCase(true, "method")]
  public void Class_WithAMethodToString_KeepsIt(bool hasSameSignature, string expected) {
    var type = new IrClassType("Holder") { IsSealed = true };
    type.Define([]);
    type.Inherit(null, []);
    var constructor = new IrConstructor("Holder..ctor");
    type.DefineMembers([constructor], [new IrMethod("toString", "Holder.toString", false)], [], []);
    type.DefineValue(null, [], "Holder$text");
    var self = IrType.Object(type);
    var module = new IrModule("M", [
      Function("Holder..ctor", false, IrType.Void, [L("this", self)], new IrReturn(null)),
      Function("Holder.toString", IrType.String, hasSameSignature ? [L("this", self)] : [L("this", self), L("radix", IrType.I32)], new IrReturn(new IrStrConst("method"))),
      Function("Holder$text", false, IrType.String, [L("it", self)], new IrReturn(new IrStrConst("text"))),
      Function("make", self, [], new IrReturn(new IrNew(self, constructor, [])))
    ]) { Types = [type] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);

    var output = RunHarness(JvmEmitter.Emit(module, JvmProfile.Parse("jvm/21")),
      "public class Harness { public static void main(String[] args) { System.out.println(M.make()); } }");

    Assert.That(output, Is.EqualTo(expected));
  }

  /// <summary>A Kotlin data class is written to a caller in Java as kotlinc's <c>toString()</c> writes it.</summary>
  [Test]
  public void DataClass_FromKotlin_IsWrittenAsKotlinWritesIt() {
    var imported = KotlinFrontend.Import("M.kt", """
      data class Point(val x: Int, val name: String?)
      fun make(x: Int): Point = Point(x, if (x > 1) "p" else null)
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module, JvmProfile.Parse("jvm/21"));

    var output = RunHarness(JvmEmitter.Emit(module, JvmProfile.Parse("jvm/21")),
      $"public class Harness {{ public static void main(String[] args) {{ System.out.println({JvmTypeMapper.ClassName(module.Name)}.make(1) + \" \" + {JvmTypeMapper.ClassName(module.Name)}.make(2)); }} }}");

    Assert.That(output, Is.EqualTo("Point(x=1, name=null) Point(x=2, name=p)"));
  }

}
