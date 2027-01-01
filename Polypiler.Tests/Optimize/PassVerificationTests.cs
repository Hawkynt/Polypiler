using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// Verification after a rewrite (#157, step 3): only the functions a rule or pass changed are checked
/// again, and a function the verifier rejects is the internal error <c>PLY0353</c> naming the pass and
/// the function.
/// </summary>
[TestFixture]
public sealed class PassVerificationTests {

  private static readonly IrLocal _x = new("x", IrType.I32);

  private static IrExpr X => new IrLocalRef(_x);

  private static IrFunction Function(string name, IrExpr result) => new(name, true, IrType.I32, [_x], [], new IrBlock([new IrReturn(result)]));

  /// <summary>A function that returns a local nobody declared: the verifier rejects it.</summary>
  private static IrFunction Broken(string name) => Function(name, new IrLocalRef(new IrLocal("stranger", IrType.I32)));

  /// <summary>Reads a stranger instead of <c>x</c>.</summary>
  private sealed class Breaking() : IrRule("O9002", "read a stranger") {

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      replacement = expression is IrLocalRef { Local.Name: "x" } ? new IrLocalRef(new IrLocal("stranger", IrType.I32)) : null;
      return replacement is not null;
    }

  }

  /// <summary>Gives <c>x</c> the type <c>i64</c>.</summary>
  private sealed class Retyping() : IrRule("O9003", "change a type") {

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      replacement = expression is IrLocalRef { Local.Name: "x" } local ? new IrConvert(IrType.I64, local) : null;
      return replacement is not null;
    }

  }

  /// <summary>Wraps <c>x</c> in a conversion to <c>i32</c>, once: a valid change.</summary>
  private sealed class Wrapping() : IrRule("O9001", "wrap x") {

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      replacement = expression is IrLocalRef { Local.Name: "x" } ? new IrConvert(IrType.I32, expression) : null;
      return replacement is not null;
    }

  }

  private static OptimizationResult Rules(IrModule module, IrRule rule) => Optimizer.Run(module, new OptimizerOptions { Rules = new RuleTable([rule]), Verify = true, PassLimit = 1 });

  [Test]
  public void ARuleThatBreaksAFunction_IsTheErrorOfThatRuleAndFunction() {
    var failure = Assert.Throws<PassVerificationException>(() => Rules(new("M", [Function("F", X)]), new Breaking()))!;
    Assert.That((failure.Pass, failure.Function), Is.EqualTo(("O9002", "F")));
    Assert.That(failure.Message, Does.StartWith("pass 'O9002' produced invalid IR in 'F': ").And.Contains("stranger"));
    Assert.That(failure.Problems, Is.Not.Empty);
  }

  [Test]
  public void ARuleThatChangesATypeIsRefused_AsInvalidIr() {
    var failure = Assert.Throws<PassVerificationException>(() => Rules(new("M", [Function("F", X)]), new Retyping()))!;
    Assert.That(failure.Problems, Is.EqualTo(new[] { "an expression of the type i32 replaced by one of the type i64" }));
  }

  /// <summary>Test design 34: a function no rule changed is not checked again, though the verifier would reject it.</summary>
  [Test]
  public void AFunctionNoRuleChanged_IsNotCheckedAgain() {
    var module = new IrModule("M", [Function("F", X), Broken("G")]);
    Assert.That(IrVerifier.Verify(module), Is.Not.Empty, "the whole module is invalid");
    var result = Rules(module, new Wrapping());
    Assert.That(result.Applications.Select(application => application.Function), Is.EqualTo(new[] { "F" }));
  }

  [Test]
  public void TheVerifierOfSomeFunctions_ChecksOnlyTheirBodies() {
    var module = new IrModule("M", [Function("F", X), Broken("G")]);
    Assert.That(IrVerifier.Verify(module, new HashSet<string> { "F" }), Is.Empty);
    Assert.That(IrVerifier.Verify(module, new HashSet<string> { "G" }), Is.Not.Empty);
    Assert.That(IrVerifier.Verify(module, null), Has.Count.EqualTo(IrVerifier.Verify(module).Count));
    Assert.That(IrVerifier.Verify(module, new HashSet<string>()), Is.Empty);
  }

  /// <summary>A pass over the legalized module that replaces one function, or adds one.</summary>
  private sealed class Replacing(string id, Func<IrModule, IrModule> change) : IIrPass {

    public string Id => id;

    public string Name => "replacing";

    public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) {
      var after = change(module);
      if (!ReferenceEquals(after, module))
        applied("H", "1");
      return after;
    }

  }

  private static IrModule Library(params IrFunction[] more) => new("M", [Function("F", X), Function("H", X), .. more]) { Implementations = [("H", "Library")] };

  private static OptimizationResult Passes(IrModule module, Func<IrModule, IrModule> change)
    => new IrPassPipeline([new Replacing("O9990", change)]).Run(module, new OptimizerOptions { Verify = true });

  [Test]
  public void APassThatBreaksAFunction_IsTheErrorOfThatPassAndFunction() {
    var failure = Assert.Throws<PassVerificationException>(() => Passes(Library(), module => module with { Functions = [module.Functions[0], Broken("H")] }))!;
    Assert.That((failure.Pass, failure.Function), Is.EqualTo(("O9990", "H")));
  }

  [Test]
  public void APassThatMakesABrokenFunction_IsTheErrorOfThatFunction() {
    var failure = Assert.Throws<PassVerificationException>(() => Passes(Library(), module => module.Functions.Count > 2 ? module : module with { Functions = [.. module.Functions, Broken("Made")] }))!;
    Assert.That(failure.Function, Is.EqualTo("Made"));
  }

  /// <summary>A pass that changes two functions, the first well: the failure names the second.</summary>
  [Test]
  public void APassThatChangesTwoFunctions_NamesTheOneItBroke() {
    var failure = Assert.Throws<PassVerificationException>(() => Passes(Library(), module => module.Functions.Count > 2 ? module
      : module with { Functions = [.. module.Functions.Select(function => function.Name == "H" ? function with { Body = new IrBlock(function.Body.Statements) } : function), Broken("Made")] }))!;
    Assert.That(failure.Function, Is.EqualTo("Made"));
  }

  [Test]
  public void APassThatLeavesABrokenFunctionAlone_IsNoError() {
    var made = false;
    var result = Passes(Library(Broken("G")), module => {
      if (made)
        return module;

      made = true;
      return module with { Functions = [.. module.Functions.Select(function => function.Name == "H" ? function with { Body = new IrBlock(function.Body.Statements) } : function)] };
    });
    Assert.That(result.Applications, Has.Count.EqualTo(1));
  }

  /// <summary><c>translate</c> reports the failure as <c>PLY0353</c> with the internal-error exit code, and the stage gives nothing.</summary>
  [Test]
  public void Translate_ReportsAFailedVerificationAsPLY0353() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var context = new CliContext(output, error, "", DiagnosticsFormat.Text, false, Directory.GetCurrentDirectory());
    Assert.That(TranslateCommand.Checked<int>(() => throw new PassVerificationException("O0001", "F", ["first", "second"]), context, out _), Is.False);
    Assert.That(error.ToString().TrimEnd(), Is.EqualTo("polypiler: error PLY0353: pass 'O0001' produced invalid IR in 'F': first; second"));
    Assert.That(PassVerificationException.Descriptor.ExitCode, Is.EqualTo(ExitCode.InternalError));
    Assert.That(TranslateCommand.Checked(() => 7, context, out var value) && value == 7, Is.True);
  }

}
