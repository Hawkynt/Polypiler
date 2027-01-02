using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Python;

/// <summary>
/// When a generated Python module evaluates the parts of a statement, and what its members are called, run
/// under the pinned CPython: the place of an assignment before its value (#3571), a counter read behind its
/// loop (#3066), a counted loop that writes a storage reference (#3060), the value of a step of a static
/// field (#2896), and the one name of a member in an interface and its classes (#3681, #4273, #4403). The
/// expected values of the C# source are those .NET 10 printed for it, those of the Kotlin sources kotlinc's.
/// </summary>
[TestFixture, Layer("pyperl")]
[Category("EndToEnd")]
public sealed class PythonPlacesAndNamesTests {

  private const string Source = """
    using System;
    using System.Collections.Generic;

    public interface ISummed { int Sum(int k); int Hash { get; } }
    public class Plain { public virtual int Sum(int k) => k + 1; }
    public class Twice : Plain, ISummed { public override int Sum(int k) => k * 2; public int Hash => 4; }
    public class Cell { public int Value; public Cell Next; public int Doubled { get => Value * 2; set => Value = value; } public Cell(int value) { Value = value; } }
    public class Tally {
      private static int _made; private static long _wide;
      public int Mark;
      public static int Steps(int from) { _made = from; var a = ++_made; var b = _made--; return a * 100 + b * 10 + _made; }
      public static long Wide(long from) { _wide = from; return _wide++ * 2 + ++_wide; }
    }

    public static class Scenarios {
      private static int _state;

      private static int Next(ref int at) { at += 2; return at * 10; }
      private static int Swap(ref int[] held) { held = new int[9]; return 7; }
      private static int Other(ref Cell held) { held = new Cell(50); return 8; }
      private static int Bump() => ++_state;
      private static int Take() => _state--;
      private static Cell Made(Cell cell) { cell.Value++; return cell; }

      public static int Store(int i) { var x = new int[9]; x[i] = Next(ref i); return x[1] * 1000 + x[3]; }
      public static int Add(int i) { var x = new int[] { 1, 2, 3, 4, 5, 6, 7 }; x[i] += Next(ref i); return x[1] * 1000 + x[3]; }
      public static int StoreStepped(int i) { var x = new int[9]; x[i] = ++i * 10; return x[1] * 1000 + x[2]; }
      public static int StoreCaptured(int i) { var x = new int[9]; Func<int> step = () => { i += 2; return i * 10; }; x[i] = step(); return x[1] * 1000 + x[3]; }
      public static int StoreRebound(int i) { var x = new int[9]; var y = x; x[i] = Swap(ref x); return y[i] * 10 + x[i]; }
      private static int Moved(ref int[] held, int[] other) { held = other; return 1; }
      private static int One(int[] held) { held[2]++; return 1; }
      public static int StoreMoved() { var x = new int[9]; var y = new int[9]; var z = x; x[Moved(ref x, y)] = One(y); return z[1] * 10 + y[1]; }
      public static int Put(int i) { var map = new Dictionary<int, int>(); map[i] = Next(ref i); return map.ContainsKey(1) ? map[1] : -1; }
      public static int StoreField() { var c = new Cell(1); var d = c; c.Value = Other(ref c); return d.Value * 100 + c.Value; }
      private static int Linked(Cell cell) { cell.Next = new Cell(5); return 7; }
      public static int StoreInner() { var a = new Cell(1); a.Next = new Cell(2); var b = a.Next; a.Next.Value = Linked(a); return b.Value * 10 + a.Next.Value; }
      public static int StoreProperty() { var c = new Cell(1); Made(c).Doubled = c.Value * 10; return c.Value; }

      public static int Remainder(int n) { var o = new List<int>(); if (n > 5) { var r = n - 5; while (r > 255) { o.Add(0); r -= 255; } o.Add(r); } return o[o.Count - 1]; }
      public static int LastPut(int n) { var map = new Dictionary<int, int>(); var r = n; while (r > 3) { map[r] = 1; r -= 2; } map[0] = r; return map[0]; }
      public static int SteppedInside(int n) { var o = new List<int>(); for (var i = 0; i < n; i++) o.Add(i++); return o.Count * 100 + o[o.Count - 1]; }
      public static int BoundMoved(int n) { var passes = 0; Func<int> less = () => --n; for (var i = 0; i < n; i++) { less(); passes++; } return passes; }

      public static int Stepped(int from) { _state = from; return Bump() * 100 + Take() * 10 + _state; }
      public static int SteppedField(int from) => Tally.Steps(from) + new Tally().Mark;
      public static long SteppedWide(long from) => Tally.Wide(from);
      public static int SteppedInLambda(int from) { _state = from; Func<int> next = () => ++_state; return next() * 10 + next(); }
      public static int Wrapped() { _state = int.MaxValue; return Bump(); }

      private static void Count(ref int p, int n) { for (var i = 0; i < n; i++) p++; }
      public static int Counted(int n) { int p = 0; Count(ref p, n); return p; }

      public static int ThroughInterface(int n) { ISummed s = new Twice(); return s.Sum(n) * 10 + s.Hash; }
      public static int ThroughBase(int n) { Plain p = new Twice(); return p.Sum(n) * 10 + new Plain().Sum(n); }
    }
    """;

