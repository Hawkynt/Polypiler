using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Backends.Jvm;

namespace Polypiler.Tests.VolatileAccess;

public sealed partial class VolatileTargetTests {

  // ---------------------------------------------------------------- JVM (#2049)

  /// <summary>Test design row 3: below Java 9 the refusal stays, by name; from Java 9 on the module is emitted.</summary>
  [Test]
  public void Jvm_BelowJava9_KeepsTheRefusal() {
    var module = Imported();
    Assert.That(JvmEmitter.Check(module, JvmProfile.Java8).Select(problem => $"{problem.Code}: {problem.Message}"),
      Has.Some.EqualTo("PLY3151: type 'volatile span<i32>' in function 'poll' is not supported by the JVM backend"));
    Assert.That(JvmEmitter.Check(module, JvmProfile.Java17), Is.Empty);
    Assert.That(JvmEmitter.Check(module, JvmProfile.Java21), Is.Empty);
  }

  /// <summary>
  /// Test design rows 1, 2, 4 and 5: every element type round-trips through the VarHandle of its array type, an
  /// index outside the view throws, and java -Xverify:all accepts the class.
  /// </summary>
  [Test, Category("EndToEnd")]
  public void Jvm_EachElementType_RoundTripsThroughItsVarHandle() {
    var checks = new List<string>();
    var files = new List<GeneratedFile>();
    foreach (var (element, index) in _elements.Select((element, index) => (element, index))) {
      var module = Accessors(element) with { Name = $"Regs{index}" };
      files.AddRange(JvmEmitter.Emit(module, JvmProfile.Java17, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }));
      var (java, value) = JavaSample(element);
      checks.Add($"{{ {java}[] a = new {java}[2]; Regs{index}.Poke(a, 1, {value}); System.out.println(a[1] == {value} && Regs{index}.Peek(a, 1) == {value} && throwsIndex(() -> Regs{index}.Peek(a, 2))); }}");
    }

    var output = JvmTestRunner.RunHarness(files, $$"""
      public class Harness {
        static boolean throwsIndex(Runnable r) {
          try { r.run(); return false; } catch (IndexOutOfBoundsException e) { return true; }
        }
        public static void main(String[] args) {
          {{string.Join("\n    ", checks)}}
        }
      }
      """);
    Assert.That(output.Split('\n'), Has.Length.EqualTo(_elements.Length).And.All.EqualTo("true"));
  }

  private static (string Type, string Value) JavaSample(IrType element) => element.Kind switch {
    IrTypeKind.I8 or IrTypeKind.U8 => ("byte", "(byte)-7"),
    IrTypeKind.I16 => ("short", "(short)-30000"),
    IrTypeKind.U16 => ("char", "(char)65000"),
    IrTypeKind.I32 or IrTypeKind.U32 => ("int", "Integer.MIN_VALUE"),
    IrTypeKind.I64 or IrTypeKind.U64 => ("long", "Long.MIN_VALUE"),
    IrTypeKind.F32 => ("float", "-1.5f"),
    _ => ("double", "Double.MIN_VALUE")
  };

  /// <summary>The class holds one VarHandle field per array type and makes it in its initializer.</summary>
  [Test]
  public void Jvm_TheClass_HoldsOneVarHandlePerArrayType() {
    var bytes = JvmEmitter.Emit(Imported(), JvmProfile.Java21, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).First(file => file.Path.EndsWith(".class", StringComparison.Ordinal) && !file.Path.Contains('$', StringComparison.Ordinal)).BinaryContent!;
    var text = System.Text.Encoding.Latin1.GetString(bytes);
    Assert.That(text, Does.Contain("$vh_I").And.Contain("$vh_B").And.Contain("arrayElementVarHandle").And.Contain("getVolatile").And.Contain("setVolatile"));
    Assert.That(text.Split("$vh_I").Length - 1, Is.EqualTo(1));
  }

}
