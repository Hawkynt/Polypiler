using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Steps of parameters passed by reference whose value is used (#3041): what the imported module computes,
/// the variable of the caller included, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpReferenceStepTests {

  /// <summary>Holds the result of <c>G</c> and what it leaves in the caller's variables, also where it throws, against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string members, params int[] starts) {
    var source = Source(members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var start in starts) {
      var call = new PrototypeCall("F", [start]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string members) => $$"""
    using System;
    public sealed class Box { public int V; public int Add(int a, int b) => V + a * 2 + b; public Box(int v) { V = v; } }
    public static class Snippet {
      static int _s;
      static int Pair(int a, int b) => a * 100 + b;
      {{members}}
      public static string F(int k) { _s = 2; var d = new byte[] { 3, 1, 4, 1, 5, 9, 2, 6 }; var p = k; var q = 1; var o = new int[4]; var r = -1; try { r = G(d, ref p, ref q, o); } catch (Exception) { r = -2; } return r + " " + p + " " + q + " " + o[0] + " " + o[1] + " " + o[2] + " " + o[3] + " " + _s; }
    }
    """;

  private static string G(string body) => $"static int G(byte[] d, ref int p, ref int q, int[] o) {{ {body} }}";

  /// <summary>Test design 1: each step in each statement it may stand in.</summary>
  [TestCase("return p++;"), TestCase("return ++p;"), TestCase("return p--;"), TestCase("return --p;"), TestCase("return d[p++];"), TestCase("return d[++p];"), TestCase("return d[p--] + p;")]
  [TestCase("var b = d[p++]; return b * 10 + d[p];"), TestCase("int a = d[p++], b = d[p++]; return a * 10 + b;"), TestCase("int b; b = d[p++]; return b;"), TestCase("if (d[p++] > 2) return 1; else if (d[p++] > 2) return 2; return 3;")]
  [TestCase("switch (d[p++]) { case 1: return 10; case 4: return 20; default: return 30; }"), TestCase("Pair(p++, 2); return 5;"), TestCase("_ = d[p++]; return 5;"), TestCase("for (var i = p++; i < 6; o[i & 3] = q++) i++; return p;")]
  public void Step_IsTakenOnce(string body) => AgreesWithDotNet(G(body), 0, 1, 2);

  /// <summary>Test design 1: an expression body, with and without a value.</summary>
  [TestCase("static int G(byte[] d, ref int p, ref int q, int[] o) => d[p++];")]
  [TestCase("static void Put(int[] o, ref int p, int v) => o[p++] = v; static int G(byte[] d, ref int p, ref int q, int[] o) { Put(o, ref p, 7); Put(o, ref p, 8); return p; }")]
  public void ExpressionBody_TakesTheStep(string members) => AgreesWithDotNet(members, 0, 1, 3);

  /// <summary>Test design 2 and 3: each number type, at its ends, where the step wraps around and where it traps.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("short"), TestCase("ushort"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("char")]
  public void EveryInteger_StepsAsInDotNet(string type)
    => AgreesWithDotNet($$"""
      static long Up(ref {{type}} x) { long v = (long)x++; return v; } static long Down(ref {{type}} x) => (long)--x; static long Checked(ref {{type}} x) => checked((long)x++);
      static int G(byte[] d, ref int p, ref int q, int[] o) { var h = {{type}}.MaxValue; var l = {{type}}.MinValue; if (p == 0) { o[0] = (int)Up(ref h); o[1] = (int)h; } else if (p == 1) { o[0] = (int)Down(ref l); o[1] = (int)l; } else o[0] = (int)Checked(ref h); return 1; }
      """, 0, 1, 2);

  /// <summary>Test design 2: a floating-point number, and an <c>out</c> parameter.</summary>
  [TestCase("static double Up(ref double x) => x++ * 2; static int G(byte[] d, ref int p, ref int q, int[] o) { var x = p + 0.5; var y = Up(ref x); return (int)(y * 10 + x * 100); }")]
  [TestCase("static int First(out int x) { x = 4; return x++; } static int G(byte[] d, ref int p, ref int q, int[] o) { int x; var y = First(out x); return y * 10 + x; }")]
  public void OtherParameters_StepAsInDotNet(string members) => AgreesWithDotNet(members, 0, 3);

  /// <summary>Test design 4: the step has happened when the index it gives is outside the array.</summary>
  [TestCase("return d[p++];"), TestCase("return d[--p];"), TestCase("o[p++] = 5; return 1;"), TestCase("var i = p; o[i] = d[q++]; return 1;")]
  public void Trap_ComesAfterTheStep(string body) => AgreesWithDotNet(G(body), -1, 0, 3, 4, 7, 8);

  /// <summary>Test design 5: several steps, on one parameter, on several, and on two that name one variable.</summary>
  [TestCase("o[p++] = d[q++]; return 1;"), TestCase("return Pair(p++, p++);"), TestCase("return Pair(p++, ++q) + p;"), TestCase("return p++ * 100 + p++ * 10 + p--;"), TestCase("o[p++] = p++; return 1;")]
  public void SeveralSteps_RunInOrder(string body) => AgreesWithDotNet(G(body), 0, 1, 2);

  /// <summary>Test design 5: two parameters that name one variable.</summary>
  [Test]
  public void TwoNamesOfOneVariable_AreOne()
    => AgreesWithDotNet("static int Two(ref int a, ref int b, int[] o) { o[a++] = b++; return Pair(a++, --b); } static int G(byte[] d, ref int p, ref int q, int[] o) => Two(ref p, ref p, o);", 0, 1);

  /// <summary>Test design 6: what may stand around a step and in front of it.</summary>
  [TestCase("return (int)(uint)(p++);"), TestCase("return -p++;"), TestCase("return checked(p++ + 1);"), TestCase("return 7 + p++;"), TestCase("var x = 3; return x * 2 + d[x - 1 + p++];")]
  [TestCase("return p++ > 1 && q > 0 ? 1 : 2;"), TestCase("return p++ > 0 ? q : 9;"), TestCase("return p++ switch { 0 => 5, 1 => 6, _ => 7 };"), TestCase("return p++ is 0 or 2 ? 1 : 0;"), TestCase("var x = 5; x += d[p++]; return x;"), TestCase("var x = 5; x <<= p++; return x;")]
  [TestCase("return Math.Max(3, (int)d[p++]);"), TestCase("return new Box(p++).V;"), TestCase("var b = new Box(4); return b.Add(1, p++);"), TestCase("var b = new Box(4); b.V = d[p++]; return b.V;"), TestCase("Func<int, int> f = x => x + 1; return f(p++);")]
  [TestCase("int Local(int x) => x + 2; return Local(p++);"), TestCase("return Math.Min(p++, 4).CompareTo(2) + q;"), TestCase("_s = d[p++]; return 1;"), TestCase("var x = 1; int y; x = y = d[p++]; return x + y;")]
  public void Expression_AroundAStep(string body) => AgreesWithDotNet(G(body), 0, 1, 2);

  /// <summary>Test design 7: the C# written back compiles, holds no lambda and computes the same.</summary>
  [Test]
  public void WrittenBack_HoldsNoLambda() {
    var module = AgreesWithDotNet(G("o[p++] = d[q++]; return d[p++];"), 0);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Not.Contain("Func<"));
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 8: a step taken sometimes or again, and one behind what it could change or what could trap.</summary>
  [TestCase("return q > 0 ? p++ : 0;"), TestCase("return q > 0 && p++ > 0 ? 1 : 0;"), TestCase("while (p++ < 5) q++; return q;"), TestCase("do q++; while (p++ < 5); return q;"), TestCase("for (; p++ < 5;) q++; return q;")]
  [TestCase("return d[p++] | d[p++] << 8;"), TestCase("return p + p++;"), TestCase("return _s + p++;"), TestCase("return Pair(d[0], p++);"), TestCase("p += p++; return p;"), TestCase("o[p & 3] = q++; return 1;"), TestCase("o[p] += d[q++]; return 1;"), TestCase("o[p] = d[q++]; return 1;")]
  [TestCase("Span<int> s = o; s[1] = d[p++]; return 1;"), TestCase("return new Box(3).Add(1, p++);"), TestCase("return q switch { 1 => p++, _ => 0 };"), TestCase("return $\"{p++}\".Length;"), TestCase("return new[] { p++, 2 }.Length;")]
  public void OtherSteps_AreRefusedByName(string body) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(G(body)));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a step of a parameter passed by reference whose value is used"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>#3056, test design 1 to 3: a <c>for</c> that has a <c>continue</c> and steps a parameter passed by reference.</summary>
  [TestCase("for (var i = 0; i < 6; ++i, ++p) { if (i == 3) continue; q += p; } return q;"), TestCase("for (; p < 6; p++) { if (p == 3) continue; q += p; } return q;"), TestCase("for (; p < 6; p += 2) if (p == 2) continue; else q *= 3; return q;")]
  [TestCase("for (var i = 0; i < 6; p--, i++) { if (i < 2) continue; if (i == 4) { q++; continue; } if (i == 5) break; q += i; } return q;"), TestCase("for (; p < 6; p++) { q += p; continue; } return q;"), TestCase("for (; p < 6; p++) { if (p == 1) continue; return q; } return 9;")]
  [TestCase("for (var i = 0; i < 4; i++, p = i * 2) { switch (i) { case 1: continue; case 2: q += 5; break; default: q++; break; } q += p; } return q;"), TestCase("for (var i = 9; i < 5; p++) continue; return q;"), TestCase("for (; p < 6; p++, q += d[p & 7]) { if (p == 3) continue; o[p & 3]++; } return q;"), TestCase("for (var i = 0; i < 6; i += p++) { if (i == 3 || p > 5) { if (p > 9) break; continue; } q += i; } return q;")]
  public void ForWithContinue_StepsTheReference(string body) => AgreesWithDotNet(G(body), 0, 1, 2, 3);

  /// <summary>#3056, test design 4: a <c>continue</c> belongs to the loop around it, not to the one that steps the reference.</summary>
  [TestCase("for (; p < 6; p++) { for (var j = 0; j < 4; j++) { if (j == p) continue; q += j; } if (p == 2) continue; q *= 2; } return q;"), TestCase("for (; p < 6; p++) { foreach (var x in d) { if (x > p) continue; q += x; } } return q;")]
  [TestCase("for (var i = 0; i < 3; i++) { for (; p < i * 2; p++) { if (p == 1) continue; q += p; } if (i == 1) continue; q += 7; } return q;"), TestCase("for (; p < 6; p++) { for (; q < p; q++) { if (q == 2) continue; o[q & 3]++; } if (p == 4) continue; o[0] += 5; } return q;")]
  [TestCase("for (; p < 6; p++) { var j = 0; while (j < 3) { j++; if (j == 2) continue; q += j; } do { j--; if (j == 1) continue; q += j; } while (j > 0); } return q;")]
  public void InnerContinue_StepsItsOwnLoop(string body) => AgreesWithDotNet(G(body), 0, 1, 2, 3);

  /// <summary>#3056, test design 5: a step that traps does so after the <c>continue</c>, with the variables as they are then.</summary>
  [Test]
  public void CheckedStep_TrapsAfterTheContinue()
    => AgreesWithDotNet(G("p += int.MaxValue - 3; for (var i = 0; i < 6; i++, p = checked(p + 1)) { if (i == 1) continue; q += 10; } return q;"), 0, 1, 2, 3);

  /// <summary>A member read through <c>this</c> in a generic class, which has no place in the parameters of the closed method (#3055).</summary>
  [Test]
  public void ThisOfAGenericClass_IsNoParameterOfTheMethod() {
    const string source = "public sealed class Ring<T> { T[] _items; public Ring(int n) { this._items = new T[n]; } public int Count { get { return this._items.Length; } } public int Twice() { var c = this.Count; return c * 2; } } public static class Snippet { public static int F(int n) { var a = new Ring<long>(n); var b = new Ring<byte>(3); return a.Twice() + b.Twice(); } }";
    var call = new PrototypeCall("F", [2]);
    Assert.That(PrototypeFixture.InterpretedOutcome(PrototypeFixture.Import("Snippet.cs", source), call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)));
  }

  /// <summary>#3056, test design 6: the C# written back compiles and computes the same.</summary>
  [Test]
  public void ForWithContinue_WrittenBack() {
    var module = AgreesWithDotNet(G("for (var i = 0; i < 6; ++i, ++p) { if (i == 3) continue; q += p; } return q;"), 0);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>#3056, test design 7: a <c>continue</c> that leaves a <c>try</c> or a <c>using</c> runs what they end with before the step.</summary>
  [TestCase("for (; p < 6; p++) { try { if (p == 3) continue; q += p; } finally { q += p * 2; } } return q;"), TestCase("for (; p < 6; p++) { try { q += d[p]; } catch (Exception) { continue; } } return q;")]
  [TestCase("for (; p < 6; p++) { using (var m = new System.IO.MemoryStream()) { if (p == 3) continue; } } return q;"), TestCase("for (; p < 6; p++) { using var m = new System.IO.MemoryStream(); if (p == 3) continue; } return q;")]
  public void ContinueOutOfAProtectedBlock_IsRefusedByName(string body) => Refused(G(body), "a continue out of a try or using in a for that steps a parameter passed by reference");

  /// <summary>#3056, test design 7: the protected block around the loop, or closed before the <c>continue</c>, changes nothing.</summary>
  [TestCase("try { for (; p < 6; p++) { if (p == 3) continue; q += d[p]; } } finally { q++; } return q;"), TestCase("for (; p < 6; p++) { try { q += d[p]; } finally { q++; } if (p == 3) continue; q *= 2; } return q;")]
  public void ProtectedBlockElsewhere_IsNoObstacle(string body) => AgreesWithDotNet(G(body), 0, 1, 3);

  private static void Refused(string members, string reason) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(reason), string.Join("; ", result.Diagnostics));
  }

}