  private static readonly (PrototypeCall Call, string Expected)[] _calls = [
    (new("Store", [1]), "30000"),
    (new("Add", [1]), "32004"),
    (new("StoreStepped", [1]), "20000"),
    (new("StoreCaptured", [1]), "30000"),
    (new("StoreRebound", [1]), "70"),
    (new("StoreMoved", []), "10"),
    (new("Put", [1]), "30"),
    (new("StoreField", []), "850"),
    (new("StoreInner", []), "75"),
    (new("StoreProperty", []), "20"),
    (new("Remainder", [600]), "85"),
    (new("Remainder", [20]), "15"),
    (new("Remainder", [260]), "255"),
    (new("LastPut", [9]), "3"),
    (new("LastPut", [2]), "2"),
    (new("SteppedInside", [5]), "304"),
    (new("SteppedInside", [1]), "100"),
    (new("BoundMoved", [7]), "4"),
    (new("BoundMoved", [0]), "0"),
    (new("Stepped", [4]), "554"),
    (new("SteppedField", [4]), "554"),
    (new("SteppedWide", [4L]), "14"),
    (new("SteppedInLambda", [4]), "56"),
    (new("Wrapped", []), "-2147483648"),
    (new("Counted", [5]), "5"),
    (new("Counted", [0]), "0"),
    (new("ThroughInterface", [4]), "84"),
    (new("ThroughBase", [4]), "85")
  ];

  [TestCase("py3.8"), TestCase("py3.14"), RequiresToolchain("python")]
  public async Task EveryCall_GivesWhatDotNetGives(string profile) {
    var translation = PythonFixtures.Translate(Source, "Scenarios.cs", PythonProfile.Parse(profile));
    Assert.That(translation.Source, Is.Not.Null, string.Join("; ", translation.Problems));
    var outcomes = await PythonDriver.OutcomesAsync(translation.Source!, [.. _calls.Select(@case => @case.Call with { Method = translation.Names![@case.Call.Method] })]);
    Assert.That(_calls.Zip(outcomes, (@case, outcome) => $"{@case.Call} = {outcome}"), Is.EqualTo(_calls.Select(@case => $"{@case.Call} = {@case.Expected}")), translation.Source);
  }

  private static IEnumerable<TestCaseData> Members() {
    yield return new TestCaseData("""
      interface I { val m: Map<String, Int> }
      class C : I { override val m = LinkedHashMap<String, Int>() }
      fun f(k: Int): Int { val i: I = C(); return i.m.size * 10 + (i.m["a"] ?: k) }
      """, 4, "4").SetArgDisplayNames("a map");
    yield return new TestCaseData("""
      interface S { val a: Int }
      class Q(k: Int) : S { override val a: Int
        init { a = k + 1 } }
      fun f(k: Int): Int { val s: S = Q(k); return s.a }
      """, 5, "6").SetArgDisplayNames("assigned in init");
    yield return new TestCaseData("""
      interface S { val a: Int }
      object Q : S { override val a: Int
        init { a = 6 } }
      fun f(k: Int): Int { val s: S = Q; return s.a + k }
      """, 0, "6").SetArgDisplayNames("an object");
    yield return new TestCaseData("""
      interface I { val m: Int; fun size(): Int }
      class C : I {
        override val m = 5
        private val _m = 3
        val size = 9
        override fun size() = m * 10 + _m
      }
      fun f(k: Int): Int { val i: I = C(); return i.size() * 100 + C().size * 10 + i.m + k }
      """, 0, "5395").SetArgDisplayNames("fields of the names around it");
  }

  [TestCaseSource(nameof(Members)), RequiresToolchain("python")]
  public async Task AMemberOfAnInterface_IsNotHiddenByAField(string source, int argument, string expected) {
    var imported = KotlinFrontend.Import("members.kt", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    var translation = PythonFixtures.Translate(imported.Module!);
    Assert.That(translation.Source, Is.Not.Null, string.Join("; ", translation.Problems));
    Assert.That(await PythonDriver.OutcomesAsync(translation.Source!, [new PrototypeCall(translation.Names!["f"], [argument])]), Is.EqualTo(new[] { expected }), translation.Source);
  }

}
