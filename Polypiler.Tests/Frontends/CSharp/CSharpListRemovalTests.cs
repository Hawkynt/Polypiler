using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Frontends.CSharp.CSharpAgreement;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>List&lt;T&gt;.Remove</c> (#4900), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpListRemovalTests {

  private const string Types = """
    public enum Kind { None, One, Two }
    public sealed class Node(int value) { public readonly int Value = value; public readonly List<Node> Children = new(); }
    public sealed record Point(int X, int Y);
    public record struct Cell(int X, double Y);
    """;

  private const string Shown = """
    private static int _calls;
    private static List<int> Keep(List<int> l) { ++_calls; return l; }
    private static int Shown(List<int> l) { var sum = l.Count; foreach (var x in l) sum = sum * 10 + x; return sum; }
    """;

  /// <summary>Test design 1 and 2: the first of two equal elements, the last, an absent one, an empty list; as a statement and as a value.</summary>
  [TestCase("List<int> l = [1, 2, 1, 3]; l.Remove(n); return Shown(l);")]
  [TestCase("List<int> l = [1, 2, 1, 3]; var was = l.Remove(n); return was ? Shown(l) : -Shown(l);")]
  [TestCase("var l = new List<int>(); l.Remove(n); return l.Remove(n) ? 1 : 2;")]
  [TestCase("List<int> l = [1, 1, 1, 3]; var c = 0; while (l.Remove(1)) ++c; return c * 1000 + Shown(l);")]
  [TestCase("List<int> l = [1, 2, 3]; return (n > 1 && l.Remove(n) || l.Remove(1) ? 1000 : 0) + Shown(l);")]
  [TestCase("IList<int> l = new List<int> { 1, 2, 3 }; l.Remove(n); return l.Count;")]
  public void Remove_TakesTheFirst(string body) => AgreesWithDotNet(Types, $"{Shown} public static int F(int n) {{ {body} }}");

  /// <summary>Test design 3: each kind of element the search of a list compares.</summary>
  [TestCase("List<string> l = [\"a\", \"bc\", \"a\"]; l.Remove(n > 1 ? \"a\" : \"x\"); return l.Count * 10 + l[0].Length + (l.Remove(\"bc\") ? 100 : 0);")]
  [TestCase("List<double> l = [1.5, double.NaN, -0.0]; var a = l.Remove(double.NaN); var b = l.Remove(0.0); return l.Count * 10 + (a ? 1 : 0) + (b ? 2 : 0);")]
  [TestCase("List<int?> l = [1, null, 3]; l.Remove(n > 1 ? null : n); return l.Count * 10 + (l[0] ?? 7);")]
  [TestCase("List<Kind> l = [Kind.One, Kind.Two]; l.Remove((Kind)n); return l.Count * 10 + (int)l[0];")]
  [TestCase("List<byte> l = [1, 2, 255]; l.Remove((byte)n); return l.Count;")]
  [TestCase("List<Point> l = [new Point(1, 2), new Point(3, 4)]; return (l.Remove(new Point(n, 4)) ? 10 : 0) + l.Count;")]
  [TestCase("List<Cell> l = [new Cell(1, 2), new Cell(3, 4)]; l.Remove(new Cell(n, 4)); return l.Count;")]
  [TestCase("var a = new Node(1); var b = new Node(1); List<Node> l = [a, b]; l.Remove(n > 1 ? b : new Node(1)); return l.Count * 10 + (ReferenceEquals(l[0], a) ? 1 : 0);")]
  public void Remove_ComparesAsDotNet(string body) => AgreesWithDotNet(Types, $"public static int F(int n) {{ {body} }}");

  /// <summary>Test design 3: the list and the argument are evaluated once and in order, wherever the call stands.</summary>
  [TestCase("_calls = 0; List<int> l = [1, 2, 3]; Keep(l).Remove(n); var was = Keep(l).Remove(3); return _calls * 10000 + Shown(l) + (was ? 1 : 0);")]
  [TestCase("List<int> l = [1, 2, 3]; List<int> m = [7, 8]; var k = l; l.Remove((l = m).Count); return Shown(l) * 10000 + Shown(k);")]
  [TestCase("List<int> l = [1, 2, 3]; var i = n; l.Remove(i++); l.Remove(++i); return Shown(l) * 10 + i;")]
  [TestCase("var root = new Node(0); for (var i = 0; i < 4; ++i) root.Children.Add(new Node(i)); foreach (var child in root.Children.ToArray()) if (child.Value < n) root.Children.Remove(child); return root.Children.Count;")]
  [TestCase("List<int> l = [1, 2, 3]; Action<int> drop = x => l.Remove(x); Func<int, bool> take = x => l.Remove(x); drop(n); return (take(3) ? 1 : 0) + Shown(l) * 10;")]
  [TestCase("List<int> a = [1, 2]; List<int> b = [3]; List<List<int>> all = [a, b]; all[1].Remove(3); all[0].Remove(n); return all[0].Count * 10 + all[1].Count;")]
  public void Remove_EvaluatesOnce(string body) => AgreesWithDotNet(Types, $"{Shown} public static int F(int n) {{ {body} }}");

  /// <summary>Test design 4: a list that is changed while it is walked throws at the next step, one that is not goes on.</summary>
  [TestCase("List<int> l = [1, 2, 3, 4]; var s = 0; foreach (var x in l) { s = s * 10 + x; l.Remove(x == 2 ? n : 99); } return s;")]
  [TestCase("List<int> l = [1, 2, 3, 4]; var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (l.Remove(n)) ++s; } } catch (InvalidOperationException) { s = -s; } return s;")]
  public void Remove_InALoopOverTheList(string body) => AgreesWithDotNet(Types, $"public static int F(int n) {{ {body} }}");

  /// <summary>Two values of one list type share the function; a name of the source is left alone.</summary>
  [Test]
  public void Remove_AsAValue_IsOneFunctionPerType() {
    var module = AgreesWithDotNet(Types, "private static int RemoveItem(int n) => n; public static int F(int n) { List<int> a = [1, 2]; List<string> b = [\"x\"]; var t = a.Remove(n) ? 1 : 0; t += a.Remove(2) ? 10 : 0; return t + (b.Remove(\"x\") ? 100 : 0) + RemoveItem(n); }");
    Assert.That(module.Functions.Select(function => function.Name).Where(name => name.StartsWith("RemoveItem", System.StringComparison.Ordinal)), Is.EquivalentTo(new[] { "RemoveItem", "RemoveItem_2", "RemoveItem_3" }));
    Assert.That(module.Functions.Where(function => function.Name.StartsWith("RemoveItem_", System.StringComparison.Ordinal)).All(function => !function.IsPublic), Is.True);
  }

  /// <summary>As a statement it is the search and the removal, without a function.</summary>
  [Test]
  public void Remove_AsAStatement_StandsInPlace() {
    var module = AgreesWithDotNet(Types, "public static int F(int n) { List<int> a = [1, 2]; a.Remove(n); return a.Count; }");
    var ops = IrTree.Nodes(module.Functions.Single(function => function.Name == "F").Body).OfType<IrCollection>().Select(operation => operation.Op).ToList();
    Assert.That(ops, Has.One.EqualTo(IrCollectionOp.ListIndexOfEquals).And.One.EqualTo(IrCollectionOp.ListRemoveAt));
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("private static int G(List<int> l) => l.RemoveAll(x => x > 1);", "List<int>.RemoveAll")]
  [TestCase("private static void G(List<int> l) => l.RemoveRange(0, 1);", "List<int>.RemoveRange")]
  [TestCase("private static void G(List<(string, int)> l) => l.Remove((\"a\", 1));", "Remove of the tuple Tuple_str_i32, which .NET compares by its elements")]
  [TestCase("private static void G(List<string> l, int n) => l.Remove(n > 1 ? null : \"b\");", "a string that may be null as the argument item of System.Collections.Generic.List<T>.Remove")]
  public void OutOfScope_IsRefused(string members, string construct) => IsRefused(Types, $"{members} public static int F(int n) => n;", construct);

}
