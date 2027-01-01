using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Patterns that list classes and interfaces (#4818), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpTypePatternTests {

  private static string Source(string body) => $$"""
    using System;
    public interface IMark { int Mark(); }
    public class Node { public int Value; }
    public class Leaf : Node { }
    public sealed class Twig : Leaf, IMark { public int Mark() => 3; }
    public sealed class Root : Node, IMark { public int Mark() => 4; }
    public sealed class Holder { public Node Held; }
    public static class Snippet {
      private static int _calls;
      private static Node Item(int n) { ++_calls; return n switch { 0 => null, 1 => new Node(), 2 => new Leaf(), 3 => new Twig(), _ => new Root() }; }
      private static int Thrown(int n) => n switch { 0 => throw new FormatException("a"), 1 => throw new InvalidOperationException("b"), 2 => throw new OverflowException("c"), 3 => throw new ArgumentException("d"), _ => n };
      public static int F(int n) { _calls = 0; {{body}} }
    }
    """;

  private static IrModule AgreesWithDotNet(string body) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var n in Enumerable.Range(0, 6)) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1 to 3: the classes of a list, each of them, none of them and a missing object.</summary>
  [TestCase("Leaf or Root"), TestCase("Twig or Root"), TestCase("Twig or Root or Leaf"), TestCase("IMark or Leaf"), TestCase("global::Leaf or Root")]
  [TestCase("not (Leaf or Root)"), TestCase("not Leaf"), TestCase("not (not Leaf)"), TestCase("not (Leaf)"), TestCase("(Leaf)")]
  [TestCase("Leaf and not Twig"), TestCase("Leaf and IMark"), TestCase("not Leaf and not Root"), TestCase("Root or (Leaf and not IMark)"), TestCase("not ((Leaf and IMark) or Root)")]
  public void Pattern_HoldsForTheClassesOfDotNet(string pattern)
    => AgreesWithDotNet($"var x = Item(n); return x is {pattern} ? 1 : 2;");

  /// <summary>Test design 1: a filter that lists the classes it takes, and the handler behind it.</summary>
  [TestCase("e is FormatException or OverflowException"), TestCase("e is FormatException or OverflowException or InvalidOperationException")]
  [TestCase("e is not (FormatException or OverflowException)"), TestCase("e is System.ArgumentException or System.FormatException")]
  [TestCase("n > 0 && e is FormatException or OverflowException"), TestCase("e is ArithmeticException and not OverflowException"), TestCase("e is ArithmeticException and not DivideByZeroException")]
  public void Filter_TakesTheExceptionsOfDotNet(string filter)
    => AgreesWithDotNet($"try {{ return Thrown(n); }} catch (Exception e) when ({filter}) {{ return 100 + n; }} catch (Exception) {{ return 200 + n; }}");

  /// <summary>Test design 4: an operand that does something, or is more than a variable, is evaluated once, wherever it stands.</summary>
  [TestCase("return (Item(n) is Leaf or Root ? 10 : 20) + _calls;", 1)]
  [TestCase("return (Item(n) is not (Twig or Root or Leaf) ? 10 : 20) + _calls;", 1)]
  [TestCase("return (Item(n) is not Leaf ? 10 : 20) + _calls;", 0)]
  [TestCase("return (n > 2 && Item(n) is Leaf or Root ? 10 : 20) + _calls;", 1)]
  [TestCase("var h = new Holder { Held = Item(n) }; var r = 0; for (var i = 0; i < 2; ++i) { r += h.Held is Twig or Root ? 1 : 5; h.Held = Item(n + i); } return r * 10 + _calls;", 1)]
  [TestCase("var x = Item(n); return x is Leaf or Root ? 1 : 2;", 0)]
  public void Operand_IsEvaluatedOnce(string body, int copies) {
    var module = AgreesWithDotNet(body);
    Assert.That(module.Functions.Single(function => function.Name == "F").Locals.Count(local => local.Name.StartsWith("$t", StringComparison.Ordinal)), Is.EqualTo(copies));
  }

  /// <summary>Test design 5: what is no list of classes stays refused by name.</summary>
  [TestCase("return n is int or 3 ? 1 : 0;", "TypePattern")]
  [TestCase("try { return Thrown(n); } catch (Exception e) when (e is SystemException or FormatException) { return 1; }", "a pattern on Exception")]
  [TestCase("return Item(n) is Leaf or null ? 1 : 0;", "a pattern on Node")]
  [TestCase("return Item(n) is Leaf or { Value: 3 } ? 1 : 0;", "RecursivePattern")]
  public void OtherForms_AreRefusedByName(string body, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith("PLY1002").And.Some.Contains(named));
  }

  /// <summary>A name in front of <c>or</c> is an error of the compiler, not a refusal.</summary>
  [Test]
  public void ANameInFrontOfOr_IsAnErrorOfTheCompiler()
    => Assert.That(CSharpFrontend.Import("Snippet.cs", Source("return Item(n) is Leaf x or Root ? 1 : 0;")).Diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo("PLY1000"));

}
