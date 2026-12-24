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

}
