using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>=> throw e</c> as the body of what returns nothing (#3157): the exception, its message and what happened before,
/// against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpThrowBodyTests {

  private static string Source(string members, string body) => $$"""
    #nullable disable
    using System;
    using System.IO;
    public static class Snippet {
      static int _calls;
      static Exception Made(int n) { _calls += 3; return new InvalidOperationException("made " + n); }
      {{members}}
      public static string F(int n) {
        _calls = 0;
        try { {{body}} } catch (InvalidDataException e) { return "data " + e.Message + _calls; } catch (Exception e) { return e.Message + _calls; }
        return "none" + _calls;
      }
    }
    """;

  private static IrModule AgreesWithDotNet(string members, string body) {
    var source = Source(members, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in new[] { -1, 0, 1, 2 }) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1 and 2: each member that returns nothing and only throws.</summary>
  [TestCase("static void T(int n) => throw new InvalidDataException($\"bad {n}\");", "if (n > 0) T(n);", TestName = "ThrowBody a method")]
  [TestCase("static void T(int n) => throw Made(n);", "if (n > 0) T(n);", TestName = "ThrowBody the exception of a call")]
  [TestCase("static void T(int n) => throw new ArgumentOutOfRangeException(nameof(n));", "if (n > 0) T(n);", TestName = "ThrowBody an argument exception")]
  [TestCase("", "void T() => throw new InvalidOperationException(\"local \" + n); if (n > 0) T();", TestName = "ThrowBody a local function")]
  [TestCase("", "Action t = () => throw new InvalidOperationException(\"lambda \" + n); if (n > 0) t();", TestName = "ThrowBody a lambda")]
  [TestCase("", "Action<int> t = k => throw Made(k); if (n > 0) t(n);", TestName = "ThrowBody a lambda with a parameter")]
  [TestCase("private abstract class B { public abstract void T(int n); } private sealed class C : B { public override void T(int n) => throw new InvalidOperationException(\"c\" + n); }", "B b = new C(); if (n > 0) b.T(n);", TestName = "ThrowBody an override")]
  [TestCase("private sealed class C { public C(int n) => throw new InvalidOperationException(\"new \" + n); }", "if (n > 0) new C(n);", TestName = "ThrowBody a constructor")]
  [TestCase("private sealed class C { public int V { get => 1; set => throw new InvalidOperationException(\"set \" + value); } }", "var c = new C(); if (n > 0) c.V = n;", TestName = "ThrowBody a setter")]
  public void Body_ThrowsAsInDotNet(string members, string body) => AgreesWithDotNet(members, body);

  /// <summary>Test design 3: a member that returns a value and one with a choice are what they were.</summary>
  [TestCase("static int T(int n) => throw Made(n);", "if (n > 0) _calls += T(n);")]
  [TestCase("static int T(int n) => n > 1 ? throw Made(n) : n;", "_calls += T(n);")]
  public void Value_ThrowsAsBefore(string members, string body) => AgreesWithDotNet(members, body);

  /// <summary>Test design 1: the body is one throw, and the C# written back compiles and throws the same.</summary>
  [Test]
  public void Body_IsOneThrow() {
    var module = AgreesWithDotNet("static void T(int n) => throw new InvalidDataException($\"bad {n}\");", "if (n > 0) T(n);");
    Assert.That(module.Functions.Single(function => function.Name == "T").Body.Statements.Single(), Is.TypeOf<IrThrow>());
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

}
