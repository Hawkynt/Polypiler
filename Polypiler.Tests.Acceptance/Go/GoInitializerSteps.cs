using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-module-init.feature</c> (#2888): the module translated
/// as <c>translate</c> does it, vetted, built and run by the pinned go, its values the published or
/// written-out ones and the interpreter's.
/// </summary>
[Binding, Scope(Feature = "Go backend: the module initializer")]
public sealed class GoInitializerSteps {

  /// <summary>The CRC-32 table of RFC 1952 section 8, computed by a function that takes and gives nothing.</summary>
  private const string Crc = """
    public static class Crc {
      static uint[] table = new uint[256];
      static void fill() {
        for (var i = 0; i < 256; i++) {
          var c = (uint)i;
          for (var k = 0; k < 8; k++)
            c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
          table[i] = c;
        }
      }
      public static uint At(int i) => table[i];
    }
    """;

  private IrModule? _module;
  private GoTranslation? _translation;

  [Given("^a module whose initializer fills a CRC-32 table in a loop$")]
  public void TheCrcTable() => this._module = PrototypeFixture.Import("Crc.cs", Crc) with { Initializer = "fill" };

  [Given("^the C# source \"(.*)\"$")]
  public void TheCSharpSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheJavaScriptSource(string source) {
    var imported = JavaScriptFrontend.Import("module.js", source);
    this._module = imported.Module;
    Assert.That(this._module?.Initializer, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [When("^it is translated to Go$")]
  public void Translate() {
    this._translation = GoFixtures.Translate(this._module!);
    Assert.That(this._translation.Problems, Is.Empty);
  }

  private string Text => string.Join("\n", this._translation!.Files!.Where(file => file.Path.EndsWith(".go", StringComparison.Ordinal)).Select(file => file.Content));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void DoesNotContain(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^\"(.*)\" of nothing is (\\d+)$")]
  public void Gives(string function, string value) => this.Runs([new(function, [])], [value]);

  [Then("^\"(.*)\" of (\\d+) is (\\d+) and of (\\d+) is (\\d+)$")]
  public void Gives(string function, int first, string firstValue, int second, string secondValue)
    => this.Runs([new(function, [first]), new(function, [second])], [firstValue, secondValue]);

  private void Runs(IReadOnlyList<PrototypeCall> calls, IReadOnlyList<string> values) {
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), "go");
  }

}
