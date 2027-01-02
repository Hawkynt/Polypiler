using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>The target passes of the PowerBASIC backend, in the order they run.</summary>
public static class PowerBasicTargetPasses {

  /// <summary>The pipeline the emitter runs between building the tree and printing it.</summary>
  public static TargetPipeline<PbModule, PowerBasicProfile> Pipeline { get; } = new([new PowerBasicUnusedDeclarations()]);

  /// <summary>
  /// O0503, region release (#3815): a procedure whose allocations all die with its call marks the top
  /// of every pool, store and the table of sequences it reaches when it starts and sets them back before each exit.
  /// The writer does it while it builds the tree, from <see cref="Polypiler.Core.IR.AllocationEscape"/>,
  /// so it is no pass of the pipeline; <c>--disable-opt O0503</c> switches it off.
  /// </summary>
  public static PassEntry RegionRelease { get; } = new("O0503", "region release", PassStage.Target, PassKind.Optional);

}

/// <summary>
/// O0501, unused declaration removal in PowerBASIC: a helper - a procedure of the backend, the
/// initializer or copied in from the libraries, or a type of the backend - that nothing outside itself
/// names any more is removed. It runs until nothing changes, so a helper only a removed helper called,
/// or a type only a removed helper declared variables of, goes as well. A declaration of the module's
/// own is never removed. Names are compared without case, as PowerBASIC compares them.
/// </summary>
public sealed class PowerBasicUnusedDeclarations : ITargetPass<PbModule, PowerBasicProfile> {

  /// <inheritdoc/>
  public string Id => "O0501";

  /// <inheritdoc/>
  public string Name => "unused declaration removal";

  /// <inheritdoc/>
  public PbModule Run(PbModule tree, PowerBasicProfile profile, Action<string> applied) {
    ArgumentNullException.ThrowIfNull(tree);
    ArgumentNullException.ThrowIfNull(applied);
    var body = tree.Declarations.ToList();
    while (true) {
      var unused = body.FirstOrDefault(helper => HelperName(helper) is { } name
        && !body.Where(other => !ReferenceEquals(other, helper)).SelectMany(Names).Contains(name, StringComparer.OrdinalIgnoreCase));
      if (unused is null)
        break;

      applied(unused is PbRecord ? $"removed the helper type {HelperName(unused)}, which nothing declares" : $"removed the helper {HelperName(unused)}, which nothing calls");
      body.Remove(unused);
    }

    return body.Count == tree.Declarations.Count ? tree : tree with { Declarations = body };
  }

  /// <summary>The name of a declaration the pass may remove: a helper's; <see langword="null"/> for any other.</summary>
  private static string? HelperName(PbDeclaration declaration) => declaration switch {
    PbProcedure { IsHelper: true } procedure => procedure.Name,
    PbRecord { IsHelper: true } record => record.Name,
    _ => null
  };

  /// <summary>Every name a declaration mentions: the names it calls, reads and assigns, and the types it declares variables, parameters and fields of.</summary>
  /// <param name="declaration">The declaration.</param>
  /// <returns>The names, with their suffixes.</returns>
  public static IEnumerable<string> Names(PbDeclaration declaration) => declaration switch {
    PbProcedure procedure => procedure.Parameters.Select(parameter => parameter.Type.Name).Concat(procedure.Body.SelectMany(Names)),
    PbMain main => main.Body.SelectMany(Names),
    PbRecord record => record.Fields.Select(field => field.Type.Name),
    PbShared shared => [shared.Variable.Type.Name],
    _ => []
  };

  private static IEnumerable<string> Names(PbStatement statement) => statement switch {
    PbLocal local => local.Variables.Select(variable => variable.Type.Name),
    PbAssign assign => Names(assign.Target).Concat(Names(assign.Value)),
    PbCallStatement call => call.Arguments.SelectMany(Names).Prepend(call.Name),
    PbIf conditional => conditional.Branches.SelectMany(branch => Names(branch.Condition).Concat(branch.Body.SelectMany(Names))).Concat((conditional.Else ?? []).SelectMany(Names)),
    PbSelect select => Names(select.Value).Concat(select.Cases.SelectMany(section => section.Clauses.SelectMany(clause => Names(clause.Value)).Concat(section.Body.SelectMany(Names)))).Concat((select.Else ?? []).SelectMany(Names)),
    PbDoLoop loop => (loop.Pre is { } pre ? Names(pre.Condition) : []).Concat(loop.Body.SelectMany(Names)).Concat(loop.Post is { } post ? Names(post.Condition) : []),
    PbReDim redim => Names(redim.Target).Concat(Names(redim.Bounds.Lower)).Concat(Names(redim.Bounds.Upper)),
    PbShift shift => Names(shift.Target).Concat(Names(shift.Count)),
    PbError error => Names(error.Number),
    PbPrint print => Names(print.Value),
    PbRandomize randomize => Names(randomize.Seed),
    PbRead read => Names(read.Target),
    _ => []
  };

  /// <summary>Every name an expression mentions: the variables it reads and the functions it calls.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The names, with their suffixes.</returns>
  public static IEnumerable<string> Names(PbExpression expression) => expression switch {
    PbName name => [name.Name],
    PbArrayArgument array => [array.Name],
    PbMember member => Names(member.Target),
    PbCall call => Names(call.Target).Concat(call.Arguments.SelectMany(Names)),
    PbUnary unary => Names(unary.Operand),
    PbBinary binary => Names(binary.Left).Concat(Names(binary.Right)),
    _ => []
  };

}
