using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>&amp;</c>, <c>|</c> and <c>^</c> of truth values and their assignments (#3195), which evaluate both operands,
/// held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpTruthOperatorTests {

  private const string Members = "private static int _calls; private static bool _flag; private static bool G(bool v) { ++_calls; _flag = !_flag; return v; } private static bool Out(int n, out int k) { k = n + 5; return n > 0; }";

  private static string Source(string body)
    => $"#nullable disable\nusing System; public static class Snippet {{ public static int F(bool a, bool b, int n) {{ _calls = 0; _flag = a; var t = new int[] {{ 3, 0, 5 }}; var f = new bool[] {{ a, b, true }}; var x = 0.5 * n; var r = false; {body} return (r ? 1 : 0) + (a ? 2 : 0) + (f[0] ? 4 : 0) + (_flag ? 8 : 0) + 16 * _calls + 256 * n; }} {Members} }}";

  private static IrModule AgreesWithDotNet(string source) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    bool[] truths = [false, true];
    Assert.Multiple(() => {
      foreach (var (a, b, n) in truths.SelectMany(a => truths.SelectMany(b => new[] { -1, 0, 1, 2, 3 }.Select(n => (a, b, n))))) {
        var call = new PrototypeCall("F", [a, b, n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
      }
    });
    return module;
  }

  /// <summary>Test design 1: the three operators on every pair of values, and combined.</summary>
  [TestCase("r = a & b;"), TestCase("r = a | b;"), TestCase("r = a ^ b;"), TestCase("r = a ^ b ^ true;"), TestCase("r = !(a & b) | a & !b;"), TestCase("r = a & true; a = b | false;"), TestCase("if (a & b) r = true;"), TestCase("while (a & n < 3) { ++n; }")]
  public void Operator_GivesTheTruthValue(string body) => AgreesWithDotNet(Source(body));

  /// <summary>Test design 2: an operand that may trap or does something is evaluated whatever the other one is, in order.</summary>
  [TestCase("r = a & t[n] == 0;"), TestCase("r = a | t[n] == 0;"), TestCase("r = a ^ t[n] == 0;"), TestCase("r = a & 10 / n > 3;"), TestCase("r = b | checked(n + int.MaxValue) > 0;")]
  [TestCase("r = a & G(b);"), TestCase("r = a | G(b);"), TestCase("r = G(a) & b;"), TestCase("r = G(a) | G(b);"), TestCase("r = _flag & G(b);"), TestCase("r = _flag | G(b);"), TestCase("r = G(b) | _flag;"), TestCase("r = _flag ^ G(b);")]
  [TestCase("r = a & (a = b);"), TestCase("r = a | n++ > 1;"), TestCase("r = n > 1 | n++ > 1;"), TestCase("r = f[0] & f[n];"), TestCase("r = a & Out(n, out var k) & k > 5;"), TestCase("r = t[n] == 0 | t[0] == n;")]
  [TestCase("Func<bool> g = () => { a = !a; return b; }; r = a & g();"), TestCase("Func<bool> g = () => { a = !a; return b; }; r = a | g();"), TestCase("bool H() { a = !a; return b; } r = a & H();"), TestCase("bool H() { a = !a; return b; } a |= H();"), TestCase("Func<bool> g = () => { ++n; return b; }; r = n > 1 & g();")]
  [TestCase("r = !_flag & G(b);"), TestCase("r = (n > 1 && _flag) | G(b);"), TestCase("r = n is 1 or 2 & a;")]
  public void Operand_IsAlwaysEvaluated(string body) => AgreesWithDotNet(Source(body));

  /// <summary>Test design 3: the assignments, to a variable, an element and a field.</summary>
  [TestCase("r |= a;"), TestCase("a &= b;"), TestCase("a ^= b;"), TestCase("a |= t[n] == 0;"), TestCase("a &= G(b);"), TestCase("a &= n >= 1;"), TestCase("a |= x < 0.75;"), TestCase("var y = 0.5f * n; a &= y >= 0.5f;"), TestCase("f[0] |= b;"), TestCase("f[0] &= f[n];"), TestCase("f[n] ^= true;")]
  [TestCase("_flag |= b;"), TestCase("_flag &= G(b);"), TestCase("_flag |= G(b);"), TestCase("_flag ^= G(b);"), TestCase("f[n++] |= b; r = n == 2;"), TestCase("foreach (var v in t) r |= v == n;"), TestCase("a &= b & n > 0 || r;"), TestCase("r = a |= b;")]
  public void Assignment_CombinesTheTarget(string body) => AgreesWithDotNet(Source(body));

  /// <summary>Test design 4: an operand without an effect becomes the plain logical operator, so that no target counts truth values.</summary>
  [TestCase("r = a & b;"), TestCase("a &= n > 0;"), TestCase("r = a | !b;"), TestCase("a |= x < 1;"), TestCase("a &= G(b);"), TestCase("r = a & (n > 1 && b);")]
  public void PlainOperand_NeedsNoNumbers(string body) {
    var function = AgreesWithDotNet(Source(body)).Functions.Single(function => function.Name == "F");
    var logical = IrTree.Nodes(function.Body).OfType<IrBinary>().Where(binary => binary.Op is IrBinaryOp.And or IrBinaryOp.Or);
    Assert.That(logical, Is.Empty);
  }

  /// <summary>Test design 5: truth values that may be missing stay refused by name.</summary>
  [TestCase("bool? q = a; r = (q & b) == true;", "BitwiseAndExpression on bool? and bool?"), TestCase("bool? q = a; r = (q | b) == true;", "BitwiseOrExpression on bool? and bool?")]
  public void MissingTruthValue_IsRefusedByName(string body, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

}
