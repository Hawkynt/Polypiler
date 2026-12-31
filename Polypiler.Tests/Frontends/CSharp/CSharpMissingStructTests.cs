using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>New structs given to a place of their nullable type or converted to another (#4231), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpMissingStructTests {

  private const string Types = "public struct P { public int X; public int Y; } public readonly struct Q { public int X { get; init; } } "
    + "public struct W { public int V; public static implicit operator W(P p) => new W { V = p.X * 3 }; } public sealed class C { public P? At; } ";

  private const string Next = "static int s_n; static int Next() => ++s_n;";

  private static IrModule AgreesWithDotNet(string body) {
    var source = $"{Types} public static class Snippet {{ {(body.Contains("Next()") ? Next : "")} public static int F(int n) {{ {(body.Contains("Next()") ? "s_n = n;" : "")} {body} }} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static int Declared(IrModule module)
    => module.Functions.Single(function => function.Name == "F").Body.Statements.OfType<IrDeclare>().Count();

  /// <summary>Test design 1: every place an object initializer of a struct is lowered for.</summary>
  [TestCase("P? p = new P { X = n }; return p.Value.X;", 1, TestName = "a declaration")]
  [TestCase("P? p = new P { X = n, Y = 2 }; return p.Value.X * p.Value.Y;", 1, TestName = "every field")]
  [TestCase("P? p = new P { }; return p.HasValue ? p.Value.X + 1 : 9;", 1, TestName = "no field")]
  [TestCase("P? p = null; if (n > 0) p = new P { X = n }; return p.HasValue ? p.Value.X : -1;", 1, TestName = "an assignment")]
  [TestCase("P? p = new P { Y = n, X = 1 }; return p.Value.X * 10 + p.Value.Y;", 2, TestName = "entries in another order through a variable")]
  [TestCase("Q? p = new Q { X = n }; return p.Value.X;", 1, TestName = "a read-only field")]
  [TestCase("P? p = new() { X = n }; return p.Value.X;", 1, TestName = "a creation without its type")]
  [TestCase("var c = new C(); c.At = new P { X = n }; return c.At.Value.X;", 1, TestName = "a field of an object")]
  [TestCase("var c = new C { At = new P { X = n } }; return c.At.Value.X;", 1, TestName = "an entry of an object initializer")]
  public void Struct_OfANullableType_IsMadeWhereItStands(string body, int variables) => Assert.That(Declared(AgreesWithDotNet(body)), Is.EqualTo(variables));

  /// <summary>Test design 2: entries that run something, evaluated in the order they are written.</summary>
  [TestCase("P? p = new P { X = Next(), Y = Next() }; return p.Value.X * 10 + p.Value.Y;", 1, TestName = "in the order of the fields")]
  [TestCase("P? p = new P { Y = Next(), X = Next() }; return p.Value.X * 10 + p.Value.Y;", 2, TestName = "in another order through a variable")]
  public void Entries_AreEvaluatedInTheirOrder(string body, int variables) => Assert.That(Declared(AgreesWithDotNet(body)), Is.EqualTo(variables));

  /// <summary>Test design 3: a result, a static field and an operator the compiler inserts.</summary>
  [TestCase("var g = G(n); return g.HasValue ? g.Value.X : -1; static P? G(int m) { if (m < 0) return null; return new P { X = m }; }", TestName = "a result")]
  [TestCase("W w = new P { X = n }; return w.V;", TestName = "an operator in a declaration")]
  [TestCase("W w = new W(); w = new P { X = n, Y = 1 }; return w.V;", TestName = "an operator in an assignment")]
  [TestCase("P p = new P { X = n }; P? q = p; p.X = 7; return q.Value.X * 10 + p.X;", TestName = "a copy, not the variable")]
  public void Struct_ConvertedOnItsWay_HasTheTypeOfThePlace(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 4: a record compares its fields, and a struct that may be missing is no field of one, nor of a struct.</summary>
  [TestCase("public record struct R(int A); public sealed record Item(int Id, R? At);", "a field of the type R? in a record, which compares it")]
  [TestCase("public record struct R(int A); public sealed record Item { public R? At { get; init; } }", "a field of the type R? in a record, which compares it")]
  [TestCase("public record struct R(int A); public record struct Item(int Id, R? At);", "a field of the type R? of a struct")]
  [TestCase("public struct R { public int A; } public struct Item { public R? At; }", "a field of the type R? of a struct")]
  public void Field_OfAStructThatMayBeMissing_IsRefusedByName(string types, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", types + " public static class Snippet { public static int F(int n) => n; }");
    Assert.Multiple(() => {
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code).Distinct(), Is.EqualTo(new[] { "PLY1002" }));
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo($"'{named}' is not supported yet"));
    });
  }

  /// <summary>The class beside the record: a plain class holds a struct that may be missing.</summary>
  [Test]
  public void Field_OfAPlainClass_HoldsAStructThatMayBeMissing() => AgreesWithDotNet("var c = new C(); var before = c.At.HasValue ? 1 : 0; c.At = new P { Y = n }; return before * 100 + c.At.Value.Y;");

}
