using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin.Support;

/// <summary>Kotlin snippets with a function <c>f</c> of one Int, and what the program <c>kotlinc</c> 2.4.21 builds of each gives for its arguments.</summary>
internal static class KotlinOutcomes {

  /// <summary>One case for each argument of each snippet.</summary>
  public static IEnumerable<TestCaseData> Cases(IEnumerable<(string Name, string Source, (int Argument, string Value)[] Outcomes)> snippets)
    => snippets.SelectMany(snippet => snippet.Outcomes.Select(outcome
      => new TestCaseData(snippet.Source, outcome.Argument, outcome.Value).SetArgDisplayNames(snippet.Name, $"{outcome.Argument}")));

  /// <summary>The module of a snippet, or the diagnostics as an exception.</summary>
  public static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  /// <summary>The C# of a snippet.</summary>
  public static string CSharp(string source) => LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;

  /// <summary>Checks a snippet's outcome in the interpreter and in its C#, which compiles without a warning.</summary>
  public static void Check(string source, int argument, string expected) {
    var text = CSharp(source);
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [argument])), Is.EqualTo(expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [argument]), Is.EqualTo(expected), text);
    });
  }

}
