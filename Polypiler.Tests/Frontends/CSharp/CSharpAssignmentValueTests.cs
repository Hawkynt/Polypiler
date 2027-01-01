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

  /// <summary>#3859, test design 1 to 3: a compound assignment of a variable inside an expression, by every operator.</summary>
  [TestCase("var n = 0; k &= 1023; while ((k >>= 1) != 0) ++n; return n;")]
  [TestCase("var n = 0; k &= 63; while ((k -= 8) > 0) n += k; return n * 100 + k;")]
  [TestCase("var n = 0; k &= 63; do ++n; while ((k -= 8) > 0); return n * 100 + k;")]
  [TestCase("var n = 0; for (k &= 63; (n += 3) < k;) { } return n;")]
  [TestCase("var n = 0; for (n = 1; k > 5 && (n <<= 1) < 100; ) { } return n;")]
  [TestCase("return 1 + (k += 2) * k;"), TestCase("return k + (k -= 2) + k;"), TestCase("return (k *= 3) - 1;"), TestCase("return (k /= 3) - 1;"), TestCase("return (k %= 3) - 1;")]
  [TestCase("return (k &= 3) - 1;"), TestCase("return (k |= 3) - 1;"), TestCase("return (k ^= 3) - 1;"), TestCase("return (k <<= 3) - 1;"), TestCase("return (k >>= 1) - 1;"), TestCase("return (k >>>= 1) - 1;")]
  [TestCase("byte b = 250; return (b += (byte)k) * 1000 + b;"), TestCase("short b = 32000; return (b += (short)k) * 3 + b;"), TestCase("sbyte b = 100; return (b <<= 1) * 1000 + b;")]
  [TestCase("k += k += 2; return k;"), TestCase("return k > 0 && (k -= 9) < 0 ? k : 5;"), TestCase("return Math.Max(k += 1, k += 1) + k;"), TestCase("k = 1 + (k += 2); return k;")]
  [TestCase("var s = \"a\"; return (s += k).Length + s.Length;"), TestCase("var ok = k > 0; return (ok &= k > 5) ? 1 : ok ? 2 : 3;"), TestCase("double d = 1.5; return (int)((d *= k) + d);"), TestCase("switch (k += 1) { case 8: return 3; default: return k; }")]
  [TestCase("var a = new int[9]; a[(k &= 3) + 1] = k; return Sum(a);")]
  [TestCase("Func<int> f = () => 1 + (k += 2); return f() + k;")]
  public void Compound_OfAVariableInsideAnExpression(string body) => AgreesWithDotNet(body, 0, 7, -1, 40, int.MaxValue, int.MinValue);

  /// <summary>#3859, test design 1 to 3: a store to anything else stands in front of the statement; its value is what was stored.</summary>
  [TestCase("var a = new int[1]; k = 1 + (a[0] = k); return k * 3 + a[0];")]
  [TestCase("k = 1 + (_at = k); return k * 3 + _at;")]
  [TestCase("k = _at += k; return k * 3 + _at;")]
  [TestCase("var a = new[] { 5 }; k = a[0] <<= 2; return k + a[0];")]
  [TestCase("var a = new[] { 5, 6 }; if ((a[1] -= k) < 0) return a[1]; return a[1] + 100;")]
  [TestCase("if ((_at += k) > 3) return _at; return -_at;")]
  [TestCase("var n = new Node(); switch (n.V = k) { case 7: return n.V; default: return 3; }")]
  [TestCase("var n = new Node(); return Math.Max(n.V += k, 3) + n.V;")]
  [TestCase("var n = new Node(); n.Auto = 4; return -(n.Auto *= k) + n.Auto;")]
  [TestCase("var n = new Node(); return 1 + (n.Loud = k) + n.V;")]
  [TestCase("var n = new Node(); return 1 + (n.Loud += k) + n.V;")]
  [TestCase("var n = new Node(); return 1000 * (n.Small += (byte)k) + n.Small;")]
  [TestCase("var n = new Node(); return 1000 * (n.Small = (byte)k) + n.Small;")]
  [TestCase("var n = new Node(); return 1 + (n.Pair.X += k) + n.Pair.X;")]
  [TestCase("P p = default; p.Y = 3; return 1 + (p.Y -= k) + p.Y;")]
  [TestCase("var l = new List<int> { 1, 2 }; return 1 + (l[1] += k) + l[1];")]
  [TestCase("Span<int> s = new int[4]; return 1 + (s[2] ^= k) + s[2];")]
  [TestCase("var a = new bool[2]; if (a[1] |= k > 0) return a[1] ? 1 : 2; return 3;")]
  [TestCase("var a = new string[] { \"x\" }; return (a[0] += \"yz\").Length + a[0].Length;")]
  [TestCase("var a = new int[4]; var i = 0; a[2] = 1 + (a[i++] = k); return Sum(a) + i;")]
  [TestCase("var s = 0; while ((_at += 3) < 20) { if (_at == 6) continue; s += _at; } return s + _at;")]
  [TestCase("var a = new int[2]; var s = 0; while ((a[1] = Next()) < 5) s += a[1]; return s * 10 + a[1];")]
  [TestCase("_at = k; k += _other = 3; return k * 3 + _other;")]
  [TestCase("return checked(1 + (_at += 5)) + _at;")]
  public void Store_InsideAnExpression(string body) => AgreesWithDotNet(body, 0, 7, -1, 300);

  /// <summary>#3859, test design 7: a step of a field of another object, of a struct and of an element of a list, whose value is used.</summary>
  [TestCase("var n = new Node { V = k }; return n.V++ * 3 + n.V;"), TestCase("var n = new Node { V = k }; return ++n.V * 3 + n.V;"), TestCase("var n = new Node { V = k }; return n.V-- * 3 + n.V;"), TestCase("var n = new Node { V = k }; return --n.V * 3 + n.V;")]
  [TestCase("var n = new Node { Small = (byte)k }; return n.Small++ * 1000 + n.Small;"), TestCase("var n = new Node { Small = (byte)k }; return --n.Small * 1000 + n.Small;"), TestCase("var n = new Node { Auto = k }; return n.Auto++ * 3 + n.Auto;")]
  [TestCase("P p = default; p.X = k; return p.X++ * 3 + ++p.X;"), TestCase("var n = new Node(); n.Pair.Y = k; return ++n.Pair.Y * 3 + n.Pair.Y;"), TestCase("var p = new P[2]; p[1].X = k; return p[1].X++ * 3 + p[1].X;")]
  [TestCase("var l = new List<int> { k, 2 }; return l[0]++ * 3 + l[0];"), TestCase("var l = new List<int> { k, 2 }; return ++l[Next()] * 3 + l[1] + _at;")]
  [TestCase("var n = new Node(); var a = new int[4]; a[n.At++] = k; a[n.At++] = 5; return Sum(a) + n.At;")]
  [TestCase("var n = new Node(); var s = 0; while (n.V++ < 5) { if (n.V == 2) continue; s += n.V; } return s * 10 + n.V;")]
  [TestCase("var n = new Node { V = 3 }; if (--n.V == 2) return n.V; return 9;"), TestCase("var n = new Node { V = k }; try { return checked(n.V++) + 1; } catch (Exception) { return n.V; }")]
  public void Step_OfAPlace(string body) => AgreesWithDotNet(body, 0, 7, -1, 255, int.MaxValue);

  /// <summary>#3859, test design 7: such a step C# takes only sometimes, or behind what reads its place, stays refused.</summary>
  [TestCase("var n = new Node(); if (k > 0 && n.V++ > 3) k = 1;", "a step of a field whose value is used")]
  [TestCase("var n = new Node(); k = n.V + n.V++;", "a step of a field whose value is used")]
  [TestCase("var l = new List<int> { 1 }; k = l[0] + l[0]++;", "a step of a list element whose value is used")]
  [TestCase("var n = new Node { Row = new int[4] }; n.Row[n.At++] = k;", "a step of a field whose value is used")]
  [TestCase("var n = new Node(); do k++; while (++n.V < 4);", "a step of a field whose value is used")]
  [TestCase("var n = new Node(); k = n.Loud++;", "SimpleMemberAccessExpression")]
  public void OtherSteps_AreRefusedByName(string body, string named) => this.OtherForms_AreRefusedByName(body, named);

  /// <summary>#3859, test design 4: two stores in one expression, and a value that a later one changes.</summary>
  [TestCase("return (_at += k) * 3 + (_at += 1) + _at;")]
  [TestCase("return (_at = k) * 3 + (_other = k++) + k;")]
  [TestCase("return (_at = k) * 3 + (k = 5) + (_other = 2);", true)]
  [TestCase("var a = new int[2]; return (a[0] = k) * 3 + (a[1] = _at + 4) + Sum(a);")]
  [TestCase("return Math.Max(_at = k, _other = _at + 1) + _other;")]
  [TestCase("var i = 1; return i * 10 + (_at = i + 1) + (_at << 2);")]
  public void Stores_KeepTheirOrder(string body, bool isRefused = false) {
    if (isRefused)
      Assert.That(CSharpFrontend.Import("Snippet.cs", Snippet($"public static int F(int k) {{ {body} }}")).Module, Is.Null);
    else
      AgreesWithDotNet(body, 0, 7, -1);
  }

  /// <summary>#3859, test design 3: the condition of a <c>do</c>, of a field of <c>this</c> and of a parameter passed by reference.</summary>
  [TestCase("do { s = s * 3 + P; } while ((P -= 8) > 0); return s;")]
  [TestCase("do { if (P == 5) continue; s = s * 3 + P; } while ((P -= 8) > 0); return s;")]
  [TestCase("do { if (P == 5) break; s = s * 3 + P; } while ((P >>>= 1) != 0); return s;")]
  [TestCase("do { s++; } while ((P = d[s]) != 0 && s < 5); return s;")]
  [TestCase("do { s++; } while (2 + (P = Next(s)) < 7); return s;")]
  [TestCase("while ((P -= 8) > 0) { if (P == 5) continue; s = s * 3 + P; } return s;")]
  [TestCase("if ((P += 64) >= 100) s = 3; return s + P;")]
  [TestCase("s = d[(P &= 3)]; return s + d[P ^= 1];")]
  public void Condition_OfADo(string body) {
    foreach (var isField in new[] { true, false }) {
      var text = body.Replace("P", isField ? "this._p" : "p");
      var source = $$"""
        public static class Snippet {
          private sealed class Coder { public int _p; {{(isField ? $"public int G(byte[] d) {{ var s = 0; {text} }}" : "")}} }
          private static int Next(int s) => s * 2;
          {{(isField ? "" : $"private static int G(byte[] d, ref int p) {{ var s = 0; {text} }}")}}
          public static int F(int k) { var d = new byte[] { 3, 1, 4, 1, 5, 9, 2, 0, 6 }; var c = new Coder(); c._p = k; var p = k; var r = {{(isField ? "c.G(d)" : "G(d, ref p)")}}; return r * 1000 + c._p * 10 + p; }
        }
        """;
      var module = PrototypeFixture.Import("Snippet.cs", source);
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      var built = GeneratedCSharp.Compile(source, false);
      foreach (var start in new[] { -1, 0, 1, 8, 9, 13, 29, 64 })
        Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [start])), Is.EqualTo(built.Outcome(new("F", [start]))), $"{start} {isField}");
    }
  }

  /// <summary>#3859, test design 5: the trap of a store in front of the statement, and what was stored before it.</summary>
  [TestCase("_other = 1 + (a[k] = 5);")]
  [TestCase("_other = 1 + (a[k] += Next());")]
  [TestCase("if ((_at = 4) + (a[k] = 2) > 1) _other = 5;")]
  [TestCase("a[0] = 1; _other = checked(1 + (a[k] += int.MaxValue));")]
  [TestCase("_other = checked((_at += int.MaxValue) + (a[1] = k));")]
  [TestCase("nodes[0] = null; _other = 1 + (nodes[k].V += 3);")]
  [TestCase("_at = 3; _other = 1 + (_at /= k);")]
  public void TrapOfAStore_LeavesWhatDotNetLeaves(string statement) => this.Trap_LeavesWhatDotNetLeaves(statement);

  /// <summary>#3859: a variable takes no temporary, a store one for its value unless that is a constant or a variable nothing changes.</summary>
  [TestCase("while ((k >>= 1) != 0) _at++; return _at;", 0)]
  [TestCase("if ((_at = k) > 3) return 1; return 2;", 0)]
  [TestCase("if ((_at += k) > 3) return 1; return 2;", 1)]
  public void Values_TakeTemporariesWhereNeeded(string body, int count) => Assert.That(Temporaries(AgreesWithDotNet(body, 1)), Is.EqualTo(count));

  /// <summary>Test design 8: the forms that stay refused.</summary>
  [TestCase("var a = new int[1]; if (k > 0 && (a[0] = 2) > 1) k = 3;", "SimpleAssignmentExpression")]
  [TestCase("var a = new int[1]; k = a[0] + (a[0] = 2);", "SimpleAssignmentExpression")]
  [TestCase("var a = new int[1]; k = a[k] + (_at += 2);", "AddAssignmentExpression")]
  [TestCase("var a = new int[4]; var i = 0; a[i++] = 1 + (a[i++] = k);", "SimpleAssignmentExpression")]
  [TestCase("var a = new int[4]; k = a[(_at = 2) + 1] + (a[0] = k);", "SimpleAssignmentExpression")]
  [TestCase("if ((_at = 4) > 3 & (_other = 2) > 1) k = 5;", "SimpleAssignmentExpression")]
  [TestCase("k = _at + (_at += 2);", "AddAssignmentExpression")]
  [TestCase("k = k / 2 + (_at <<= 2);", "LeftShiftAssignmentExpression")]
  [TestCase("k = (k = 3) + (_at += k);", "AddAssignmentExpression")]
  [TestCase("k = k > 0 ? 1 + (_at ^= 2) : 2;", "ExclusiveOrAssignmentExpression")]
  [TestCase("for (; (_at += 2) < 9;) k++;", "AddAssignmentExpression")]
  [TestCase("do k++; while ((_at += 2) < 9);", "AddAssignmentExpression")]
  [TestCase("var a = new int[1]; do k++; while ((a[0] += 2) < 9);", "AddAssignmentExpression")]
  [TestCase("unsafe { var a = new int[4]; fixed (int* p = a) { int* q = p; k = *(q += 1); } }", "AddAssignmentExpression")]
  [TestCase("unsafe { var a = new int[4]; fixed (int* p = a) { int* q = p, r = q += 1; k = *r; } }", "AddAssignmentExpression")]
  [TestCase("Action f = null, g; g = f += () => { }; g();", "a multicast delegate")]
  [TestCase("Action f = null; (f += () => { })();", "a multicast delegate")]
  [TestCase("k = _none ??= 2;", "??= of anything but a variable as a value")]
  [TestCase("k = _ = Next();", "SimpleAssignmentExpression")]
  [TestCase("int i, j; (i, j) = (j, i) = (1, 2);", "TupleExpression")]
  public void OtherForms_AreRefusedByName(string body, string? named) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet($"public static void F(int k) {{ {body} }}"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named!)), string.Join("; ", result.Diagnostics));
  }

}
