using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Texts over the 65,535 bytes a constant of a class file holds (JVMS §4.4.7, #3029): joined once in a class of their
/// own and compared by <c>java -Xverify:all</c> with the text Java builds itself, and the refusal of what cannot be cut.
/// </summary>
[TestFixture]
public sealed class JvmLongTextTests {

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  /// <summary>The text of <paramref name="count"/> characters from <paramref name="first"/> on, 26 different ones; <see cref="JavaText"/> builds the same.</summary>
  private static string Text(int count, char first = 'a') => string.Create(count, first, static (written, from) => {
    for (var i = 0; i < written.Length; ++i)
      written[i] = (char)(from + (i % 26));
  });

  private const string JavaText = "static String text(int count, char first) { char[] all = new char[count]; for (int i = 0; i < count; ++i) all[i] = (char)(first + i % 26); return new String(all); }";

  private static IrFunction Give(string name, string text) => Function(name, IrType.String, [], new IrReturn(new IrStrConst(text)));

  /// <summary>Whether each Java condition holds in the emitted module, in order.</summary>
  private static string Holds(IrModule module, JvmProfile profile, params string[] conditions) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        {{JavaText}}
        public static void main(String[] args) {
      {{string.Join('\n', conditions.Select(condition => $"    System.out.println({condition});"))}}
        }
      }
      """).Replace('\n', ' ');
  }

  private static string True(int count) => string.Join(' ', Enumerable.Repeat("true", count));

  private static byte[][] TextClasses(IrModule module)
    => [.. JvmEmitter.Emit(module, null, _class).Where(file => file.Path.Contains("$Texts", StringComparison.Ordinal)).Select(file => file.GetBytes())];

  /// <summary>The lengths in bytes of the texts of a class that are longer than a name of the class is.</summary>
  private static int[] Parts(byte[] bytes) {
    var lengths = new List<int>();
    var at = 10;
    for (var index = 1; index < ((bytes[8] << 8) | bytes[9]); ++index) {
      var length = bytes[at] == 1 ? (bytes[at + 1] << 8) | bytes[at + 2] : 0;
      if (length > 1000 || (length > 0 && bytes[at + 3] == '#'))
        lengths.Add(length);

      at += bytes[at] switch { 1 => 3 + length, 7 or 8 => 3, _ => 5 };
    }

    return [.. lengths];
  }

  /// <summary>Test design 1 and 7: 524,288 characters, in every profile.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Text_OfHalfAMillionCharacters_IsUnchanged(JvmProfile profile)
    => Assert.That(Holds(new IrModule("Long", [Give("Get", Text(524288))]), profile, "Long.Get().equals(text(524288, 'a'))", "Long.Get() == Long.Get()"), Is.EqualTo(True(2)));

  /// <summary>Test design 2 and 3: a constant up to 65,535 bytes, then a class of parts, each as long as a constant can be.</summary>
  [TestCase(65535, new int[0])]
  [TestCase(65536, new[] { 65535, 1 })]
  [TestCase(131070, new[] { 65535, 65535 })]
  [TestCase(131071, new[] { 65535, 65535, 1 })]
  public void Text_AtTheLimit_HasTheseParts(int bytes, int[] parts) {
    // Every part differs from the others, since equal constants are one; the last character is one the parser finds.
    var text = string.Concat(Enumerable.Range(0, 3).Select(part => Text(65535, (char)('a' + part))))[..(bytes - 1)] + "#";
    var module = new IrModule("Long", [Give("Get", text)]);
    Assert.That(TextClasses(module).SelectMany(Parts), Is.EqualTo(parts));
    Assert.That(Holds(module, JvmProfile.Default,
      $"Long.Get().equals((text(65535, 'a') + text(65535, 'b') + text(65535, 'c')).substring(0, {bytes - 1}) + \"#\")"), Is.EqualTo("true"));
  }

  /// <summary>Test design 4: a character that no longer fits starts the next part, whole; the halves of a surrogate pair may be parted.</summary>
  [TestCase("\u00E9", 2, TestName = "Text_CutAtTwoBytes_IsUnchanged")]
  [TestCase("\u0000", 2, TestName = "Text_CutAtZero_IsUnchanged")]
  [TestCase("\u20AC", 3, TestName = "Text_CutAtThreeBytes_IsUnchanged")]
  [TestCase("\uD83D\uDE00", 3, TestName = "Text_CutInsideASurrogatePair_IsUnchanged")]
  public void Text_CutAtAWideCharacter_IsUnchanged(string wide, int bytes) {
    // The first character of the wide text fits at the end of the first part, just fits, or does not.
    var functions = Enumerable.Range(0, bytes + 1).Select(before => Give("Get" + before, Text(65535 - before) + wide + Text(50000))).ToArray();
    var module = new IrModule("Long", functions);
    Assert.That(TextClasses(module).SelectMany(Parts), Has.All.LessThanOrEqualTo(65535));
    var java = string.Concat(wide.Select(unit => $"(char)0x{(int)unit:X} + ")).Insert(0, "\"\" + ");
    Assert.That(Holds(module, JvmProfile.Default,
      [.. functions.Select((_, before) => $"Long.Get{before}().equals(text({65535 - before}, 'a') + ({java}\"\") + text(50000, 'a'))")]), Is.EqualTo(True(functions.Length)));
  }

  /// <summary>Test design 5: the texts of a module share a class, and equal ones a field; a module without a long text has no such class.</summary>
  [Test]
  public void Texts_OfOneModule_ShareAClass() {
    var module = new IrModule("Long", [Give("A", Text(70000)), Give("B", Text(70000, 'b')), Give("C", Text(70000))]);
    Assert.That(TextClasses(module), Has.Length.EqualTo(1));
    Assert.That(TextClasses(new IrModule("Long", [Give("A", Text(100))])), Is.Empty);
    Assert.That(Holds(module, JvmProfile.Default, "Long.A().equals(text(70000, 'a'))", "Long.B().equals(text(70000, 'b'))", "Long.A() == Long.C()"), Is.EqualTo(True(3)));
  }

  /// <summary>Test design 6: a table of texts, a variable set by the initializer of the module, a closure and a method of a class.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Text_WhereverItIsUsed_IsUnchanged(JvmProfile profile) {
    var table = IrModuleConst.OfStrings("Table", IrType.Array(IrType.String), ["short", Text(66000, 'b')]);
    var global = new IrGlobal("Kept", IrType.String, new IrStrConst(Text(66000, 'c')));
    var started = new IrGlobal("Started", IrType.String, new IrStrConst(""));
    var closure = L("closure", IrType.Function(IrType.String));
    var type = new IrClassType("Holder") { IsSealed = true };
    var constructor = new IrConstructor("Holder..ctor");
    var method = new IrMethod("Read", "Holder.Read", false);
    type.Define([]);
    type.Inherit(null, []);
    type.DefineMembers([constructor], [method], [], []);
    var self = L("this", IrType.Object(type));
    var module = new IrModule("Long", [
      Function("Start", false, IrType.Void, [], new IrGlobalAssign(started, new IrStrConst(Text(66000, 'd')))),
      Function("Holder..ctor", false, IrType.Void, [self]),
      Function("Holder.Read", false, IrType.String, [self], new IrReturn(new IrStrConst(Text(66000, 'e')))),
      Function("InTable", IrType.String, [], new IrReturn(new IrArrayLoad(new IrConstRef(table), I(1)))),
      Function("InGlobal", IrType.String, [], new IrReturn(new IrGlobalRef(global))),
      Function("InStart", IrType.String, [], new IrReturn(new IrGlobalRef(started))),
      Function("InClosure", IrType.String, [],
        new IrDeclare(closure, IrLambda.Of([], IrType.String, [], Block(new IrReturn(new IrStrConst(Text(66000, 'f')))))),
        new IrReturn(new IrInvoke(IrType.String, R(closure), []))),
      Function("InMethod", IrType.String, [], new IrReturn(new IrMethodCall(IrType.String, method, new IrNew(IrType.Object(type), constructor, []), [])))
    ], [table]) { Globals = [global, started], Initializer = "Start", Types = [type] };
    Assert.That(Holds(module, profile,
      "Long.InTable().equals(text(66000, 'b'))", "Long.InGlobal().equals(text(66000, 'c'))", "Long.InStart().equals(text(66000, 'd'))",
      "Long.InMethod().equals(text(66000, 'e'))", "Long.InClosure().equals(text(66000, 'f'))"), Is.EqualTo(True(5)));
    Assert.That(TextClasses(module), Has.Length.EqualTo(1));
  }

  private static void Refused(IrModule module, string refusal) {
    Assert.That(JvmEmitter.Check(module).Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] { (JvmEmitter.UnsupportedConstructCode, refusal) }));
    Assert.That(() => JvmEmitter.Emit(module), Throws.ArgumentException.With.Message.Contains(refusal));
  }

  /// <summary>Test design 8: a name is one constant, so one over the limit is refused.</summary>
  [Test]
  public void Name_AtTheLimit_LoadsAndOneByteMoreIsRefused() {
    IrModule Named(int count) => new("Long", [Function("Get", IrType.I32, [], new IrReturn(I(7))), Function(new string('a', count), IrType.I32, [], new IrReturn(I(8)))]);
    Assert.That(Holds(Named(65535), JvmProfile.Default, "Long.Get() == 7"), Is.EqualTo("true"));
    Refused(Named(65536), $"the name '{new string('a', 32)}…' has 65536 bytes, a name of a class file holds 65535");
  }

  /// <summary>Test design 9: the pool counts its entries in 16 bits, and a <c>long</c> takes two.</summary>
  [Test]
  public void Pool_AtTheLimit_TakesNoFurtherConstant() {
    static ConstantPool Of(int entries) {
      var pool = new ConstantPool();
      for (var i = 0; i < entries; ++i)
        pool.AddInteger(i);
      return pool;
    }

    Assert.That(Of(65533).AddInteger(-1), Is.EqualTo(65534));
    Assert.That(Of(65532).AddLong(-1), Is.EqualTo(65533));
    Assert.That(() => Of(65534).AddInteger(-1), Throws.TypeOf<JvmClassFileLimitException>());
    Assert.That(() => Of(65533).AddLong(-1), Throws.TypeOf<JvmClassFileLimitException>());
    Assert.That(Of(65534).AddInteger(3), Is.EqualTo(4), "a constant the pool has");
  }

  /// <summary>Test design 9: a module of more constants than a class holds is refused.</summary>
  [Test]
  public void Module_OfTooManyConstants_IsRefused() {
    // A text takes two entries, itself and the string that names it.
    var texts = IrType.Array(IrType.String);
    IrFunction Array(int function) => Function("F" + function, texts, [],
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, texts, [.. Enumerable.Range(0, 7000).Select(index => new IrStrConst($"{function}:{index}"))])));
    Refused(new("Long", [.. Enumerable.Range(0, 5).Select(Array)]), "a class of the module has more than 65534 constants, the most a class file holds");
  }

  /// <summary>Test design 10: the JVM frontend refuses the joined text rather than read another one.</summary>
  [Test]
  public void Text_ReadByTheFrontend_IsRefused() {
    var jar = JvmEmitter.Emit(new IrModule("Long", [Give("Get", Text(70000))])).Single();
    var result = JvmFrontend.Import(jar.Path, jar.GetBytes());
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics, Is.Not.Empty);
  }

}
