using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Steps in the conditions of <c>while</c> and <c>do</c> and in the arms of a returned <c>?:</c> (#3099): what the
/// imported module computes, the cursors included, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpLoopStepTests {

  /// <summary><c>P</c> and <c>Q</c> stand for two cursors: fields of <c>this</c>, or parameters passed by reference.</summary>
  private static string Source(string body, bool isField) {
    var text = isField ? body.Replace("P", "this._p").Replace("Q", "_q") : body.Replace("P", "p").Replace("Q", "q");
    return $$"""
      using System;
      public static class Snippet {
        private sealed class Coder {
          public int _p; public int _q = 1; public int[] O = new int[4];
          private static int Three() => 3;
          {{(isField ? $"public int G(byte[] d) {{ var o = this.O; var s = 0; o[3] = s; {text} }}" : "")}}
        }
        private static int Three() => 3;
        {{(isField ? "" : $"private static int G(byte[] d, int[] o, ref int p, ref int q) {{ var s = 0; o[3] = s; {text} }}")}}
        public static string F(int k) {
          var c = new Coder(); c._p = k; var p = k; var q = 1; var r = -1;
          try { var d = new byte[] { 3, 1, 4, 1, 5, 9, 2, 0, 6 }; r = {{(isField ? "c.G(d)" : "G(d, c.O, ref p, ref q)")}}; } catch (InvalidOperationException) { r = -2; } catch (Exception) { r = -3; }
          return r + " " + c._p + " " + c._q + " " + p + " " + q + " " + c.O[0] + " " + c.O[1] + " " + c.O[2] + " " + c.O[3];
        }
      }
      """;
  }

  private static void AgreesWithDotNet(string body) {
    foreach (var isField in new[] { true, false }) {
      var source = Source(body, isField);
      var module = PrototypeFixture.Import("Snippet.cs", source);
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      var built = GeneratedCSharp.Compile(source, false);
      foreach (var start in new[] { -1, 0, 1, 2, 5, 8, 9 }) {
        var call = new PrototypeCall("F", [start]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), $"{call} {isField}");
      }
    }
  }

  /// <summary>Test design 1, 3 and 4: a step at the start of every pass, also of the one that ends the loop.</summary>
  [TestCase("while (P++ < 5) s += P; return s;"), TestCase("while (++P < 5) s += P; return s;"), TestCase("while (P-- > 0) s += P; return s;"), TestCase("while (--P > 0) s += P; return s;"), TestCase("while (d[P++] != 0) s++; return s;"), TestCase("while (P++ < 6 && s < 9) s += 4; return s;")]
  [TestCase("while (P++ + Q++ < 8) s += Q; return s;"), TestCase("while (P++ < 6) { if (P == 2) continue; if (P == 5) break; s += P; } return s;"), TestCase("while (P++ < 6) { if (P == 4) return 7; s += P; } return s;"), TestCase("while (P++ < 6) { var j = 0; while (Q++ < 4) { if (j++ == 1) continue; o[j & 3] += Q; } Q = 0; } return s;")]
  [TestCase("while (P++ < 6) { switch (P) { case 2: continue; case 3: s += 5; break; default: s++; break; } s *= 2; } return s;"), TestCase("while (P++ < 6) { try { if (P == 3) continue; s += P; } finally { Q++; } } return s;")]
  public void While_StepsBeforeEveryPass(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 2 to 4: a prefix step at the end of every pass, not taken by a <c>break</c>.</summary>
  [TestCase("do s += 3; while (--P > 0); return s;"), TestCase("do { s += P; } while (++P < 7); return s;"), TestCase("do s++; while ((--P) > 0 && s < 4); return s;"), TestCase("do s++; while (d[++P] != 0); return s;"), TestCase("do s++; while (2 + --P > Q); return s;"), TestCase("do s++; while (!(--P <= 0)); return s;")]
  [TestCase("do { s += P; if (s > 9) break; } while (++P < 7); return s;"), TestCase("do { if (P == 2) continue; if (P == 5) { Q++; continue; } s += P; } while (++P < 7); return s;"), TestCase("do { if (P == 3) return 7; s += P; continue; } while (++P < 7); return s;")]
  [TestCase("do { switch (P) { case 2: continue; case 3: s += 5; break; default: s++; break; } s *= 2; } while (++P < 7); return s;"), TestCase("do { var j = 0; do { if (++j == 2) continue; o[j & 3] += Q; } while (++Q < 5); Q = 0; } while (++P < 7); return s;"), TestCase("do { try { s += P; } finally { Q++; } } while (++P < 7); return s;")]
  [TestCase("do { for (var i = 0; i < 4; i++) { if (i == 1) continue; s += i; } } while (++P < 7); return s;")]
  public void DoWhile_StepsAfterEveryPass(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: a step that traps, before the condition is known.</summary>
  [TestCase("P = int.MaxValue - 3 + (P & 3); checked { while (P++ != 4) s++; } return s;"), TestCase("P = int.MaxValue - 3 + (P & 3); checked { do s++; while (++P != 4); } return s;")]
  public void CheckedStep_Traps(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 5: only the chosen arm takes its step.</summary>
  [TestCase("return P < d.Length ? d[P++] : -1;"), TestCase("return P < 5 ? 4 : d[P++];"), TestCase("return P < 2 ? P++ : --Q;"), TestCase("return P < 2 ? P++ : P < 6 ? (P == 5 ? d[P--] : 8) : Q++;"), TestCase("return P < 8 ? d[P++] : throw new InvalidOperationException();")]
  [TestCase("return P > 8 ? throw new InvalidOperationException() : (d[P++] + 1);"), TestCase("return P++ < 3 ? d[P++] : Q++;"), TestCase("return Q > 5 ? 1 : d[P++];")]
  public void ReturnedChoice_TakesTheStepOfItsArm(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 5: an arm is converted to the type of its choice, that to the one of the choice around it, and that to the one of the method.</summary>
  [TestCase("long", "p < 2 ? d[p++] : -1"), TestCase("int", "p < 2 ? d[p++] : (byte)7"), TestCase("double", "(p < 2 ? d[p++] : 9)"), TestCase("double", "p < 1 ? 0.5f : p < 2 ? 16777217L + p++ : 3L"), TestCase("int?", "p < 1 ? d[p++] : p < 2 ? null : 5")]
  public void Arm_IsConverted(string type, string choice) {
    var source = $"public static class Snippet {{ private static {type} Next(byte[] d, ref int p) => {choice}; public static string F(int k) {{ var d = new byte[] {{ 200, 100 }}; var r = Next(d, ref k); return (r == 16777216 ? \"rounded\" : r > 100 ? \"more\" : r == 100 ? \"100\" : \"less\") + k; }} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var start in new[] { 0, 1, 2 }) {
      var call = new PrototypeCall("F", [start]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)));
    }
  }

  /// <summary>Test design 6.</summary>
  [TestCase("do s++; while (P-- > 0); return s;", "a step of a"), TestCase("do s++; while (--P > --Q); return s;", "a step of a"), TestCase("do s++; while (--P > Three()); return s;", "a step of a"), TestCase("do s++; while (s < 9 && --P > 0); return s;", "a step of a"), TestCase("do s++; while (--P > (s = 3)); return s;", "a step of a")]
  [TestCase("while (d[P++] > Q++) s++; return s;", "a step of a"), TestCase("while (s < 9 && P++ < 5) s++; return s;", "a step of a"), TestCase("for (; P++ < 5;) s++; return s;", "a step of a"), TestCase("var x = s < 1 ? P++ : 2; return x;", "a step of a"), TestCase("return s < 1 ? P++ : 2 + (s > 3 ? P++ : 1);", "a step of a")]
  [TestCase("do { try { if (P == 2) continue; s++; } finally { Q++; } } while (++P < 7); return s;", "a continue out of a try or using in a do whose condition takes a step")]
  public void WhatIsLeftOut_IsRefusedByName(string body, string what) {
    foreach (var isField in new[] { true, false })
      Assert.That(CSharpFrontend.Import("Snippet.cs", Source(body, isField)).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(what), $"{isField}");
  }

}
