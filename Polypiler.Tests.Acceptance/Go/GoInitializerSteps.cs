using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>be-go-module-init.feature</c> (#2888, #3095), <c>be-go-names.feature</c> (#3096, #3199, #3200),
/// <c>be-go-integral-floats.feature</c> (#3097), <c>be-go-list-stores.feature</c> (#3102, #3414) <c>be-go-append-loops.feature</c> (#3103),
/// <c>be-go-wrapping.feature</c> (#3106), <c>be-go-joined-appends.feature</c> (#3107), <c>be-go-decided-conditions.feature</c>
/// (#3113, #3114, #3294), <c>be-go-float-counters.feature</c> (#3121, #3135), <c>be-go-whole-bounds.feature</c> (#3908, #3909, #3910, #3919) and <c>be-go-word-numbers.feature</c> (#3605) in <c>tests/features/lang/go</c>: the module translated as <c>translate</c> does it, vetted, built and run by the pinned go, its values the published or
/// written-out ones and the interpreter's.
/// </summary>
[Binding, Scope(Feature = "Go backend: the module initializer"), Scope(Feature = "Go backend: names"), Scope(Feature = "Go backend: writes inside a list"), Scope(Feature = "Go backend: loops that append an array"), Scope(Feature = "Go backend: bit operations on the type they end in"), Scope(Feature = "Go backend: appends that follow each other"), Scope(Feature = "Go backend: conditions the types decide"), Scope(Feature = "Go backend: whole-number arithmetic"), Scope(Feature = "Go backend: counters of loops"), Scope(Feature = "Go backend: whole numbers below bounds, through lengths and behind checks"), Scope(Feature = "Go backend: indexes a test proves whole"), Scope(Feature = "Go backend: functions that are one operator"), Scope(Feature = "Go backend: numbers that are words")]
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
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [Given("^a global that holds half of a surrogate pair$")]
  public void HalfAPair() {
    var global = new IrGlobal("Half", IrType.String, new IrStrConst("\uD800"));
    this._module = new IrModule("M", [new IrFunction("Get", true, IrType.String, [], [], new IrBlock([new IrReturn(new IrGlobalRef(global))]))]) { Globals = [global] };
  }

  /// <summary>The first value of a global that a constant decides (#3294): no frontend known leaves one.</summary>
  [Given("^a module whose global is 5 by a constant condition and whose \"f\" adds its argument to it, reads it and takes the argument off again$")]
  public void ADecidedGlobal() {
    var size = new IrGlobal("size", IrType.I32, new IrConditional(new IrConst(IrType.Bool, 1), new IrConst(IrType.I32, 5), new IrConst(IrType.I32, 6)));
    var (n, sum) = (new IrLocal("n", IrType.I32), new IrLocal("sum", IrType.I32));
    IrGlobalAssign Step(IrBinaryOp op) => new(size, new IrBinary(op, new IrGlobalRef(size), new IrLocalRef(n)));
    var body = new IrBlock([Step(IrBinaryOp.Add), new IrDeclare(sum, new IrGlobalRef(size)), Step(IrBinaryOp.Subtract), new IrReturn(new IrLocalRef(sum))]);
    this._module = new IrModule("M", [new IrFunction("f", true, IrType.I32, [n], [sum], body)]) { Globals = [size] };
  }

  [When("^it is checked for Go$")]
  public void Check() => this._translation = GoFixtures.Translate(this._module!);

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._translation!.Problems, Has.Some.Contains(code));

  [When("^it is translated to Go$")]
  public void Translate() => this.Translate(GoProfile.Default.ToString());

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  private string Text => string.Join("\n", this._translation!.Files!.Where(file => file.Path.EndsWith(".go", StringComparison.Ordinal)).Select(file => file.Content));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void DoesNotContain(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  /// <summary>The calls the compiler reports as inlined (#3958).</summary>
  [Then("^the go compiler inlines the calls of \"(.*)\"$")]
  public void Inlines(string function) => Assert.That(this.Inlined(), Does.Contain(function));

  [Then("^the go compiler does not inline the calls of \"(.*)\"$")]
  public void DoesNotInline(string function) {
    Assert.That(this.Text, Does.Contain($"return {function}("));
    Assert.That(this.Inlined(), Is.Not.Empty.And.No.Member(function));
  }

  private IReadOnlyList<string> Inlined() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Inlined(this._translation!.Files!);
  }

  [Then("^\"(.*)\" of nothing is (\\d+)$")]
  public void Gives(string function, string value) => this.Runs([new(function, [])], [value]);

  [Then("^\"(.*)\" of (-?\\d+) is (-?\\d+) and of (-?\\d+) is (-?\\d+)$")]
  public void Gives(string function, int first, string firstValue, int second, string secondValue)
    => this.Runs([new(function, [first]), new(function, [second])], [firstValue, secondValue]);

  /// <summary>The panic of Go's own test of the index, where the interpreter traps for the overflow in front of it (#3461).</summary>
  [Then("^\"(.*)\" of (\\d+) panics with \"(.*)\"$")]
  public void Panics(string function, int argument, string message) {
    var call = new PrototypeCall(function, [argument]);
    Assert.That(PrototypeFixture.InterpretedOutcome(this._module!, call), Does.StartWith("trap: "), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, [call]), Is.EqualTo(new[] { "trap: " + message }), "go");
  }

  private void Runs(IReadOnlyList<PrototypeCall> calls, IReadOnlyList<string> values) {
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), "go");
  }

}
