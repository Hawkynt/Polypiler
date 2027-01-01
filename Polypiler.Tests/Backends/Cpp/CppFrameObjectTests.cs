using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The objects in the frame of a C++ function (#4749): one that only its function and the functions it is passed to use is
/// a variable, <c>Reader r(data, 4)</c>, any other one is owned by a <c>std::shared_ptr</c>, and both give the values of
/// the interpreter and of .NET under AddressSanitizer.
/// </summary>
[TestFixture]
public sealed class CppFrameObjectTests {

  /// <summary>The classes of the fixtures.</summary>
  private const string Classes = """
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    public class Counter {
      public int N; public int[] Seen = new int[3];
      public Counter(int n) { N = n; }
      public int Next() { Seen[N % 3] += N; return ++N; }
      public virtual int Twice() => N * 2;
      public static int Of(Counter c) => c.N;
    }
    public sealed class Triple : Counter { public Triple(int n) : base(n + 1) { } public override int Twice() => N * 3; public int Both() => Twice() + base.Twice(); }
    public sealed class Plain { public int A = 4; public string Name = "ab"; }
    public sealed class Bag { public int[] Held; public Bag(int[] held) { Held = held; } public Bag(List<int> held, int more) { Held = held.ToArray(); Held[0] += more; } }
    public sealed class Text { public string Held; public Text(string held) { Held = held; } }
    public sealed class Filled { public int N; public Filled(int[] a) { a[0] += 5; N = a[0] * 10 + a[1]; } }
    public class Chain { public int N; public Chain(int n) { N = n; } public Chain Step() { ++N; return this; } public int Value() => N; }
    public sealed class Link : Chain { public Link(int n) : base(n) { } public int Own() => N; }
    public sealed class Owner { public int N; private static int Read(Owner o) => o.N + 1; public Owner(int n) { N = n; } public int Ask() => Read(this) * 10; }
    public sealed class Box { public Counter Kept; public Box(Counter c) { Kept = c; } }
    public sealed class Node { public int N; public Node Next; public Node(int n) { N = n; } }
    public sealed class Held : IDisposable { public int N; public Held(int n) { N = n; } public void Dispose() { ++N; } }
    public class Root { public int N; public Root(int n) { N = n; } }
    public sealed class Giver : Root { public Giver(int n, List<Root> all) : base(n) { all.Add(this); } }
    public sealed class Leaf : Root { public Leaf(int n) : base(n * 2) { } }
    public sealed class Lazy { public int N; public Lazy(int n) { N = n; } public Func<int> Later() => () => ++N; }

    """;

  /// <summary>Test design 1, 2 and 7: every object of these functions is one of the frame.</summary>
  private const string InFrame = Classes + """
    public static class Frames {
      public static int Members(int n) { var c = new Counter(n); c.N += 2; c.Seen[1]--; var a = c.Next(); return a * 100 + c.N * 10 + c.Seen[1]; }
      public static int Nothing(int n) { var p = new Plain(); p.A += n; return p.A * 10 + p.Name.Length; }
      public static int Derived(int n) { var t = new Triple(n); t.Next(); return t.Both() * 10 + t.Twice(); }
      public static int EveryPass(int n) { var sum = 0; for (var i = 0; i < 4; ++i) { var c = new Counter(i + n); c.Next(); sum = sum * 3 + c.Seen[(i + n) % 3]; } return sum; }
      public static int Branches(int n) { if (n > 1) { var c = new Counter(n); return c.Next(); } else { var c = new Counter(7); return c.Next(); } }
      private static int Pair(Counter c, int k) => c.Next() * k + c.Next();
      private static int Through(Counter c) { c.N++; return Pair(c, 10); }
      public static int Passed(int n) { var c = new Counter(n); return Through(c) * 10 + Pair(c, 3); }
      private static int Two(Counter a, Counter b) { a.N += b.Next(); return a.N * 10 + b.N; }
      public static int BothPassed(int n) { var a = new Counter(n); var b = new Counter(5); return Two(a, b) + Two(b, a); }
      public static int Same(int n) { var a = new Counter(n); return Two(a, a); }
      public static int Itself(int n) { var o = new Owner(n); return o.Ask(); }
      public static int OfArray(int n) { var b = new Bag(new[] { n, 2 }); return b.Held[0] * 10 + b.Held[1]; }
      public static int OfList(int n) { var l = new List<int> { n, 3 }; var b = new Bag(l, 4); return b.Held[0] * 10 + b.Held[1]; }
      public static int OfText(int n) { var t = new Text("abc" + n.ToString()); return t.Held.Length; }
      public static int OfStatements(int n) { var f = new Filled(new[] { n, 2 }); return f.N; }
      public static int Throws(int n) { var c = new Counter(0); try { c.Seen[n + 1] = 4; return c.Next(); } catch (IndexOutOfRangeException) { return -c.Next(); } }
      public static int Closure(int n) { var l = new Lazy(n); var f = l.Later(); f(); return f() * 10 + l.N; }
    }
    """;

  private const string InFrameOfDotNet = """
    Members: 329 439 553 659
    Nothing: 42 52 62 72
    Derived: 106 159 212 265
    EveryPass: 18 58 98 138
    Branches: 8 8 3 4
    Passed: 247 361 475 589
    BothPassed: 203 224 245 266
    Same: 11 33 55 77
    Itself: 10 20 30 40
    OfArray: 2 12 22 32
    OfList: 43 53 63 73
    OfText: 4 4 4 4
    OfStatements: 52 62 72 82
    Throws: 1 1 -1 -1
    Closure: 22 33 44 55
    """;

  /// <summary>Test design 3, 4 and 6: every object of these functions is owned by a pointer.</summary>
  private const string OnHeap = Classes + """
    public static class Heaps {
      private static Counter Made(int n) { var c = new Counter(n); c.Next(); return c; }
      public static int Returned(int n) => Made(n).Next();
      public static int Stored(int n) { var c = new Counter(n); var b = new Box(c); b.Kept.Next(); return c.N; }
      public static int StoredLater(int n) { var c = new Counter(n); var b = new Box(new Counter(1)); b.Kept = c; b.Kept.Next(); return c.N; }
      public static int Copied(int n) { var c = new Counter(n); var d = c; d.Next(); return c.N; }
      public static int Assigned(int n) { var c = new Counter(n); if (n > 1) c = new Counter(9); return c.Next(); }
      public static int Compared(int n) { var c = new Counter(n); var d = new Counter(n); return c == d ? 1 : c.Next(); }
      public static int Above(int n) { Counter c = new Triple(n); return c.Twice(); }
      public static int Captured(int n) { var c = new Counter(n); Func<int> f = () => c.Next(); f(); return f() * 10 + c.N; }
      public static int Bound(int n) { var c = new Counter(n); Func<int> f = c.Next; f(); return f() * 10 + c.N; }
      public static int Listed(int n) { var c = new Counter(n); var l = new List<Counter> { c, c }; l[1].Next(); return c.N; }
      public static int PassedToAll(int n) { var c = new Counter(n); return Counter.Of(c); }
      public static int HandedOn(int n) { var c = new Chain(n); return c.Step().Step().Value(); }
      public static int HandedOnAbove(int n) { var c = new Link(n); c.Step(); return c.Own(); }
      private static Box _box = new Box(new Counter(1));
      private static void Keep(Counter c) { _box.Kept = c; }
      public static int Kept(int n) { var c = new Counter(n); Keep(c); _box.Kept.Next(); return c.N; }
      private static int Maybe(Counter c, int n) => c == null ? n : c.Next();
      public static int OrNull(int n) { var c = new Counter(n); return Maybe(c, 1) + Maybe(null, 2); }
      private static int Reads(Counter c) => c.Next();
      public static int OneOfArray(int n) { var c = new Counter(n); var l = new[] { new Counter(3) }; return Reads(c) * 10 + Reads(l[0]); }
      public static int Again(int n) { var c = new Counter(n); return n > 0 ? Again(n - 1) + c.Next() : c.Next(); }
      public static int There(int n) { var c = new Counter(n); return n > 0 ? Back(n) + c.Next() : c.Next(); }
      private static int Back(int n) => There(n - 1);
      private static IEnumerable<int> Steps(int n) { var c = new Counter(n); yield return c.Next(); yield return c.Next(); }
      private static IEnumerable<int> Given(Counter c) { yield return c.Next(); yield return c.Next(); }
      public static int GivenToSteps(int n) { var c = new Counter(n); var sum = 0; foreach (var x in Given(c)) sum = sum * 10 + x; return sum; }
      public static int OfTheName(int n) { var sum = 0; if (n > 1) { var c = new Counter(n); sum = c.Next(); } Func<Counter, int> f = c => c.Next(); return sum * 10 + f(new Counter(n)); }
      public static int OfTheNameInALoop(int n) { var sum = 0; if (n > 1) { var c = new Counter(n); sum = c.Next(); } var l = new List<Counter> { new Counter(n), new Counter(3) }; foreach (var c in l) sum += c.Next(); return sum; }
      public static int Used(int n) { var sum = 0; if (n > 1) { var h = new Held(n); h.Dispose(); sum = h.N; } using (var h = new Held(n)) { sum += h.N; } return sum; }
      public static int AssignedInside(int n) { var c = new Counter(n); return (c = Made(n + 4)).Next() * 10 + c.N; }
      public static int InTwoSteps(int n) { var l = new Leaf(n); return l.N; }
      public static int Iterated(int n) { var sum = 0; foreach (var x in Steps(n)) sum = sum * 10 + x; return sum; }
    }
    """;

  private const string OnHeapOfDotNet = """
    Returned: 2 3 4 5
    Stored: 1 2 3 4
    StoredLater: 1 2 3 4
    Copied: 1 2 3 4
    Assigned: 1 2 10 10
    Compared: 1 2 3 4
    Above: 3 6 9 12
    Captured: 22 33 44 55
    Bound: 22 33 44 55
    Listed: 1 2 3 4
    PassedToAll: 0 1 2 3
    HandedOn: 2 3 4 5
    HandedOnAbove: 1 2 3 4
    Kept: 1 2 3 4
    OrNull: 3 4 5 6
    OneOfArray: 14 24 34 44
    Again: 1 3 6 10
    There: 1 3 6 10
    GivenToSteps: 12 23 34 45
    OfTheName: 1 2 33 44
    OfTheNameInALoop: 5 6 10 12
    Used: 0 1 5 7
    AssignedInside: 66 77 88 99
    InTwoSteps: 0 2 4 6
    Iterated: 12 23 34 45
    """;

  [Test, Category("Slow")]
  public void AnObjectThatNeverLeavesItsFunction_HasTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(InFrame, "frames", InFrameOfDotNet, [0, 1, 2, 3], standard);

  [Test, Category("Slow")]
  public void AnObjectAPointerOwns_HasTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(OnHeap, "heaps", OnHeapOfDotNet, [0, 1, 2, 3], standard);

  [Test]
  public void AnObjectThatNeverLeavesItsFunction_IsAVariable() {
    var source = Source(InFrame);
    Assert.Multiple(() => {
      Assert.That(source, Does.Not.Match(@"make_shared<(?!std::|Root|Giver|Leaf)|\b[a-dlopt]->"));
      Assert.That(source, Does.Contain("  Counter c(n);\n").And.Contain("  Plain p;\n").And.Contain("  Triple t(n);\n"));
      Assert.That(source, Does.Contain("  c.n").And.Contain("c.next()"));
      Assert.That(source, Does.Contain("static std::int32_t two(Counter& a, Counter& b)").And.Contain("two(a, a)"));
      Assert.That(source, Does.Contain("pair(c, 10)").And.Contain("through(c)").And.Contain("read(*this)"));
    });
  }

  /// <summary>C++ reads <c>T x(U(y))</c> as the declaration of a function.</summary>
  [TestCase("new Bag(new[] { n, 2 })", "auto x = Bag(std::")]
  [TestCase("new Filled(new[] { n, 2 })", "auto x = [&]() { auto ply_arg")]
  [TestCase("new Text(\"abc\" + n.ToString())", "Text x(")]
  [TestCase("new Counter(n)", "Counter x(n);")]
  [TestCase("new Counter(-n)", "Counter x(")]
  [TestCase("new Counter(3)", "Counter x(3);")]
  [TestCase("new Plain()", "Plain x;")]
  public void ADeclaration_IsNoFunction(string made, string expected)
    => Assert.That(Source(Classes + $"public static class One {{ public static int F(int n) {{ var x = {made}; return n; }} }}"), Does.Contain("  " + expected));

  [Test]
  public void AnObjectSomethingElseSees_IsOwnedByAPointer() {
    var source = Source(OnHeap);
    Assert.That(source, Does.Not.Match(@"(?m)^ +(?:Counter|Triple|Chain|Link) \w+[(;]").And.Not.Match(@"auto \w+ = (?:Counter|Triple|Chain|Link)\("));
    Assert.That(source, Does.Not.Match(@"\b(?:Counter|Chain|Link|Box)& \w+[,)]"));
  }

  /// <summary>The object and the value of a store may be one expression of the IR.</summary>
  [Test]
  public void AnObjectStoredInItself_IsOwnedByAPointer() {
    var module = Legalize(ImportCSharp(Classes + "public static class One { public static int F(int n) { var c = new Node(n); c.Next = c; return c.Next.N; } }"), CppProfile.Cpp20);
    var shared = module with { Functions = [.. module.Functions.Select(function => function with { Body = new([.. function.Body.Statements.Select(statement => statement is IrFieldStore { Target: IrLocalRef target, Value: IrLocalRef value } store && target == value ? store with { Value = target } : statement)]) })] };
    Assert.That(shared.Functions.SelectMany(function => function.Body.Statements).OfType<IrFieldStore>().Count(store => ReferenceEquals(store.Target, store.Value)), Is.EqualTo(1));
    Assert.That(Written(shared), Does.Contain("std::make_shared<Node>(n)"));
  }

  /// <summary>Closures, and the steps of these functions, run when their frame is another one; a parameter of a closure may have the name of the object.</summary>
  [TestCase("public static async Task<int> F(int n) { var c = new Counter(n); await Task.CompletedTask; return c.Next(); }")]
  [TestCase("public static IEnumerable<int> F(int n) { var c = new Counter(n); yield return c.Next(); yield return c.Next(); }")]
  [TestCase("static async Task<int> Later(Counter c) { await Task.CompletedTask; return c.Next(); } public static async Task<int> F(int n) { var c = new Counter(n); return await Later(c); }")]
  [TestCase("public static Func<int> F(int n) { var c = new Counter(n); return () => c.Next(); }")]
  [TestCase("public static Func<Counter, int> F(int n) { if (n > 1) { var c = new Counter(n); c.Next(); } return c => c.N; }")]
  [TestCase("public static Func<int, int> F(int n) => x => { var c = new Counter(x); return c.Next(); };")]
  public void AnObjectOfAClosureOrASequence_IsOwnedByAPointer(string function)
    => Assert.That(Source(Classes + $"public static class One {{ {function} }}"), Does.Contain("std::make_shared<Counter>("));

  /// <summary>The objects of a function take one page: 24 bytes each, and 40 for a field.</summary>
  [TestCase(101, 0, true, false)]
  [TestCase(102, 0, false, false)]
  [TestCase(50, 50, true, true)]
  [TestCase(51, 51, true, false)]
  public void TheObjectsOfAFunction_TakeAtMostOnePage(int first, int second, bool isFirstInFrame, bool isSecondInFrame) {
    static string Of(string name, int fields) => $"public sealed class {name} {{ {string.Concat(Enumerable.Range(0, fields).Select(field => $"public int F{field}; "))} }} ";
    var source = Source(Of("First", first) + Of("Second", second) + "public static class Pages { public static int F(int n) { var a = new First(); a.F0 = n; " + (second > 0 ? "var b = new Second(); b.F0 = n; " : "") + "return a.F0; } }");
    Assert.Multiple(() => {
      Assert.That(source.Contains("  First a;", StringComparison.Ordinal), Is.EqualTo(isFirstInFrame), source);
      Assert.That(source.Contains("  Second b;", StringComparison.Ordinal), Is.EqualTo(isSecondInFrame), source);
    });
  }

  /// <summary>A sequence may run on when the function that asked for it has let the object go: its parameter owns it.</summary>
  [TestCase("private static IEnumerable<int> Later(Asks a) { yield return a.N; yield return a.N + 1; } public int Ask() { var sum = 0; foreach (var x in Later(this)) sum += x; return sum; }", "later(this->shared_from_this())")]
  [TestCase("private static int Now(Asks a) => a.N; public int Ask() => Now(this);", "now(*this)")]
  public void AParameterOfASequence_OwnsItsObject(string members, string expected)
    => Assert.That(Source($"using System.Collections.Generic; public sealed class Asks {{ public int N; {members} }}"), Does.Contain(expected));

  /// <summary>Four objects with 100 fields take 4096 bytes.</summary>
  [TestCase(25, true)]
  [TestCase(26, false)]
  public void TheLastObjectOfAPage_IsInTheFrame(int fields, bool isInFrame) {
    static string Of(string name, int fields) => $"public sealed class {name} {{ {string.Concat(Enumerable.Range(0, fields).Select(field => $"public int F{field}; "))} }} ";
    var source = Source(Of("Some", 25) + Of("Last", fields) + "public static class Pages { public static int F(int n) { var a = new Some(); var b = new Some(); var c = new Some(); var d = new Last(); a.F0 = n; b.F0 = n; c.F0 = n; d.F0 = n; return a.F0 + d.F0; } }");
    Assert.That(source, Does.Contain("  Some c;\n"));
    Assert.That(source.Contains("  Last d;\n", StringComparison.Ordinal), Is.EqualTo(isInFrame), source);
  }

  private static string Source(string text) => Written(Legalize(ImportCSharp(text), CppProfile.Cpp20));

  private static string Written(IrModule module) => CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

}
