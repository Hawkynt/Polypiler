using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The handlers that select an index outside a list (#3086), run by <c>java -Xverify:all</c>: a module that has one throws a
/// class of its own there, every other module what the lists of the JDK throw. The expected values are those .NET 10 prints for
/// the same source.
/// </summary>
[TestFixture]
public sealed class JvmArgumentOutOfRangeTests {

  private const string Own = "Lists$ArgumentOutOfRangeException";

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static IrModule Module(IrModule? module, IEnumerable<Diagnostic> diagnostics) {
    Assert.That(module, Is.Not.Null, string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message)));
    return module! with { Name = "Lists" };
  }

  private static IrModule CSharp(string source) {
    var imported = CSharpFrontend.Import("Lists.cs", source);
    return Module(imported.Module, imported.Diagnostics);
  }

  private static string[] Classes(IrModule module) => [.. JvmEmitter.Emit(module, null, _class).Select(file => file.Path)];

  /// <summary>What Java prints for the expressions, one line each; the class of the exception where one throws.</summary>
  private static string[] Java(IrModule module, JvmProfile? profile, IEnumerable<string> expressions) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var calls = new StringBuilder();
    foreach (var expression in expressions)
      calls.Append(CultureInfo.InvariantCulture, $"    try {{ System.out.println({expression}); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n");
    return RunHarness(JvmEmitter.Emit(module, profile), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n").Split('\n');
  }

  private const string Actions = """
      static void Act(int kind, int i) {
        var s = new List<string> { "a", "b" }; var n = new List<int> { 1, 2 }; var a = new int[2]; string t = "ab";
        switch (kind) {
          case 0: s[i] = "x"; break;
          case 1: n[i] = 7; break;
          case 2: a[i] = 7; break;
          case 3: if (s[i] == "q") a[0] = 1; break;
          case 4: if (n[i] == 9) a[0] = 1; break;
          case 5: s.Insert(i, "x"); break;
          case 6: n.Insert(i, 3); break;
          case 7: s.RemoveAt(i); break;
          case 8: n.RemoveAt(i); break;
          case 9: if (t[i] == 'q') a[0] = 1; break;
          case 10: throw new ArgumentException("m");
          case 11: throw new ArgumentOutOfRangeException();
          case 12: throw new IndexOutOfRangeException();
        }
      }
    """;

  /// <summary>
  /// Thirteen failures at the indices -1 to 3 against five sets of handlers: a digit is the handler that ran, 0 none, <c>!</c>
  /// an exception no handler took.
  /// </summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryFailure_ReachesTheHandlerOfDotNet(string profile) {
    var module = CSharp($$"""
      using System; using System.Collections.Generic;
      public static class Lists {
      {{Actions}}
        public static int Range(int k, int i) { try { Act(k, i); } catch (ArgumentOutOfRangeException) { return 1; } return 0; }
        public static int Arg(int k, int i) { try { Act(k, i); } catch (ArgumentException) { return 1; } return 0; }
        public static int Index(int k, int i) { try { Act(k, i); } catch (IndexOutOfRangeException) { return 1; } return 0; }
        public static int Order(int k, int i) { try { Act(k, i); } catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; } catch (IndexOutOfRangeException) { return 3; } return 0; }
        public static int Filter(int k, int i) { try { Act(k, i); } catch (ArgumentOutOfRangeException) when (i > 0) { return 1; } catch (Exception e) { return e is ArgumentException ? 2 : 3; } return 0; }
      }
      """);
    var harness = new StringBuilder("public class Harness {\n  public static void main(String[] args) {\n    StringBuilder line;\n");
    foreach (var function in new[] { "Range", "Arg", "Index", "Order", "Filter" })
      harness.Append(CultureInfo.InvariantCulture, $"    line = new StringBuilder();\n    for (int k = 0; k < 13; ++k) {{ if (k > 0) line.append(' '); for (int i = -1; i < 4; ++i) try {{ line.append(Lists.{function}(k, i)); }} catch (RuntimeException problem) {{ line.append('!'); }} }}\n    System.out.println(line);\n");
    harness.Append("  }\n}\n");

    var selected = JvmProfile.Parse(profile);
    Assert.That(JvmEmitter.Check(module, selected), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(module, selected), harness.ToString()).Split('\n'), Is.EqualTo(new[] {
      "10011 10011 !00!! 10011 10011 10001 10001 10011 10011 !00!! !!!!! 11111 !!!!!",
      "10011 10011 !00!! 10011 10011 10001 10001 10011 10011 !00!! 11111 11111 !!!!!",
      "!00!! !00!! 10011 !00!! !00!! !000! !000! !00!! !00!! 10011 !!!!! !!!!! 11111",
      "10011 10011 30033 10011 10011 10001 10001 10011 10011 30033 22222 11111 33333",
      "20011 20011 30033 20011 20011 20001 20001 20011 20011 30033 22222 22111 33333"
    }));
  }

  /// <summary>Kotlin throws <c>IndexOutOfBoundsException</c> for a list and <c>IllegalArgumentException</c> for <c>require</c>, and catches each alone.</summary>
  [Test]
  public void Kotlin_TellsAFailedRequireFromAnIndexOutside() {
    var imported = KotlinFrontend.Import("Lists.kt", """
      fun act(k: Int, i: Int) {
        val s = mutableListOf("a", "b"); val a = IntArray(2)
        if (k == 0) s[i] = "x"
        if (k == 1) a[i] = 7
        if (k == 2) require(i == 0) { "no" }
      }
      fun arg(k: Int, i: Int): Int { try { act(k, i) } catch (e: IllegalArgumentException) { return 1 }; return 0 }
      fun index(k: Int, i: Int): Int { try { act(k, i) } catch (e: IndexOutOfBoundsException) { return 1 }; return 0 }
      """);
    var module = Module(imported.Module, imported.Diagnostics);
    Assert.That(Java(module, null, ["Lists.arg(2, 5)", "Lists.arg(2, 0)", "Lists.arg(0, 1)", "Lists.index(0, 2)", "Lists.index(1, 2)", "Lists.index(0, 1)", "Lists.index(2, 5)", "Lists.arg(1, 2)", "Lists.arg(0, 2)"]),
      Is.EqualTo(new[] { "1", "0", "0", "1", "1", "0", "java.lang.IllegalArgumentException", "java.lang.ArrayIndexOutOfBoundsException", "java.lang.IndexOutOfBoundsException" }));
  }

  /// <summary>
  /// The call in a method of a class; a list a checked loop changes, whose failed write is no change; a class derived from the
  /// exception; the message and the inner exception.
  /// </summary>
  [Test]
  public void ClassesAndMessages_AreThoseOfDotNet() {
    var module = CSharp("""
      using System; using System.Collections.Generic;
      public sealed class Far : ArgumentOutOfRangeException { public Far(string m, Exception e) : base(m, e) { } }
      public sealed class Box {
        public string Swap(List<string> l, int i, string x) { var old = l[i]; l[i] = x; return old; }
        public void Put(List<string> l, int i, string x) { l.Insert(i, x); }
        public void Drop(List<string> l, int i) { l.RemoveAt(i); }
      }
      public static class Lists {
        public static string Methods() {
          var b = new Box(); var l = new List<string>(); var r = ""; b.Put(l, 0, "a"); b.Put(l, 1, "b"); r += b.Swap(l, 1, "c"); b.Drop(l, 0); r += b.Swap(l, 0, "d");
          try { b.Swap(l, 1, "e"); } catch (ArgumentOutOfRangeException) { r += "1"; }
          try { b.Put(l, 2, "e"); } catch (ArgumentOutOfRangeException) { r += "2"; }
          try { b.Drop(l, -1); } catch (ArgumentOutOfRangeException) { r += "3"; }
          return r;
        }
        public static int Loop() { var l = new List<string> { "a", "bb" }; var s = 0; foreach (var x in l) { try { l[2] = x; } catch (ArgumentOutOfRangeException) { s = s * 10 + x.Length; } } return s; }
        public static string Derived() { try { throw new Far("far", new InvalidOperationException("why")); } catch (ArgumentOutOfRangeException e) { return e.Message + e.InnerException.Message; } }
        public static string Thrown() { try { throw new ArgumentOutOfRangeException("m", new InvalidOperationException("why")); } catch (ArgumentException e) { return e.InnerException.Message; } }
        public static string Default() { try { throw new ArgumentOutOfRangeException(); } catch (ArgumentException e) { return e.Message; } }
      }
      """);
    Assert.That(Java(module, null, ["Lists.Methods()", "Lists.Loop()", "Lists.Derived()", "Lists.Thrown()", "Lists.Default()"]),
      Is.EqualTo(new[] { "bc123", "12", "farwhy", "why", "Specified argument was out of the range of valid values." }));
  }

  /// <summary>The class is written where a handler, a test or a cast names it, its base or that of an array, and something throws it.</summary>
  [TestCase("try { l[i] = \"b\"; } catch (ArgumentOutOfRangeException) { return 1; }", true, TestName = "Own_WhereAHandlerNamesIt")]
  [TestCase("try { l[i] = \"b\"; } catch (ArgumentException) { return 1; }", true, TestName = "Own_WhereAHandlerNamesItsBase")]
  [TestCase("try { l[i] = \"b\"; } catch (IndexOutOfRangeException) { return 1; }", true, TestName = "Own_WhereAHandlerNamesThatOfAnArray")]
  [TestCase("try { l[i] = \"b\"; } catch (Exception e) { return e is ArgumentException ? 1 : 2; }", true, TestName = "Own_WhereATestNamesItsBase")]
  [TestCase("try { l[i] = \"b\"; } catch (Exception e) { return ((ArgumentOutOfRangeException)e).Message.Length; }", true, TestName = "Own_WhereACastNamesIt")]
  [TestCase("try { l[i] = \"b\"; } catch (Exception e) { return (e as ArgumentOutOfRangeException) == null ? 1 : 2; }", true, TestName = "Own_WhereAnAsCastNamesIt")]
  [TestCase("Func<int> f = () => { try { l[i] = \"b\"; } catch (ArgumentException) { return 1; } return 0; }; return f();", true, TestName = "Own_WhereAHandlerInAFunctionValueNamesIt")]
  [TestCase("try { l[i] = \"b\"; } catch (Exception) { return 1; }", false, TestName = "Jdk_WhereAHandlerTakesEveryException")]
  [TestCase("try { l[i] = \"b\"; } catch (InvalidOperationException) { return 1; }", false, TestName = "Jdk_WhereAHandlerNamesAnotherClass")]
  [TestCase("l[i] = \"b\"; if (i > 9) throw new ArgumentOutOfRangeException();", false, TestName = "Jdk_WithoutAHandler")]
  [TestCase("var a = new int[1]; try { a[i] = 1; } catch (IndexOutOfRangeException) { return 1; }", false, TestName = "Jdk_WhereNothingThrowsIt")]
  public void OwnClassOrNot(string body, bool own) {
    var module = CSharp($$"""
      using System; using System.Collections.Generic;
      public static class Lists { public static int Run(int i) { var l = new List<string> { "a" }; {{(own ? "" : "l.Clear(); l.Add(\"a\"); ")}}{{body}} return l.Count; } }
      """);
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    Assert.That(Classes(module).Contains(Own + ".class"), Is.EqualTo(own));
  }

  /// <summary>Without a handler that asks, a Java caller sees the exceptions of the JDK, as before.</summary>
  [Test]
  public void WithoutAHandler_TheJdkThrows() {
    var module = CSharp("""
      using System; using System.Collections.Generic;
      public static class Lists {
        public static string Text(int i) { var l = new List<string> { "a" }; return l[i]; }
        public static int Number(int i) { var l = new List<int> { 5 }; return l[i]; }
        public static int Guard(int i) { if (i > 0) throw new ArgumentOutOfRangeException(); return i; }
      }
      """);
    const string outside = "java.lang.IndexOutOfBoundsException";
    Assert.That(Java(module, null, ["Lists.Text(0)", "Lists.Text(1)", "Lists.Number(0)", "Lists.Number(1)", "Lists.Guard(1)"]),
      Is.EqualTo(new[] { "a", outside, "5", outside, "java.lang.IllegalArgumentException" }));
  }

  /// <summary>A declared type that has the name keeps it.</summary>
  [Test]
  public void DeclaredTypeWithTheName_KeepsIt() {
    var element = IrType.String;
    var list = L("list", IrType.List(element));
    var named = new IrStructType(Own);
    named.Define([new IrField("X", IrType.I32, false)]);
    var module = new IrModule("Lists", [Function("run", IrType.I32, [],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
      new IrTry(
        Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [R(list), I(0)]))),
        [new IrCatch(IrExceptionClass.ArgumentOutOfRangeException, null, null, Block(new IrReturn(I(1))))], null),
      new IrReturn(new IrFieldLoad(new IrStructNew(IrType.Struct(named), [I(0)]), named.Fields[0])))]) { Types = [named] };
    Assert.That(Java(module, null, ["Lists.run()"]), Is.EqualTo(new[] { "1" }));
    Assert.That(Classes(module), Is.EquivalentTo(new[] { "Lists.class", Own + ".class", Own + "2.class" }));
  }

  /// <summary>The failure of a view is an <c>ArgumentOutOfRangeException</c> too: a part outside the array.</summary>
  [Test]
  public void ViewOutside_ReachesTheHandler() {
    var module = CSharp("""
      using System;
      public static class Lists {
        public static int Part(int i) { var a = new byte[4]; try { return a.AsSpan(i, 2).Length; } catch (ArgumentOutOfRangeException) { return 1; } }
      }
      """);
    Assert.That(Java(module, null, ["Lists.Part(2)", "Lists.Part(3)", "Lists.Part(-1)"]), Is.EqualTo(new[] { "2", "1", "1" }));
  }

}
