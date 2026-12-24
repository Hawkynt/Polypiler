using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// What the bodies of classes may hold: reads and writes of the module's tables and variables, and arguments
/// with branches of the constructors a <c>new</c> and a chained call name, all accepted by the verifier.
/// </summary>
[TestFixture]
public sealed class JvmClassBodiesTests {

  private static string Run(string source, string calls, JvmProfile profile) {
    var result = CSharpFrontend.Import("Bodies.cs", source);
    Assert.That(result.Diagnostics, Is.Empty);
    var module = result.Module!;
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        static String thrown(Runnable body) {
          try { body.run(); return "nothing"; } catch (Throwable t) { return t.getMessage() + (t.getCause() == null ? "" : " < " + t.getCause().getMessage()); }
        }
        public static void main(String[] args) {
          {{calls}}
        }
      }
      """);
  }

  /// <summary>A method, a constructor and a static method of a class read a table, read a variable and write one.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void ClassMembers_ReachTheTablesAndVariablesOfTheModule(string profile) {
    const string Source = """
      public sealed class Reader {
        private static readonly int[] Table = { 3, 5, 7 };
        private static int _count = 40;
        private int _start;
        public Reader(int start) { this._start = start + Table[0]; }
        public int Next(int index) { _count = _count + 1; return this._start + Table[index] + _count; }
        public static int Last() => Table[2] + _count;
      }

      public static class Bodies {
        public static int Run() { var reader = new Reader(100); return reader.Next(1) + Reader.Last(); }
      }
      """;
    // 103 + 5 + 41, then 7 + 41.
    Assert.That(Run(Source, "System.out.println(Bodies.Run());", JvmProfile.Parse(profile)), Is.EqualTo("197"));
  }

  /// <summary>Exceptions of the library with a branch in the message and in the cause, with and without a constructor that takes the cause.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void ExceptionArguments_WithBranches_AreVerified(string profile) {
    const string Source = """
      using System;
      public static class Bodies {
        public static void One(bool b) { throw new InvalidOperationException(b ? "yes" : "no"); }
        public static void Two(bool b) { throw new InvalidOperationException(b ? "yes" : "no", b ? new Exception("inner") : null); }
        public static void Late(bool b) { throw new ArithmeticException(b ? "yes" : "no", b ? new Exception("inner") : null); }
        public static void Plain() { throw new InvalidOperationException("plain"); }
        public static void None() { throw new ArithmeticException(); }
      }
      """;
    var output = Run(Source, string.Join(' ', new[] { "One(true)", "One(false)", "Two(true)", "Two(false)", "Late(true)", "Late(false)", "Plain()" }
      .Select(call => $"System.out.println(thrown(() -> Bodies.{call}));")), JvmProfile.Parse(profile));
    Assert.That(output, Is.EqualTo("yes\nno\nyes < inner\nno\nyes < inner\nno\nplain"));
  }

  /// <summary>A constructor that chains to its own class, to its base and to an exception with a branch among the arguments.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void ChainedConstructorArguments_WithBranches_AreVerified(string profile) {
    const string Source = """
      using System;
      public class Shape { public int Size; public Shape(int size, int scale) { this.Size = size * scale; } }
      public sealed class Box : Shape {
        public Box(int size, bool big) : base(big ? size + 1 : size, big ? 10 : 1) { }
        public Box(int size) : this(size, size > 5 || size < 0) { }
      }
      public sealed class Failure : Exception { public Failure(int code) : base(code > 0 ? "high" : "low") { } }
      public sealed class Wrapped : Exception { public Wrapped(int code, Exception inner) : base(code > 0 ? "high" : "low", code > 0 ? inner : null) { } }
      public static class Bodies {
        public static int Run(int size) => new Box(size).Size;
        public static void Fail(int code) { throw new Failure(code); }
        public static void Wrap(int code) { throw new Wrapped(code, new Exception("inner")); }
      }
      """;
    var output = Run(Source, """
      System.out.println(Bodies.Run(5) + " " + Bodies.Run(6) + " " + Bodies.Run(-1));
      System.out.println(thrown(() -> Bodies.Fail(1)) + " " + thrown(() -> Bodies.Fail(0)) + " " + thrown(() -> Bodies.Wrap(1)) + " " + thrown(() -> Bodies.Wrap(0)));
      """, JvmProfile.Parse(profile));
    Assert.That(output, Is.EqualTo("5 70 0\nhigh low high < inner low"));
  }

}
