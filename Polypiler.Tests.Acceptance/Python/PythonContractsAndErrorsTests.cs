using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Python;

/// <summary>
/// Which method a call through an interface reaches and which clause takes an exception in a generated Python
/// module, run under the pinned CPython: overloads of an interface (#4928), the two exception classes that were
/// Python's <c>Exception</c> (#4053), and a property of an interface in a data class (#4886). The
/// expected values of the C# source are those .NET 10 printed for it, those of the first two Kotlin sources
/// kotlinc's (#4053); those of the others follow from the Kotlin specification.
/// </summary>
[TestFixture, Layer("pyperl")]
[Category("EndToEnd")]
public sealed class PythonContractsAndErrorsTests {

  private const string Source = """
    using System;
    using System.Collections.Generic;

    public interface IGet { int Get(); int Get(int x); int Get(string s); }
    public class Gets : IGet { public int Get() => 1; public int Get(int x) => x * 2; public int Get(string s) => s.Length * 3; }

    public interface ISized { int Measure(int x); }
    public class OwnFirst : ISized { public int Measure() => 5; public int Measure(int x) => x + Measure(); public int Measure(int x, int y) => Measure(x) * y; }

    public interface ILeft { int Turn(int x); }
    public interface IRight { int Turn(long x, int y); }
    public class Both : ILeft, IRight { public int Turn(int x) => x + 1; public int Turn(long x, int y) => (int)x * y; }

    public interface IBasic { int Step(); }
    public interface IWide : IBasic { int Step(int by); }
    public class Walker : IWide { public int Step() => 1; public virtual int Step(int by) => by * 10; }
    public class Runner : Walker { public override int Step(int by) => by * 20 + base.Step(by); }

    public class Older { public virtual int Mix() => 3; public virtual int Mix(int x) => x + 3; public int Mix(int x, int y) => x * y; }
    public interface IMix { int Mix(int x); }
    public class Newer : Older, IMix { public override int Mix(int x) => x + 4; }
    public class Lender : Older, IMix { }

    public interface ICased { int Size { get; } int size(); }
    public class Cased : ICased { public int Size => 4; public int size() => 6; }
    public class CasedAuto : ICased { public int Size { get; } = 8; public int size() => 5; }

    public static class Scenarios {
      public static int Overloads(int n) { IGet g = new Gets(); return g.Get() * 1000 + g.Get(n) * 100 + g.Get("ab"); }
      public static int OwnOverloads(int n) { ISized s = new OwnFirst(); var own = new OwnFirst(); return s.Measure(n) * 100 + own.Measure() * 10 + own.Measure(n, 2); }
      public static int TwoInterfaces(int n) { var both = new Both(); ILeft l = both; IRight r = both; return l.Turn(n) * 100 + r.Turn(n, 3); }
      public static int Extended(int n) { IWide w = new Runner(); IBasic b = w; return w.Step(n) * 10 + b.Step(); }
      public static int Overriding(int n) { IMix m = new Newer(); Older o = new Newer(); return m.Mix(n) * 1000 + o.Mix() * 100 + o.Mix(n) * 10 + o.Mix(n, 2); }
      public static int Lent(int n) { IMix m = new Lender(); Older o = new Lender(); return m.Mix(n) * 1000 + o.Mix() * 100 + o.Mix(n) * 10 + o.Mix(n, 2); }
      public static int Cases() { ICased c = new Cased(); ICased d = new CasedAuto(); return c.Size * 1000 + c.size() * 100 + d.Size * 10 + d.size(); }

      private static void Fail(int kind) {
        switch (kind) {
          case 0: throw new NotSupportedException("n");
          case 1: throw new InvalidOperationException("i");
          case 2: throw new ArgumentException("a");
          case 3: throw new Exception("e");
          case 4: throw new IndexOutOfRangeException("x");
        }
      }
      public static int CaughtAsNotSupported(int kind) { try { try { Fail(kind); } catch (NotSupportedException) { return 1; } } catch (Exception) { return 2; } return 3; }
      public static int CaughtAsInvalid(int kind) { try { try { Fail(kind); } catch (InvalidOperationException) { return 1; } catch (NotSupportedException e) { return 4 + e.Message.Length; } } catch (Exception) { return 2; } return 3; }
      public static string NotSupportedText() { try { throw new NotSupportedException(); } catch (Exception e) { return e.Message; } }
      public static int Uncaught() => throw new NotSupportedException("no");
      public static bool IsTest(int kind) { try { Fail(kind); } catch (Exception e) { return e is NotSupportedException; } return false; }
    }
    """;

  private static readonly (PrototypeCall Call, string Expected)[] _calls = [
    (new("Overloads", [4]), "1806"),
    (new("OwnOverloads", [4]), "968"),
    (new("TwoInterfaces", [4]), "512"),
    (new("Extended", [4]), "1201"),
    (new("Overriding", [4]), "8388"),
    (new("Lent", [4]), "7378"),
    (new("Cases", []), "4685"),
    (new("CaughtAsNotSupported", [0]), "1"),
    (new("CaughtAsNotSupported", [1]), "2"),
    (new("CaughtAsNotSupported", [2]), "2"),
    (new("CaughtAsNotSupported", [3]), "2"),
    (new("CaughtAsNotSupported", [4]), "2"),
    (new("CaughtAsNotSupported", [5]), "3"),
    (new("CaughtAsInvalid", [0]), "5"),
    (new("CaughtAsInvalid", [1]), "1"),
    (new("CaughtAsInvalid", [2]), "2"),
    (new("CaughtAsInvalid", [3]), "2"),
    (new("CaughtAsInvalid", [5]), "3"),
    (new("IsTest", [0]), "true"),
    (new("IsTest", [3]), "false"),
    (new("NotSupportedText", []), "Specified method is not supported."),
    (new("Uncaught", []), "trap: unsupported operation")
  ];

