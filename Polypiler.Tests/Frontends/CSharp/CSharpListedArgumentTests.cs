using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Parameters that are a <c>params</c> array (#4113), held against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpListedArgumentTests {

  private const string Sum = "static int Sum(int start, params int[] of) { foreach (var v in of) start = start * 3 + v; return start; } ";

  private static string Source(string members) => $"using System; using System.Collections.Generic; public static class Snippet {{ {members} }}";

  /// <summary>Test design 1 to 4: listed elements, none, a passed array, and what they are evaluated in.</summary>
  [TestCase(Sum + "public static int F(int n) => Sum(1) + Sum(n, 2) + Sum(n, 2, n, 4) + Sum(0, new[] { 4, n }) + Sum(5, [n, 6]) + Sum(n, []);", TestName = "Method_ListedAndPassed")]
  [TestCase(Sum + "public static int F(int n) => Sum(of: new[] { n, 1 }, start: 2) + Sum(start: n);", TestName = "Method_NamedArguments")]
  [TestCase("static long Sum(params long[] of) { long sum = 0; foreach (var v in of) sum += v; return sum; } public static long F(int n) => Sum(n, 'a', (byte)3, 4L);", TestName = "Elements_AreConverted")]
  [TestCase("static int Rows(params int[][] of) => of.Length * 10 + (of.Length > 0 ? of[0].Length : 0); public static int F(int n) => Rows(new int[3]) + Rows(new int[2], new int[n < 0 ? 0 : n]) + Rows();", TestName = "Elements_AreArrays")]
  [TestCase("static int Names(params string[] of) { var sum = 0; foreach (var s in of) sum += s.Length; return sum; } public static int F(int n) => Names(\"a\", \"bc\" + n) + Names();", TestName = "Elements_AreTexts")]
  [TestCase("static int Codes(string name, params (string Code, int Value)[] of) { var sum = name.Length; foreach (var (code, value) in of) sum += code.Length * value; return sum; } public static int F(int n) => Codes(\"x\", (\"01\", n), (\"1\", 4)) + Codes(\"yz\");", TestName = "Elements_AreTuples")]
  [TestCase("static int _at; static int Next() => ++_at; " + Sum + "public static int F(int n) { _at = n; return Sum(Next(), Next(), Next() * 7); }", TestName = "Order_FromTheLeft")]
  [TestCase("static int Bump(params int[] of) { of[0] += 5; return of[0]; } public static int F(int n) { var a = new[] { n }; return Bump(n) + Bump(a) * 10 + a[0] * 100; }", TestName = "Array_IsNewUnlessPassed")]
  [TestCase("static int Count<T>(T first, params T[] of) => of.Length; public static int F(int n) => Count(n, 1, 2) * 10 + Count(2L);", TestName = "Method_Generic")]
  public void Calls_GiveTheValuesOfDotNet(string members) => CSharpSourceAgreement.Require(Source(members));

  /// <summary>Test design 3: constructors of a class and a method of an object.</summary>
  [TestCase("public sealed class Table { private readonly int[] _of; public Table(params int[] of) { this._of = of; } public int Plus(int n, params int[] more) => this._of.Length * n + more.Length; } public static class Snippet { public static int F(int n) => new Table(1, 2, n).Plus(n, 5) + new Table().Plus(3) + new Table(new int[4]).Plus(n, 1, 2); }", TestName = "Class_ConstructorAndMethod")]
  public void Objects_GiveTheValuesOfDotNet(string source) => CSharpSourceAgreement.Require(source);

  /// <summary>Test design 5: what is refused, by name.</summary>
  [TestCase("static int Count(params ReadOnlySpan<int> of) => of.Length; public static int F(int n) => Count(n, 2);", "params")]
  [TestCase("static int Count(params List<int> of) => of.Count; public static int F(int n) => Count(n, 2);", "params")]
  [TestCase("public static int F(int n) { int Count(params int[] of) => of.Length; return Count(n, 2); }", "a params parameter of a lambda")]
  public void Refused_ByName(string members, string named) => CSharpSourceAgreement.RequireRefusal(Source(members), named);

}
