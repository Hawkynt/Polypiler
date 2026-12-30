using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>What an imported source computes, against the C# compiler's build of the same source.</summary>
internal static class CSharpSourceAgreement {

  /// <summary>Requires that <c>Snippet.F(int)</c>, interpreted and written back as C#, does what .NET does, for arguments from -1 to 8.</summary>
  /// <param name="source">The source, which declares the class <c>Snippet</c>.</param>
  /// <returns>The C# written back.</returns>
  public static string Require(string source) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var argument in new[] { -1, 0, 1, 2, 3, 4, 8 }) {
        var call = new PrototypeCall("F", [argument]);
        var expected = Outcome(built.Method("F"), call);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(expected), call.ToString());
        Assert.That(Outcome(written.Method("F"), call), Is.EqualTo(expected), $"{call} as written back\n{text}");
      }
    });
    return text;
  }

  /// <summary>What a compiled method does, with the exceptions of objects and collections as the traps they are.</summary>
  private static string Outcome(MethodInfo method, PrototypeCall call) {
    try {
      return SpanFixtures.Outcome(method, call);
    } catch (TargetInvocationException exception) when (TrapOf(exception.InnerException) is { } trap) {
      return PrototypeFixture.Trap(trap);
    }
  }

  private static IrTrap? TrapOf(Exception? thrown) => thrown switch {
    NullReferenceException => IrTrap.NullReference,
    KeyNotFoundException => IrTrap.KeyNotFound,
    InvalidOperationException => IrTrap.CollectionModified,
    _ => null
  };

  /// <summary>Requires that a source is refused as unsupported, with a text in the diagnostic.</summary>
  /// <param name="source">The source.</param>
  /// <param name="named">What the diagnostic names.</param>
  public static void RequireRefusal(string source, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.ToString())), Does.Contain(CSharpFrontend.Unsupported).And.Contain(named));
  }

}
