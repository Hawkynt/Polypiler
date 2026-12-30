using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Holds the import of a snippet, and the C# written back from it, against the C# compiler's build of the snippet.</summary>
internal static class CSharpAgreement {

  private static readonly int[] _around = [-1, 0, 1, 2, 3, 9];

  private static string Source(string types, string members) => $"using System; using System.Collections.Generic; {types} public static class Snippet {{ {members} }}";

  /// <summary>Checks that <c>F(int)</c> has the outcome .NET gives for each argument, small ones around zero where none is named.</summary>
  public static IrModule AgreesWithDotNet(string types, string members, params int[] arguments) {
    var source = Source(types, members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in arguments.Length > 0 ? arguments : _around) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back\n{text}");
      }
    });
    return module;
  }

  /// <summary>Checks that a snippet is refused with <c>PLY1002</c> naming a construct.</summary>
  public static void IsRefused(string types, string members, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", Source(types, members));
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

}
