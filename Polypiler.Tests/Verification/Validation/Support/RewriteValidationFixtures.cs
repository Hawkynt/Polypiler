using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Verification.Validation.Support;

/// <summary>What the tests and the scenarios of translation validation (#2240) share: a wrong test rule, a pass over every function, translate in process.</summary>
public static class RewriteValidationFixtures {

  /// <summary>A module of one snippet of C#.</summary>
  public static IrModule Snippet(string methods) => PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods));

  /// <summary>Runs one pass with a validator.</summary>
  public static OptimizationResult Pipeline(IrModule module, IIrPass pass, IRewriteValidator validator)
    => new IrPassPipeline([pass]).Run(module, new OptimizerOptions { ValidateRewrites = validator });

  /// <summary>A fixture as translate makes C# of it: the rules, legalization, the pass pipeline and the emitter.</summary>
  public static (string Text, IReadOnlyList<RewriteValidation> Validations) Translate(string fixture, IRewriteValidator? validator) {
    var profile = CSharpProfile.Parse("net10.0", null);
    var rules = Optimizer.Run(PrototypeFixture.Imported(fixture), new OptimizerOptions { Prover = new SmtRecognitionProver(), ValidateRewrites = validator });
    var lowered = CSharpEmitter.Legalize(rules.Module, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    var passes = IrPassPipeline.Default.Run(lowered, new OptimizerOptions { ValidateRewrites = validator });
    var text = CSharpEmitter.Emit(passes.Module, profile, FloatMode.Accurate, "Demo", null, TargetPassOptions.Default).Files.Single().Content;
    return (text, [.. rules.Validations, .. passes.Validations]);
  }

  /// <summary>A pass that looks at every function, as the pipeline lets only the helpers of a library be looked at by most.</summary>
  public sealed class EveryFunction(IIrPass pass) : IIrPass {

    public string Id => pass.Id;

    public string Name => pass.Name;

    public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) => pass.Run(module, _ => true, applied);

  }

  /// <summary>A wrong test rule: a signed division by two becomes a shift, which rounds a negative odd number the other way.</summary>
  public sealed class HalvingByShift : IIrPass {

    public string Id => "T0001";

    public string Name => "halving by a shift (wrong)";

    public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) => module with {
      Functions = [.. module.Functions.Select(function => {
        var changed = false;
        var body = Block(function.Body, ref changed);
        if (!changed)
          return function;

        applied(function.Name, "1");
        return function with { Body = body };
      })]
    };

    private static IrBlock Block(IrBlock block, ref bool changed) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        var expressions = IrTree.Expressions(statement).Select(Halve).ToList();
        var inner = false;
        var blocks = IrTree.Blocks(statement).Select(nested => Block(nested, ref inner)).ToList();
        var same = !inner && expressions.Zip(IrTree.Expressions(statement)).All(pair => IrShape.Same(pair.First, pair.Second));
        changed |= !same;
        statements.Add(same ? statement : statement is IrBlock ? blocks[0] : IrTree.With(statement, expressions, blocks));
      }

      return new IrBlock(statements);
    }

    private static IrExpr Halve(IrExpr expression) => IrShape.Map(expression, node => node is IrBinary { Op: IrBinaryOp.Divide, Right: IrConst { Value: 2 } } division && division.Type.IsSigned
      ? new IrBinary(IrBinaryOp.ShiftRight, division.Left, new IrConst(division.Right.Type, 1)) : null);

  }

}
