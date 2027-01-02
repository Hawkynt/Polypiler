using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The steps of <c>tests/features/lang/rs/be-rs-variants.feature</c> (#4757): a JavaScript function called with a value of
/// any kind, translated and built by <c>rustc</c>, beside the same source run by node.
/// </summary>
[Binding, Scope(Feature = "Rust holds a value whose kind is known when the program runs")]
public sealed class RustVariantSteps : IDisposable {

  private static readonly string[] _values = ["a", "2.5", "null", "undefined"];

  private const string Source = """
    /** @returns {int32} */
    export function find(v) { if (v === "a") return 1; if (v === 2.5) return 2; return 0; }
    function pick(k) { if (k === 0) return "a"; if (k === 1) return 2.5; if (k === 2) return null; return undefined; }
    /** @param {int32} k @returns {int32} */
    export function called(k) { return find(pick(k)); }
    """;

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-rust-variants-").FullName;
  private IrModule? _module;
  private string[] _problems = [];
  private string _rust = "";
  private string _node = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the JavaScript function \"find\\(v\\)\" that gives 1 where v is the string \"a\", 2 where it is the number 2.5 and 0 otherwise$")]
  public void TheFunction() {
    var result = JavaScriptFrontend.Import("find.mjs", Source);
    this._module = result.Module ?? throw new AssertionException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(this._module.Functions.Single(function => function.Name == "find").Parameters[0].Type, Is.EqualTo(IrType.Variant));
  }

  [Given("^a module that makes a variant of the tag (\\w+)$")]
  public void TheModule(string tag) {
    var kind = Enum.Parse<IrVariantTag>(tag);
    var held = RustVariantCases.L("held", IrVariants.PayloadType(kind)!);
    this._module = new IrModule("M", [RustVariantCases.Function("Made", true, IrType.Variant, [held], new IrReturn(new IrVariantOf(kind, RustVariantCases.R(held))))]);
  }

  [When("^it is translated to Rust$")]
  public void Translated() => this._problems = [.. RustCrates.Check(this._module!).Select(problem => problem.ToString())];

  [When("^it is translated to Rust and called with \"(.*)\"$")]
  public async Task Called(string value) {
    var number = Array.IndexOf(_values, value);
    this._rust = (await RustRun.OutcomesAsync(this._module!, [new PrototypeCall("called", [number])], OverflowChecks.Panic))[0];
    File.WriteAllText(Path.Combine(this._folder, "find.mjs"), Source);
    File.WriteAllText(Path.Combine(this._folder, "run.mjs"), $"import {{ called }} from \"./find.mjs\";\nconsole.log(called({number}));\n");
    var (exitCode, output) = Toolchain.RunNode(this._folder, "run.mjs");
    Assert.That(exitCode, Is.Zero, output);
    this._node = output.Trim();
  }

  [Then("^it gives (\\d+), as node does$")]
  public void Gives(string result) => Assert.That((this._rust, this._node), Is.EqualTo((result, result)));

  [Then("^it is refused with (PLY\\d+) naming the tag (\\w+)$")]
  public void Refused(string code, string tag) => Assert.That(this._problems, Has.Some.Contains(code).And.Some.Contains($"the tag {tag}'"));

}
