using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Assignments to a discard (#2963): what the imported module computes against the C# compiler's build of
/// the same source, what is left of a value that does nothing, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpDiscardTests {

  private const string Types = "public sealed class Node { public int V; public Node() { Snippet.Next(); } } public struct P { public int X; }";

  private const string Members = "private static readonly int[] Table = [1, 2, 3]; private const int Known = 4; private static int _at; public static int Next() => ++_at; private static void Quiet() => _ = Next();";

  private static string Snippet(string members) => $"#nullable disable\nusing System;\n{Types} public static class Snippet {{ {Members} {members} }}";

  /// <summary>The module of a method <c>F(int k)</c> with this body, held against the C# compiler's build for each argument.</summary>
  private static IrFunction AgreesWithDotNet(string body, params int[] arguments) {
    var source = Snippet($"public static int F(int k) {{ _at = 0; {body} return _at * 100 + k; }}");
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in arguments) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module.Functions.Single(function => function.Name == "F");
  }

  private static int Evaluations(IrFunction function) => function.Body.Statements.OfType<IrExprStmt>().Count();

  /// <summary>Test design 1, 3 and 4: a value that does something is evaluated once, in its place, and traps as it would if it were stored.</summary>
  [TestCase("_ = Next();", 7)]
  [TestCase("_ = Next(); k += _at; _ = Next();", 7)]
  [TestCase("_ = Next() + Next();", 7)]
  [TestCase("_ = k > 0 ? Next() : 5;", 0, 1)]
  [TestCase("_ = k++;", 7)]
  [TestCase("_ = new Node();", 7)]
  [TestCase("_ = new byte[k];", 0, 2, -1)]
  [TestCase("_ = Table[k];", 0, 2, 3, -1)]
  [TestCase("int[] a = null; if (k > 0) a = new int[1]; _ = a.Length;", 0, 1)]
  [TestCase("_ = 5 / k;", 0, 1)]
  [TestCase("_ = checked(k + 1);", int.MaxValue - 1, int.MaxValue)]
  public void Value_IsEvaluatedOnce(string body, params int[] arguments) => Assert.That(Evaluations(AgreesWithDotNet(body, arguments)), Is.GreaterThan(0));

  /// <summary>Test design 3: the entries of an object initializer are stored, in their order.</summary>
  [Test]
  public void Initializer_IsRun() => AgreesWithDotNet("_ = new Node { V = Next() };", 7);

  /// <summary>Test design 2 and 4: a value that does nothing leaves nothing of the line.</summary>
  [TestCase("_ = k;"), TestCase("_ = _at;"), TestCase("_ = Known;"), TestCase("_ = \"text\";"), TestCase("_ = Table;"), TestCase("_ = Snippet.Table;")]
  [TestCase("_ = unchecked(k + 1);"), TestCase("P p = new P(); _ = p.X;"), TestCase("_ = (long)k;"), TestCase("byte[] a = null; _ = a;")]
  public void Value_ThatDoesNothing_LeavesNothing(string body) => Assert.That(Evaluations(AgreesWithDotNet(body, 7, int.MaxValue)), Is.Zero);

  /// <summary>Test design 2: a parameter passed by reference is not read for nothing.</summary>
  [Test]
  public void ReferenceParameter_LeavesNothing() {
    var module = PrototypeFixture.Import("Snippet.cs", Snippet("public static int F(ref int k) { _ = k; return k; }"));
    Assert.That(module.Functions.Single(function => function.Name == "F").Body.Statements, Has.Count.EqualTo(1));
  }

  /// <summary>Test design 5: the other places an assignment stands in.</summary>
  [TestCase("var i = 0; for (_ = Next(); i < 3; ++i, _ = Next()) k += i;")]
  [TestCase("for (var i = 0; i < 3; ++i, _ = i) k += i;")]
  [TestCase("Action a = () => _ = Next(); a(); a();")]
  [TestCase("Quiet();")]
  [TestCase("_ = Math.DivRem(k, 3, out var r); k += r;")]
  public void Discard_StandsWhereAnAssignmentDoes(string body) => AgreesWithDotNet(body, 7);

  /// <summary>Test design 6: a variable of that name is assigned.</summary>
  [TestCase("int _ = 1; _ = k + 1; k = _;")]
  [TestCase("k = Under(k);")]
  public void VariableOfThatName_IsAssigned(string body) {
    var source = Snippet($"static int Under(int _) {{ _ = _ + 5; return _; }} public static int F(int k) {{ {body} return k; }}");
    var call = new PrototypeCall("F", [7]);
    Assert.That(PrototypeFixture.InterpretedOutcome(PrototypeFixture.Import("Snippet.cs", source), call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)));
  }

  /// <summary>Test design 7: a value outside the subset, and an assignment whose own value is used.</summary>
  [TestCase("_ = (k, (int?)k);", "a tuple with an element of the type i32?")]
  [TestCase("k = _ = Next();", "SimpleAssignmentExpression")]
  public void OtherForms_AreRefusedByName(string body, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet($"public static void F(int k) {{ {body} }}"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named)), string.Join("; ", result.Diagnostics));
  }

}
