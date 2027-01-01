using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Library;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>Array.Sort</c> and <c>List&lt;T&gt;.Sort</c> (#3937), held against the sorts of .NET.</summary>
[TestFixture]
public sealed class CSharpSortTests {

  private static readonly int[] _lengths = [0, 1, 2, 3, 4, 15, 16, 17, 18, 40];

  private const string Usings = "using System; using System.Collections.Generic; ";

  /// <summary>Fills an array <c>a</c> with <c>n</c> values in no order, many of them alike in their low digits.</summary>
  private const string Filled = "var a = new int[n]; for (var i = 0; i < n; ++i) a[i] = (i * 7919 + 13) % 101 - 50; ";

  /// <summary>Returns a number the order of <c>a</c> decides.</summary>
  private const string Hashed = " var h = 17L; for (var i = 0; i < n; ++i) h = h * 31 + a[i]; return h;";

  private static IrModule AgreesWithDotNet(string members) {
    var source = $"{Usings}public static class Snippet {{ {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in _lengths) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back\n{text}");
      }
    });
    return module;
  }

  /// <summary>Test design 1 and 2: each form, over the lengths where the sort changes its way.</summary>
  [TestCase("Array.Sort(a);")]
  [TestCase("Array\n. Sort(a);")]
  [TestCase("Array.Sort(a, n / 4, n / 2);")]
  [TestCase("Array.Sort(a, 0, n);")]
  [TestCase("Array.Sort(a, n, 0);")]
  [TestCase("Array.Sort(a, (x, y) => (x % 7).CompareTo(y % 7));")]
  [TestCase("Array.Sort(a, static (x, y) => y - x);")]
  [TestCase("Array.Sort(a, (int x, int y) => { if (x % 5 != y % 5) return (x % 5).CompareTo(y % 5); return 0; });")]
  [TestCase("Array.Sort(a, Comparer<int>.Create((x, y) => (x % 3).CompareTo(y % 3)));")]
  [TestCase("Array.Sort(a, n / 4, n / 2, Comparer<int>.Create((x, y) => (x % 3).CompareTo(y % 3)));")]
  [TestCase("var l = new List<int>(a); l.Sort(); for (var i = 0; i < n; ++i) a[i] = l[i];")]
  [TestCase("var l = new List<int>(a); l.Sort((x, y) => (x % 7).CompareTo(y % 7)); for (var i = 0; i < n; ++i) a[i] = l[i];")]
  [TestCase("var l = new List<int>(a); l.Sort(Comparer<int>.Create((x, y) => (x % 7).CompareTo(y % 7))); for (var i = 0; i < n; ++i) a[i] = l[i];")]
  [TestCase("Array.Sort(a, By);")]
  [TestCase("var s = new int[101]; for (var i = 0; i < 101; ++i) s[i] = i % 4; Array.Sort(a, (x, y) => s[x + 50].CompareTo(s[y + 50]));")]
  public void Sort_HasTheOrderOfDotNet(string sort)
    => AgreesWithDotNet($"private static int By(int x, int y) => (x & 3).CompareTo(y & 3); public static long F(int n) {{ {Filled}{sort}{Hashed} }}");

  /// <summary>Test design 3: the integer types.</summary>
  [TestCase("sbyte")]
  [TestCase("byte")]
  [TestCase("short")]
  [TestCase("ushort")]
  [TestCase("uint")]
  [TestCase("long")]
  [TestCase("ulong")]
  public void Sort_OfEveryInteger(string type)
    => AgreesWithDotNet($"public static long F(int n) {{ var a = new {type}[n]; for (var i = 0; i < n; ++i) a[i] = unchecked(({type})((i * 7919 + 13) * -65537L * 65537L)); Array.Sort(a); var h = 17L; for (var i = 0; i < n; ++i) h = unchecked(h * 31 + (long)a[i]); return h; }}");

  /// <summary>Test design 3: elements that are no integers, and arrays in other places than a variable.</summary>
  [TestCase("public static long F(int n) { var a = new (int Weight, byte Symbol)[n]; for (var i = 0; i < n; ++i) a[i] = (i * 5 % 7, (byte)i); Array.Sort(a, (x, y) => y.Weight.CompareTo(x.Weight)); var h = 17L; foreach (var (w, s) in a) h = h * 31 + w * 256 + s; return h; }")]
  [TestCase("public static long F(int n) { var a = new List<(int Weight, byte Symbol)>(); for (var i = 0; i < n; ++i) a.Add((i * 5 % 7, (byte)i)); a.Sort(static (x, y) => x.Weight != y.Weight ? x.Weight.CompareTo(y.Weight) : y.Symbol.CompareTo(x.Symbol)); var h = 17L; foreach (var e in a) h = h * 31 + e.Weight * 256 + e.Symbol; return h; }")]
  [TestCase("private struct P { public int X; public double Y; } public static double F(int n) { var a = new P[n]; for (var i = 0; i < n; ++i) a[i] = new P { X = i, Y = i * 5 % 7 * 0.5 }; Array.Sort(a, (x, y) => x.Y.CompareTo(y.Y)); var h = 1.0; for (var i = 0; i < n; ++i) h = h * 0.75 + a[i].X; return h; }")]
  [TestCase("public static double F(int n) { var a = new double[n]; for (var i = 0; i < n; ++i) a[i] = i * 5 % 7 * 0.25; Array.Sort(a, (x, y) => y.CompareTo(x)); var h = 1.0; for (var i = 0; i < n; ++i) h = h * 0.75 + a[i]; return h; }")]
  [TestCase("private static readonly int[] T = [5, 3, 9, 1]; public static int F(int n) { Array.Sort(T); return T[0] * 1000 + T[1] * 100 + T[2] * 10 + T[3] + n; }")]
  [TestCase("private sealed class C { private readonly int[] _a = [4, 2, 8]; public int Go() { Array.Sort(_a); return _a[0] * 100 + _a[1] * 10 + _a[2]; } } public static int F(int n) => new C().Go() + n;")]
  [TestCase("public static int F(int n) { int[][] a = [[3, 1], [1, 2], [2, n]]; Array.Sort(a, (x, y) => x[0].CompareTo(y[0])); return a[0][1] * 100 + a[1][1] * 10 + a[2][1]; }")]
  [TestCase("private static void Put<T>(T[] a, Comparison<T> by) => Array.Sort(a, by); public static int F(int n) { int[] a = [3, n, 2]; Put(a, (x, y) => x.CompareTo(y)); return a[0] * 100 + a[1] * 10 + a[2]; }")]
  [TestCase("public static int F(int n) { List<int> a = [3, 1], b = [2, 0]; (n > 1 ? a : b).Sort(); return a[0] * 10 + b[0]; }")]
  public void Sort_OfOtherElementsAndPlaces(string members) => AgreesWithDotNet(members);

  /// <summary>Test design 3: a sort without its class in front, by <c>using static</c>.</summary>
  [Test]
  public void Sort_WithoutItsClass() {
    const string source = "using static System.Array; public static class Snippet { public static int F(int n) { int[] a = [3, n, 2]; Sort(a); return a[0] * 100 + a[1] * 10 + a[2]; } }";
    var (module, built) = (PrototypeFixture.Import("Snippet.cs", source), GeneratedCSharp.CompileSource(source));
    foreach (var n in new[] { 1, 5 })
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [n])), Is.EqualTo(built.Outcome(new("F", [n]))), $"F({n})");
  }

  /// <summary>Test design 4: a part outside the array throws what .NET throws, with its message.</summary>
  [TestCase("Array.Sort(a, n, 2);")]
  [TestCase("Array.Sort(a, 1, n);")]
  [TestCase("Array.Sort(a, n, 2, Comparer<int>.Create((x, y) => x.CompareTo(y)));")]
  [TestCase("Array.Sort(a, 1, n, Comparer<int>.Create((x, y) => x.CompareTo(y)));")]
  public void Sort_OfAPartOutside(string sort) {
    var source = $"{Usings}public static class Snippet {{ public static string F(int n) {{ int[] a = [3, 2, 1]; try {{ {sort} return \"\" + (a[0] * 100 + a[1] * 10 + a[2]); }} catch (ArgumentException e) {{ return e.Message; }} }} }}";
    var (module, built) = (PrototypeFixture.Import("Snippet.cs", source), GeneratedCSharp.CompileSource(source));
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      foreach (var n in new[] { -1, 0, 1, 2, 3, 4 })
        Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [n])), Is.EqualTo(built.Outcome(new("F", [n]))), $"F({n})");
    });
  }

  /// <summary>Test design 4: what a comparison throws leaves the sort as it is, which the caveat states; .NET wraps it.</summary>
  [Test]
  public void Sort_WithATrapInTheComparison() {
    const string source = $"{Usings}public static class Snippet {{ public static int G(int n) {{ int[] w = [1, 2]; return w[n]; }} public static int F(int n) {{ int[] a = [0, 1, n], w = [5, 4]; Array.Sort(a, (x, y) => w[x].CompareTo(w[y])); return a[0]; }} }}";
    var (module, built) = (PrototypeFixture.Import("Snippet.cs", source), GeneratedCSharp.CompileSource(source));
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [1])), Is.EqualTo(built.Outcome(new("F", [1]))));
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [2])), Is.EqualTo(built.Outcome(new("G", [2]))));
      Assert.That(module.Caveats, Is.EqualTo(new[] { CSharpFrontend.Sort }));
    });
  }

  /// <summary>A module that sorts keeps its name, holds no sort it does not use, and has no caveat without a comparison.</summary>
  [TestCase("public static class S { public static void F(int[] a) => Array.Sort(a); }", "S", "Sorting_Array Sorting_IntegerHeap Sorting_IntegerSink Sorting_Integers")]
  [TestCase("public sealed class C { public void F(int[] a) => Array.Sort(a); }", "CModule", "Sorting_Array Sorting_IntegerHeap Sorting_IntegerSink Sorting_Integers")]
  [TestCase("internal sealed class C { public void F(int[] a) => Array.Sort(a); }", "CModule", "Sorting_Array Sorting_IntegerHeap Sorting_IntegerSink Sorting_Integers")]
  [TestCase("internal static class S { public static void F(int[] a) => Array.Sort(a); }", "S", "Sorting_Array Sorting_IntegerHeap Sorting_IntegerSink Sorting_Integers")]
  [TestCase("public static class S { public static int Sort(int n) => n; public static int F(int n) => S.Sort(n); }", "S", "")]
  public void Module_HoldsWhatItUses(string source, string name, string sorts) {
    var module = PrototypeFixture.Import("Snippet.cs", Usings + source);
    Assert.Multiple(() => {
      Assert.That(module.Name, Is.EqualTo(name));
      Assert.That(string.Join(' ', module.Functions.Select(function => function.Name.Split('<')[0]).Where(function => function.StartsWith("Sorting", StringComparison.Ordinal)).Order(StringComparer.Ordinal)), Is.EqualTo(sorts));
      Assert.That(module.Caveats, Is.Empty);
    });
  }

  /// <summary>Test design 5: what stays refused.</summary>
  [TestCase("var a = new double[n]; Array.Sort(a);", "Array.Sort of double")]
  [TestCase("var a = new char[n]; Array.Sort(a, 0, 1);", "Array.Sort of char")]
  [TestCase("string[] a = [\"b\", \"a\"]; Array.Sort(a);", "Array.Sort of string")]
  [TestCase("string[] a = [\"b\", \"a\"]; Array.Sort<object>(a, (x, y) => 0);", "Array.Sort of an array as one of object")]
  [TestCase("var a = new List<float>(); a.Sort();", "List.Sort of float")]
  [TestCase("int[] a = [n]; Array.Sort(a, StringComparer.Ordinal as IComparer<int>);", "Array.Sort with a comparer that is not made of a comparison where it stands")]
  [TestCase("var a = new List<int>(); a.Sort((IComparer<int>)null);", "List.Sort with a comparer that is not made of a comparison where it stands")]
  [TestCase("int[] a = [n], b = [n]; Array.Sort(a, b);", "Array.Sort")]
  [TestCase("int[] a = [n]; Array.Sort(array: a);", "Array.Sort with named arguments")]
  [TestCase("var a = new List<int>(); a.Sort(0, 0, Comparer<int>.Create((x, y) => x - y));", "List<int>.Sort")]
  [TestCase("int[] a = [n]; Array.Sort(a, (x, y) => x == y ? throw new InvalidOperationException() : x - y);", "a comparison of Array.Sort that throws, which .NET wraps in another exception")]
  [TestCase("var a = new List<int>(); a.Sort((x, y) => a.Count + x - y);", "List.Sort by a comparison that names the list")]
  [TestCase("var a = new List<int>(); foreach (var x in a) a.Sort();", "List.Sort of the list a foreach walks")]
  [TestCase("int[] a = [n]; for (var i = 0; i < 1; Array.Sort(a)) ++i;", "Array.Sort as the step of a for")]
  public void Sort_IsRefused(string statements, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", $"{Usings}public static class Snippet {{ public static int F(int n) {{ {statements} return n; }} }}");
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

  /// <summary>Test design 2: objects are held by an array of the module (#4474), those that compare alike in the order .NET leaves them in.</summary>
  [TestCase("a.Sort((x, y) => x.W.CompareTo(y.W));", TestName = "Sort_OfAListOfObjects")]
  [TestCase("var b = a.ToArray(); Array.Sort(b, (x, y) => x.W.CompareTo(y.W)); a = new List<N>(b);", TestName = "Sort_OfAnArrayOfObjects")]
  public void Sort_OfObjects_IsTheSortOfDotNet(string sort)
    => AgreesWithDotNet($"private sealed class N(int w, int id) {{ public int W {{ get; }} = w; public int Id {{ get; }} = id; }} public static long F(int n) {{ var a = new List<N>(); for (var i = 0; i < n; ++i) a.Add(new N(i * 7919 % 13, i)); {sort} var h = 17L; foreach (var e in a) h = h * 31 + e.Id; return h; }}");

  /// <summary>Test design 2 and 3: the library itself against .NET, with ties, parts and lengths on both sides of every limit.</summary>
  [Test]
  public void Library_IsTheSortOfDotNet() {
    var random = new Random(3937);
    for (var round = 0; round < 3000; ++round) {
      var length = random.Next(round % 10 == 0 ? 500 : 50);
      var (index, modulus) = (random.Next(length + 1), 1 + random.Next(12));
      var count = random.Next(length - index + 1);
      var values = Enumerable.Range(0, length).Select(_ => random.Next(1000)).ToArray();
      int By(int x, int y) => (x % modulus).CompareTo(y % modulus);
      Same(values, a => Array.Sort(a), Sorting.Array);
      Same(values, a => Array.Sort(a, index, count), a => Sorting.Part(a, index, count));
      Same(values, a => Array.Sort(a, By), a => Sorting.ArrayBy(a, By));
      Same(values, a => Array.Sort(a, index, count, Comparer<int>.Create(By)), a => Sorting.PartBy(a, index, count, By));
      var (expected, list) = (values.ToList(), values.ToList());
      expected.Sort(By);
      Sorting.ListBy(list, By);
      Assert.That(list.SequenceEqual(expected));
      expected.Sort();
      Sorting.List(list);
      Assert.That(list.SequenceEqual(expected));
    }
  }

  /// <summary>Test design 4: the library throws what .NET throws for a part outside the array.</summary>
  [TestCase(-1, 1)]
  [TestCase(0, -1)]
  [TestCase(2, 2)]
  [TestCase(4, 0)]
  public void Library_RefusesAPartOutside(int index, int length) {
    int[] keys = [3, 2, 1];
    var expected = Assert.Catch(() => Array.Sort(keys, index, length))!;
    foreach (var actual in new[] { Assert.Catch(() => Sorting.Part(keys, index, length))!, Assert.Catch(() => Sorting.PartBy(keys, index, length, (x, y) => x - y))! })
      Assert.That((actual.GetType(), actual.Message), Is.EqualTo((expected.GetType(), expected.Message)));
  }

  /// <summary>Test design 2: orders that make every division a bad one, found with the adversary of McIlroy, "A Killer Adversary for Quicksort" (1999), reach the heap sort.</summary>
  [TestCase(17)]
  [TestCase(100)]
  [TestCase(2000)]
  public void Library_ReachesTheHeapSort(int length) {
    var (values, solid, candidate) = (Enumerable.Repeat(length, length).ToArray(), 0, 0);
    Array.Sort(Enumerable.Range(0, length).ToArray(), (x, y) => {
      if (values[x] == length && values[y] == length)
        values[x == candidate ? x : y] = solid++;
      if (values[x] == length)
        candidate = x;
      else if (values[y] == length)
        candidate = y;
      return values[x].CompareTo(values[y]);
    });
    var places = Enumerable.Range(0, length).ToArray();
    foreach (var alike in new[] { 1, 3 }) {
      int By(int x, int y) => (values[x] / alike).CompareTo(values[y] / alike);
      Same(places, a => Array.Sort(a, By), a => Sorting.ArrayBy(a, By));
    }

    Same(values, a => Array.Sort(a), Sorting.Array);
  }

  /// <summary>The heap sort of integers, which a division that goes wrong too often ends in.</summary>
  [TestCase(17)]
  [TestCase(64)]
  [TestCase(3000)]
  public void Library_HeapSortsIntegers(int length) {
    // The first, the middle and the last element of every part are its smallest: built backwards from the sorted array.
    var values = Enumerable.Range(0, length).ToArray();
    for (var high = 17; high <= length; ++high) {
      var middle = high - 1 >> 1;
      (values[middle], values[high - 2]) = (values[high - 2], values[middle]);
    }

    Same(values, a => Array.Sort(a), Sorting.Array);
  }

  private static void Same(int[] values, Action<int[]> expected, Action<int[]> actual) {
    var (first, second) = ((int[])values.Clone(), (int[])values.Clone());
    expected(first);
    actual(second);
    Assert.That(second.SequenceEqual(first), $"{values.Length} elements");
  }

}