  [TestCase("py3.8"), TestCase("py3.14"), RequiresToolchain("python")]
  public async Task EveryCall_GivesWhatDotNetGives(string profile) {
    var translation = PythonFixtures.Translate(Source, "Scenarios.cs", PythonProfile.Parse(profile));
    Assert.That(translation.Source, Is.Not.Null, string.Join("; ", translation.Problems));
    var outcomes = await PythonDriver.OutcomesAsync(translation.Source!, [.. _calls.Select(@case => @case.Call with { Method = translation.Names![@case.Call.Method] })]);
    Assert.That(_calls.Zip(outcomes, (@case, outcome) => $"{@case.Call} = {outcome}"), Is.EqualTo(_calls.Select(@case => $"{@case.Call} = {@case.Expected}")), translation.Source);
  }

  private static IEnumerable<TestCaseData> Modules() {
    yield return new TestCaseData("""
      fun h(a: Int): Long { if (a > 1) throw RuntimeException("m$a")
        return 5L }
      fun f(a: Int): String = try { "${h(a)}" } catch (e: RuntimeException) { "in ${e.message}" }
      """, 2, "in m2").SetArgDisplayNames("RuntimeException");
    yield return new TestCaseData("""
      fun g(): String = try { throw IllegalStateException("m") } catch (e: UnsupportedOperationException) { "in" }
      fun f(a: Int): String = try { g() } catch (e: Exception) { "out" }
      """, 0, "out").SetArgDisplayNames("past UnsupportedOperationException");
    yield return new TestCaseData("""
      import java.io.IOException
      fun g(a: Int): String { if (a == 0) throw IOException("io")
        if (a == 1) throw UnsupportedOperationException("un")
        throw ArithmeticException("ar") }
      fun r(a: Int): String = try { g(a) } catch (e: RuntimeException) { "run ${e.message}" }
      fun f(a: Int): String = try { r(0) } catch (e: IOException) { "${e.message} ${r(1)} ${r(2)}" }
      """, 0, "io run un run ar").SetArgDisplayNames("IOException past RuntimeException");
    yield return new TestCaseData("""
      import java.io.IOException
      class Broken(message: String) : IOException(message)
      class NotSupportedError(val n: Int)
      fun g(a: Int): Int { if (a == 0) throw Broken("b")
        throw UnsupportedOperationException("u") }
      fun f(a: Int): String { val own = NotSupportedError(3)
        val first = try { g(0) } catch (e: IOException) { 1 }
        val second = try { g(1) } catch (e: UnsupportedOperationException) { 2 }
        return "$first $second ${own.n}" }
      """, 0, "1 2 3").SetArgDisplayNames("classes of the module");
    yield return new TestCaseData("""
      interface Na { val n: Int }
      data class PV(override val n: Int, val b: Int) : Na
      fun f(a: Int): String { val x = PV(a, 2)
        val y: Na = x
        return "${y.n} $x ${x == PV(a, 2)} ${x == PV(a, 3)}" }
      """, 1, "1 PV(n=1, b=2) true false").SetArgDisplayNames("a data class with a property of an interface");
    yield return new TestCaseData("""
      interface Sized { val size: Int; fun size(): Int; fun size(by: Int): Int }
      class Held(override val size: Int) : Sized { override fun size() = size + 1
        override fun size(by: Int) = size * by }
      fun f(a: Int): String { val x: Sized = Held(a); return "${x.size} ${x.size()} ${x.size(10)}" }
      """, 4, "4 5 40").SetArgDisplayNames("a property and methods of one name");
    yield return new TestCaseData("""
      interface Root { fun f(x: Int): Int }
      interface Sub : Root { fun f(): Int
        override fun f(x: Int): Int }
      class C : Sub { override fun f() = 7
        override fun f(x: Int) = x * 2 }
      fun f(a: Int): String { val x: Sub = C()
        val y: Root = x
        return "${x.f()} ${x.f(a)} ${y.f(a)}" }
      """, 4, "7 8 8").SetArgDisplayNames("a method an interface declares again");
  }

  [TestCaseSource(nameof(Modules)), RequiresToolchain("python")]
  public async Task AKotlinModule_GivesWhatKotlincGives(string source, int argument, string expected) {
    var imported = KotlinFrontend.Import("modules.kt", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    var translation = PythonFixtures.Translate(imported.Module!);
    Assert.That(translation.Source, Is.Not.Null, string.Join("; ", translation.Problems));
    Assert.That(await PythonDriver.OutcomesAsync(translation.Source!, [new PrototypeCall(translation.Names!["f"], [argument])]), Is.EqualTo(new[] { expected }), translation.Source);
  }

}
