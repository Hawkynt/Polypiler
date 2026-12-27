using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Assignments whose value is used (#3017): what the imported module computes against the C# compiler's
/// build of the same source, where a temporary is needed and where none is, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpAssignmentValueTests {

  private const string Types = """
    public struct P { public int X; public int Y; }
    public struct Q { public P In; }
    public sealed class Node {
      public int V; public int W; public byte Small; public int[] Row; public int At; public P Pair; public Action Act;
      public int Auto { get; set; }
      public int Loud { get => 1000; set { V = value * 2; if (Act != null) Act(); } }
      public int Fill(int k) { Row = new int[4]; At = 1; this.Row[this.At] = this.Row[At + 1] = k; Row[At] = At = 2; V = W = Auto = k; this.V = this.W = Snippet.Next(); this.Row[this.Auto & 3] = this.W = Snippet.Next(); this.Row[this.Auto & 3] = this.W = Auto - k; return Row[0] + 3 * Row[1] + 5 * Row[2] + 7 * Row[3] + At + V + W + Auto; }
    }
    """;

  private const string Members = """
    private static int _at; private static int _other; private static int? _none; private static readonly int[] State = new int[4];
    public static int Next() => ++_at;
    private static int Sum(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) s = s * 31 + a[i]; return s; }
    private static void Both(ref int r, ref int s) { r = s = Next(); }
    private static int Through(ref int r, int[] a) { a[_at] = r = 2; int b; a[r + 1] = b = r = 1; return Sum(a) + b; }
    """;

  private static string Snippet(string members) => $"#nullable disable\n#pragma warning disable CS0169, CS0219, CS0414, CS0649\nusing System;\nusing System.Collections.Generic;\n{Types} public static class Snippet {{ {Members} {members} }}";

  /// <summary>The body of a method <c>F(int k)</c>, held against the C# compiler's build for each argument.</summary>
  private static IrBlock AgreesWithDotNet(string body, params int[] arguments) {
    var source = Snippet($"public static int F(int k) {{ _at = 0; _other = 0; {body} }}");
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in arguments) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module.Functions.Single(function => function.Name == "F").Body;
  }

  private static int Temporaries(IrBlock body)
    => body.Statements.Sum(statement => (statement is IrDeclare declare && declare.Local.Name.StartsWith('$') ? 1 : 0) + IrTree.Blocks(statement).Sum(Temporaries));

  /// <summary>Test design 1: every place a chain may stand in.</summary>
  [TestCase("int a, b; a = b = k; return a * 3 + b;")]
  [TestCase("int a, b, c, d; a = b = c = d = Next(); return a + b + c + d + _at;")]
  [TestCase("int a, b; a = (b = k + 1); return a * 3 + b;")]
  [TestCase("int a; int b = a = k + 1; return a * 3 + b;")]
  [TestCase("int a; return a = k + 1;")]
  [TestCase("int i, j, s = 0; for (i = j = 0; i < 5; i = j = i + 1) s += i * j; return s;")]
  [TestCase("int a = 0; Func<int> f = () => a = k + 1; return f() + a;")]
  [TestCase("int a = 0, b = 0; Action f = () => a = b = k; f(); return a + 2 * b;")]
  [TestCase("int a = 1, b = 2; a = b += k; return a * 3 + b;")]
  [TestCase("int a = 1, b = 2; a = b <<= 3; return a * 3 + b;")]
  [TestCase("switch (k) { case 7: int a, b = a = 5; return a + b; default: return 0; }")]
  public void Chain_StandsWhereAnAssignmentDoes(string body) => AgreesWithDotNet(body, 7, -1);

  /// <summary>Test design 2: every kind of target, as the outer and as the inner one.</summary>
  [TestCase("_at = _other = k; return _at * 3 + _other;")]
  [TestCase("Snippet._at = Snippet._other = k + 1; return _at * 3 + _other;")]
  [TestCase("State[0] = State[1] = k; return Sum(State);")]
  [TestCase("var n = new Node(); n.V = n.W = Next(); return n.V * 3 + n.W + _at;")]
  [TestCase("var n = new Node(); n.Auto = n.V = k; k = n.W = n.Auto = 4; return n.V * 3 + n.W + n.Auto + k;")]
  [TestCase("var n = new Node(); int a; a = n.Loud = k; return a * 3 + n.V;")]
  [TestCase("var n = new Node(); int a; a = n.Loud = Next(); return a * 3 + n.V + _at;")]
  [TestCase("var n = new Node(); n.Loud = n.W = k + 1; return n.V * 3 + n.W;")]
  [TestCase("var n = new Node(); int a; n.Act = () => k = 9; a = n.Loud = k; return a * 100 + k;")]
  [TestCase("return new Node().Fill(k);")]
  [TestCase("P p = default; p.X = p.Y = k + 1; return p.X * 3 + p.Y;")]
  [TestCase("Q q = default; q.In.X = q.In.Y = k + 1; return q.In.X * 3 + q.In.Y;")]
  [TestCase("var n = new Node(); n.Pair.X = n.Pair.Y = k + 1; return n.Pair.X * 3 + n.Pair.Y;")]
  [TestCase("var p = new P[2]; p[0].X = p[1].Y = k + 1; return p[0].X * 3 + p[1].Y;")]
  [TestCase("P p, q; p = q = new P { X = k }; q.X = 1; return p.X * 3 + q.X;")]
  [TestCase("Span<int> s = new int[4]; s[0] = s[1] = k + 1; return s[0] * 3 + s[1];")]
  [TestCase("var l = new List<int> { 1, 2, 3 }; l[0] = l[1] = k + 1; return l[0] * 9 + l[1] * 3 + l[2];")]
  [TestCase("int a = 0, b = 0; Both(ref a, ref b); return a * 3 + b;")]
  [TestCase("int[] a, b; a = b = new int[2]; b[0] = k; return a[0] + a.Length;")]
  [TestCase("var n = new Node(); int[] a; a = n.Row = new int[2]; n.Row[1] = k; return Sum(a);")]
  [TestCase("var n = new Node(); int[] a; a = n.Row = null; return a == null && n.Row == null ? 1 : 0;")]
  [TestCase("string s, t; s = t = \"ab\"; return s.Length + t.Length;")]
  [TestCase("int? a; int b; a = b = k; return a.Value + b;")]
  [TestCase("int? a = k, b = k; a = b = null; return a.HasValue || b.HasValue ? 1 : 0;")]
  [TestCase("bool a, b; a = b = k > 0; return a && b ? 1 : 0;")]
  public void Target_OfEveryKind(string body) => AgreesWithDotNet(body, 7, -1);

  /// <summary>Test design 3: the value is what the inner target holds after the conversion.</summary>
  [TestCase("int a; byte b; a = b = (byte)k; return a * 1000 + b;")]
  [TestCase("int a; var b = new byte[1]; a = b[0] = (byte)k; return a * 1000 + b[0];")]
  [TestCase("int a; var n = new Node(); a = n.Small = unchecked((byte)(k + 1)); return a * 1000 + n.Small;")]
  [TestCase("long a; double d; var b = new short[1]; d = a = b[0] = (short)k; return (int)(a + d);")]
  [TestCase("int a; byte b = 250; a = b += (byte)k; return a * 1000 + b;")]
  [TestCase("int a; byte b; a = b = 255; return a * 1000 + b;")]
  public void Value_IsTheOneTheInnerTargetHolds(string body) => AgreesWithDotNet(body, 0, 255, 256, -1, 65535);

  /// <summary>Test design 4: what the right side changes of an outer target is read before it.</summary>
  [TestCase("var a = new int[4]; var i = 0; a[i++] = a[i++] = k; return Sum(a) + i;")]
  [TestCase("var a = new int[4]; var i = 1; a[i] = i = 3; return Sum(a) + i;")]
  [TestCase("var a = new int[4]; var i = 1; a[i + 1] = i = 0; return Sum(a) + i;")]
  [TestCase("var a = new int[4]; var i = 1; int b; a[i] = b = i++; return Sum(a) + i + b;")]
  [TestCase("var a = new int[4]; a[_at] = a[3] = Next(); return Sum(a);")]
  [TestCase("var a = new int[4]; a[_at] = _at = 2; return Sum(a);")]
  [TestCase("var a = new int[4]; var i = 1; Func<int> f = () => i = 2; int b; a[i] = b = f(); return Sum(a) + i + b;")]
  [TestCase("var a = new int[4]; int b; a[Next()] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; b = a[_at] = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; var c = a; var d = new int[4]; a[0] = (a = d)[1] = k; return Sum(a) + 7 * Sum(c);")]
  [TestCase("var n = new Node(); var m = n; n.V = (n = new Node()).W = k; return m.V * 3 + n.V;")]
  [TestCase("return Through(ref _at, new int[4]);")]
  [TestCase("var n = new Node { Row = new int[4] }; n.Row[n.At] = n.At = 2; return Sum(n.Row);")]
  [TestCase("var a = new int[4]; int b; a[(byte)(_at + 1)] = b = _at = 2; return Sum(a) + b;")]
  [TestCase("var a = new int[4]; var n = new Node { At = 1 }; int b; a[n.At] = b = n.At = 2; return Sum(a) + b;")]
  [TestCase("var a = new int[4]; var n = new Node(); int b; a[n.Loud - 999] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[a.Length - 1] = b = ++_at; return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[-_at] = b = _at = 2; return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[(k * 3 - 20) | (k >> 3) | 2] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; double d = 1.5; a[(int)d] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[(int)(long)(k & 1)] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[(int)(k + 0.5) - 6] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[checked((int)(long)(k & 1))] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[k / 7] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; a[(k ^ 7) + 1] = b = Next(); return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int b; unsafe { fixed (int* p = a) { p[1] = b = Next(); *p = p[2] = Next(); } } return Sum(a) + b;")]
  [TestCase("var a = new int[4]; int i = 1; unsafe { int* p = &i; a[i] = *p = 3; } return Sum(a) + i;")]
  public void OuterTarget_IsEvaluatedFirst(string body) => AgreesWithDotNet(body, 7);

  /// <summary>Test design 5: the trap, and what was stored before it, are those of .NET.</summary>
  [TestCase("a[k] = a[0] = 5;")]
  [TestCase("a[0] = a[k] = 5;")]
  [TestCase("a[k] = _other = Next();")]
  [TestCase("a[a[k]] = _other = Next();")]
  [TestCase("a[checked(k * int.MaxValue)] = _other = 1;")]
  [TestCase("Span<int> s = a; s[k] = s[0] = 5;")]
  [TestCase("Span<int> s = a; _other = s[k] = Next();")]
  [TestCase("p[k].X = p[0].Y = 5;")]
  [TestCase("p[k].X = _other = Next();")]
  [TestCase("if (k == 3) none = new Node(); none.V = _other = Next();")]
  [TestCase("if (k == 3) none = new Node(); none.Pair.X = _other = Next();")]
  [TestCase("nodes[k].V = _other = Next();")]
  [TestCase("int[] n = null; if (k == 3) n = a; n[1] = _other = Next();")]
  public void Trap_LeavesWhatDotNetLeaves(string statement) => AgreesWithDotNet($$"""
    var a = new int[4]; var p = new P[4]; Node none = null; var nodes = new List<Node>(); for (var i = 0; i < 4; ++i) nodes.Add(new Node());
    var trapped = 0;
    try { {{statement}} } catch (Exception) { trapped = 1; }
    return Sum(a) + 7 * p[0].Y + 11 * _other + 13 * _at + 1000 * trapped;
    """, 0, 3, 4, -1);

  /// <summary>Test design 6: a target nothing disturbs needs no temporary, and one that is disturbed one for each part that is.</summary>
  [TestCase("var a = new int[4]; a[k] = a[k + 1] = a[(k << 1) & 3] = 5; return Sum(a);", 0)]
  [TestCase("State[k] = State[_at] = 5; return Sum(State);", 0)]
  [TestCase("var n = new Node { Row = new int[4] }; n.V = n.W = k; return n.V;", 0)]
  [TestCase("var a = new int[4]; a[k] = a[k + 1] = Next(); return Sum(a);", 1)]
  [TestCase("var a = new int[4]; int b, c; b = c = a[k] = 5; return b + c;", 0)]
  [TestCase("var a = new int[4]; int i = k; a[i] = i = 3; return Sum(a);", 1)]
  [TestCase("var a = new int[4]; int b; a[_at] = b = Next(); return Sum(a) + b;", 1)]
  public void Temporaries_AreMadeWhereNeeded(string body, int count) => Assert.That(Temporaries(AgreesWithDotNet(body, 1)), Is.EqualTo(count));

  /// <summary>Test design 7: a variable assigned inside an expression.</summary>
  [TestCase("int c, s = 0; while ((c = Next()) != 5) s += c; return s + c;")]
  [TestCase("int c; if ((c = k * 2) > 10) return c; return -c;")]
  [TestCase("int c, s = 0; do s += 2; while ((c = Next()) < 4); return s + c;")]
  [TestCase("int c; return Math.Max(c = k + 1, 3) + c;")]
  [TestCase("int c = 1; return c + (c = k) * c;")]
  [TestCase("int j; k += j = 2; return k * 3 + j;")]
  [TestCase("byte c; return 1 + (c = unchecked((byte)k)) + c;")]
  [TestCase("var a = new int[4]; int c; a[c = 2] = k; return Sum(a) + c;")]
  [TestCase("var a = new int[4]; int b, c; b = a[c = 2] = k; return Sum(a) + b + c;")]
  [TestCase("int? j = null; k = j ??= 2; return k * 3 + j.Value;")]
  [TestCase("int? j = k > 0 ? 5 : null; int a, b; a = b = j ??= k; return a * 9 + b * 3 + j.Value;")]
  [TestCase("int? j = null; return j ??= k;")]
  public void Variable_AssignedInsideAnExpression(string body) => AgreesWithDotNet(body, 0, 7, -1);

  /// <summary>Test design 8: the forms that stay refused.</summary>
  [TestCase("var a = new int[1]; k = 1 + (a[0] = 2);", "SimpleAssignmentExpression")]
  [TestCase("k = 1 + (_at = 2);", "SimpleAssignmentExpression")]
  [TestCase("k = 1 + (k += 2);", "AddAssignmentExpression")]
  [TestCase("k = _at += 2;", "AddAssignmentExpression")]
  [TestCase("var a = new int[1]; k = a[0] <<= 2;", "LeftShiftAssignmentExpression")]
  [TestCase("k = _none ??= 2;", "??= of anything but a variable as a value")]
  [TestCase("k = _ = Next();", "SimpleAssignmentExpression")]
  [TestCase("int i, j; (i, j) = (j, i) = (1, 2);", "TupleExpression")]
  public void OtherForms_AreRefusedByName(string body, string? named) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet($"public static void F(int k) {{ {body} }}"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named!)), string.Join("; ", result.Diagnostics));
  }

}
