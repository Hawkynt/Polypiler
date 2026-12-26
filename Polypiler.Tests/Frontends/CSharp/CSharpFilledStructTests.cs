using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Structs declared without a value that are filled field by field (#3668), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpFilledStructTests {

  private const string Types = "public struct P { public int X; public int Y; } public struct Q { public P A; public int Z; }";

  private static IrModule AgreesWithDotNet(string body) {
    var source = $"{Types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";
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

  private static int Defaults(IrModule module)
    => module.Functions.SelectMany(function => function.Body.Statements).OfType<IrDeclare>().Count(declare => declare.Initializer is IrStructDefault);

  [TestCase("P p; p.X = n; p.Y = 3; return p.X * p.Y;", TestName = "every field")]
  [TestCase("P p; p.X = n; return p.X;", TestName = "one field")]
  [TestCase("Q q; q.A.X = n; q.A.Y = 2; q.Z = 1; return q.A.X + q.A.Y + q.Z;", TestName = "a field of a field")]
  [TestCase("P p; if (n > 0) { p.X = n; p.Y = 1; } else { p = new P(); } return p.X + p.Y;", TestName = "in a branch")]
  public void Struct_FilledByItsFields_HasAValueFirst(string body) => Assert.That(Defaults(AgreesWithDotNet(body)), Is.EqualTo(1));

  [TestCase("P p; if (n > 0) p = new P { X = n }; else p = new P(); return p.X;", TestName = "assigned as a whole")]
  [TestCase("P p; P o = new P(); o.X = n; p = o; return p.X;", TestName = "beside another that is filled")]
  public void Struct_AssignedAsAWhole_IsDeclaredAlone(string body) => Assert.That(AgreesWithDotNet(body).Functions.Single(function => function.Name == "F").Body.Statements.OfType<IrDeclare>().First(declare => declare.Local.Name == "p").Initializer, Is.Null);

  /// <summary>A struct with an array has no default value in the IR, filled or not.</summary>
  [Test]
  public void Struct_WithAnArray_IsRefusedByName()
    => Assert.That(CSharpFrontend.Import("Snippet.cs", "public static class Snippet { struct P { public int[] A; public int Y; } public static int F(int n) { P p; p.Y = n; return p.Y; } }").Diagnostics[0].Message,
      Is.EqualTo("'the default value of P, which has a field of an array type' is not supported yet"));

}
