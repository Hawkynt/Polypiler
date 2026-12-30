using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The analyses of the passes over the legalized module (#157, step 5): kept per function from pass to
/// pass, dropped where a pass changed a function unless the pass preserved them, and checked against a
/// fresh computation with <see cref="OptimizerOptions.VerifyPreserved"/> - a preserved result that changed
/// is <c>PLY0354</c>.
/// </summary>
[TestFixture]
public sealed class PassAnalysesTests {

  private static readonly IrLocal _x = new("x", IrType.I32);

  private static IrFunction Function(string name, int statements)
    => new(name, true, IrType.I32, [_x], [], new IrBlock([.. Enumerable.Repeat<IrStmt>(new IrAssign(_x, new IrLocalRef(_x)), statements - 1), new IrReturn(new IrLocalRef(_x))]));

  private static IrModule Library(int statements = 2) => new("M", [Function("F", 1), Function("H", statements)]) { Implementations = [("H", "Library")] };

  /// <summary>An analysis that counts the statements of a body, and how often it was computed.</summary>
  private sealed class Counting {

    public Counting() => this.Key = new AnalysisKey<int>("statements", (function, _) => {
      ++this.Computed;
      return function.Body.Statements.Count;
    });

    public AnalysisKey<int> Key { get; }

    public int Computed { get; private set; }

  }

  /// <summary>A pass that asks for the analysis of <c>H</c> on every run and, on its first, replaces <c>H</c> by what <paramref name="change"/> makes of it.</summary>
  private sealed class Asking(Counting analysis, Func<IrFunction, IrFunction> change, PreservedAnalyses preserves) : IIrPass {

    private bool _changed;

    public string Id => "O9980";

    public string Name => "asking";

    public PreservedAnalyses Preserves => preserves;

    public int[] Answers { get; private set; } = [];

    public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied)
      => throw new InvalidOperationException("the pipeline runs a pass with its analyses");

    public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied, PassContext context) {
      var helper = module.Functions.Single(function => function.Name == "H");
      this.Answers = [.. this.Answers, context.Get(helper, analysis.Key)];
      if (this._changed)
        return module;

      this._changed = true;
      applied("H", "1");
      return module with { Functions = [.. module.Functions.Select(function => function == helper ? change(helper) : function)] };
    }

  }

  private static IrFunction Same(IrFunction function) => function with { Body = new IrBlock(function.Body.Statements) };

  private static IrFunction Longer(IrFunction function) => function with { Body = new IrBlock([new IrAssign(_x, new IrLocalRef(_x)), .. function.Body.Statements]) };

  private static OptimizationResult Run(IIrPass pass, bool verify = true) => new IrPassPipeline([pass]).Run(Library(), new OptimizerOptions { Verify = true, VerifyPreserved = verify });

  [Test]
  public void APreservedResult_IsKeptAcrossTheChange() {
    var analysis = new Counting();
    var pass = new Asking(analysis, Same, PreservedAnalyses.None.Preserve(analysis.Key));
    Run(pass);
    Assert.That(pass.Answers, Is.EqualTo(new[] { 2, 2 }));
    Assert.That(analysis.Computed, Is.EqualTo(2), "the first computation, and the fresh one that checked the preserved result");
    Assert.That(Run(new Asking(new Counting(), Same, PreservedAnalyses.None.Preserve(analysis.Key)), verify: false).Applications, Has.Count.EqualTo(1));
  }

  [Test]
  public void WithoutVerification_APreservedResultIsNotComputedAgain() {
    var analysis = new Counting();
    Run(new Asking(analysis, Same, PreservedAnalyses.None.Preserve(analysis.Key)), verify: false);
    Assert.That(analysis.Computed, Is.EqualTo(1));
  }

  /// <summary>Test design 16: a pass that preserves nothing makes the next question compute the result again.</summary>
  [Test]
  public void AResultNotPreserved_IsComputedAgain() {
    var analysis = new Counting();
    var pass = new Asking(analysis, Longer, PreservedAnalyses.None);
    Run(pass);
    Assert.That(pass.Answers, Is.EqualTo(new[] { 2, 3 }));
    Assert.That(analysis.Computed, Is.EqualTo(2));
  }

  /// <summary>Test design 27: a pass that declares a changed result preserved is caught.</summary>
  [Test]
  public void APassThatLiesAboutAPreservedResult_IsPLY0354() {
    var analysis = new Counting();
    var failure = Assert.Throws<PreservationException>(() => Run(new Asking(analysis, Longer, PreservedAnalyses.All)))!;
    Assert.That((failure.Pass, failure.Analysis, failure.Function), Is.EqualTo(("O9980", "statements", "H")));
    Assert.That(failure.Diagnostic.Code, Is.EqualTo("PLY0354"));
    Assert.That(failure.Diagnostic.Message, Is.EqualTo("pass 'O9980' declared analysis 'statements' preserved but changed its result in 'H'"));
    Assert.That(PreservationException.Descriptor.ExitCode, Is.EqualTo(Polypiler.Core.ExitCode.InternalError));
  }

  [Test]
  public void WithoutVerification_ALieIsNotCaught()
    => Assert.That(Run(new Asking(new Counting(), Longer, PreservedAnalyses.All), verify: false).Applications, Has.Count.EqualTo(1));

  /// <summary>A function the pass left alone keeps its results; one it removed loses its analyses.</summary>
  [Test]
  public void TheContext_FollowsTheFunctionsOfTheModule() {
    var analysis = new Counting();
    var context = new PassContext(verifyPreserved: true);
    var module = Library();
    var helper = module.Functions[1];
    Assert.That(context.Get(helper, analysis.Key), Is.EqualTo(2));
    var pass = new Asking(analysis, Same, PreservedAnalyses.None);
    context.Settle(pass, module);
    Assert.That((context.Get(helper, analysis.Key), analysis.Computed), Is.EqualTo((2, 1)), "unchanged: cached");
    context.Settle(pass, module with { Functions = [module.Functions[0]] });
    Assert.That((context.Get(helper, analysis.Key), analysis.Computed), Is.EqualTo((2, 2)), "removed, then asked again: a new manager");
    var longer = Longer(helper);
    Assert.That((context.Get(longer, analysis.Key), analysis.Computed), Is.EqualTo((3, 3)), "a version the context has not seen drops the cache");
    Assert.That(context.Analyses(longer).Function, Is.SameAs(longer));
  }

  /// <summary>A pass that asks for no analysis runs through the form without the context, as before.</summary>
  [Test]
  public void APassWithoutAnalyses_PreservesNothingAndRunsAsBefore() {
    IIrPass pass = new O0001ConstantFolding();
    Assert.That(pass.Preserves, Is.SameAs(PreservedAnalyses.None));
    var module = Library();
    Assert.That(pass.Run(module, _ => true, (_, _) => { }, new PassContext(false)), Is.SameAs(module));
  }

  [Test]
  public void TheArguments_AreChecked() {
    var context = new PassContext(false);
    Assert.That(() => context.Analyses(null!), Throws.ArgumentNullException);
    Assert.That(() => context.Get<int>(Library().Functions[0], null!), Throws.ArgumentNullException);
    Assert.That(() => context.Settle(null!, Library()), Throws.ArgumentNullException);
    Assert.That(() => context.Settle(new O0001ConstantFolding(), null!), Throws.ArgumentNullException);
    Assert.That(new OptimizerOptions().VerifyPreserved, Is.EqualTo(OptimizerOptions.DefaultVerify));
  }

}
