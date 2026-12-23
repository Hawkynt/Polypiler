using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.DataFlow.Verification;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-dir-verifier.feature</c> (#130): DIR functions given as text or as a
/// fixture, verified by <see cref="DirVerifier"/>, and the fixture's LLVM IR twin given to <c>opt</c>.
/// </summary>
[Binding, Scope(Feature = "The DIR verifier")]
public sealed class DirVerifierSteps {

  private readonly List<DirFunction> _functions = [];
  private readonly DirVerifierRuleRegistry _rules = new();
  private string _folder = "";
  private DirVerification? _verification;

  /// <summary>One function of a fixture file, whose folder the LLVM step reads its twin from.</summary>
  [Given("^the DIR text of the function \"(\\w+)\" from (\\S+)$")]
  public void Fixture(string name, string file) {
    var path = Path.Combine(PrototypeFixture.RepositoryRoot, file);
    this._folder = Path.GetDirectoryName(path)!;
    var function = DirText.Parse(File.ReadAllText(path));
    Assert.That(function.Name, Is.EqualTo(name));
    this._functions.Add(function);
  }

  /// <summary>The text, given as a block.</summary>
  [Given("^the DIR text$")]
  public void Text(string text) => this._functions.Add(DirText.Parse(text));

  /// <summary>A function whose first instruction is the operation, followed by one other.</summary>
  [Given("^the DIR text of a function with one " + StepText.Quoted + "$")]
  public void FunctionWith(string operation)
    => this._functions.Add(DirText.Parse($"fn f(a: i32, b: i32) -> i32 {{\nentry:\n  q = {operation} a, b\n  r = add.i32 q, 1\n  return r\n}}"));

  /// <summary>A rule the registry resolves for the operation and its type, which reports every instruction it checks.</summary>
  [Given("^a rule " + StepText.Quoted + " registered for " + StepText.Quoted + " that reports PLY4100 on every use$")]
  public void Rule(string id, string operation) {
    var (name, type) = (operation[..operation.IndexOf('.', StringComparison.Ordinal)], operation[(operation.IndexOf('.', StringComparison.Ordinal) + 1)..]);
    var rule = new Reporting(id, DirSyntax.Operations[name], DirSyntax.ParseType(type)!);
    this._rules.AddResolver(candidate => candidate == rule.Operation ? rule : null);
  }

  /// <summary>Verifies every function given, against the signatures of all of them.</summary>
  [When("^it is verified$")]
  public void Verify()
    => this._verification = DirVerifier.Verify(this._functions, DirModuleContext.Of(new DirModule("m", this._functions), this._rules));

  /// <summary>The verifier found nothing.</summary>
  [Then("^no diagnostic is reported$")]
  public void Nothing() => Assert.That(this._verification!.Diagnostics, Is.Empty);

  /// <summary>The only diagnostic has the code and the message.</summary>
  [Then("^(PLY\\d{4}) is reported: " + StepText.Quoted + "$")]
  public void ReportedWith(string code, string message)
    => Assert.That(this._verification!.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { (code, message) }));

  /// <summary>The only diagnostic names the edge, its block and the two counts.</summary>
  [Then("^(PLY\\d{4}) is reported for edge (\\d+) of block (\\w+): (\\d+) arguments?, (\\d+) parameters?$")]
  public void ReportedForEdge(string code, int edge, string block, int arguments, int parameters) {
    var diagnostic = this._verification!.Diagnostics.Single();
    Assert.That(diagnostic.Code, Is.EqualTo(code));
    Assert.That(diagnostic.Message, Does.StartWith($"DIR 'f': edge {edge} of block {block} to block ")
      .And.EndWith($" passes {arguments} argument{(arguments == 1 ? "" : "s")}, the target has {parameters} parameter{(parameters == 1 ? "" : "s")}"));
  }

  /// <summary>One diagnostic of the code, at the first instruction: the one the rule's operation is.</summary>
  [Then("^exactly one (PLY\\d{4}) names the rule's instruction$")]
  public void OneNamesTheInstruction(string code) {
    var diagnostics = this._verification!.Diagnostics.Where(diagnostic => diagnostic.Code == code).ToList();
    Assert.That(diagnostics, Has.Count.EqualTo(1));
    Assert.That(diagnostics[0].Message, Does.StartWith("DIR 'f' block entry instruction 0: "));
  }

  /// <summary>
  /// LLVM's verifier accepts the twin of the fixture. The job of the native layer installs the whole of
  /// LLVM on Linux only; on macOS and Windows it extracts tools that do not include opt.
  /// </summary>
  [Then("^opt -passes=verify accepts (\\S+)$")]
  public void OptAccepts(string file) {
    if (!OperatingSystem.IsLinux())
      Assert.Ignore("opt is installed by the native layer on Linux only");
    new RequiresToolchainAttribute("llvm").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (exit, error) = Opt(Path.Combine(this._folder, file));
    Assert.That(exit, Is.Zero, error);
  }

  private static (int Exit, string Error) Opt(string path) {
    var start = new ProcessStartInfo("opt", ["-passes=verify", "-disable-output", path]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, error.Result);
  }

  /// <summary>A rule that reports every instruction of its operation and type.</summary>
  private sealed class Reporting(string id, DirOperation operation, Core.IR.IrType type) : IDirVerifierRule {

    public string Id => id;

    public DirOperation Operation => operation;

    public void Check(DirRuleContext context) {
      if (context.Instruction.Type == type)
        context.ReportIllTyped($"'{id}' refuses the operation");
    }

  }

}
