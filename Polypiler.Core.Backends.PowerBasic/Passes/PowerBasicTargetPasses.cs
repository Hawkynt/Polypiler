using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>The target passes of the PowerBASIC backend, in the order they run.</summary>
public static class PowerBasicTargetPasses {

  /// <summary>The pipeline the emitter runs between building the tree and printing it.</summary>
  public static TargetPipeline<PbModule, PowerBasicProfile> Pipeline { get; } = new([new PowerBasicUnusedDeclarations()]);

}

/// <summary>
/// O0501, unused declaration removal in PowerBASIC: a helper - of the backend, the initializer or
/// copied in from the libraries - that nothing outside itself names any more is removed. It runs until
/// nothing changes, so a helper only a removed helper called goes as well. A procedure of the module's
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
      var unused = body.OfType<PbProcedure>().FirstOrDefault(helper => helper.IsHelper
        && !body.Where(other => !ReferenceEquals(other, helper)).SelectMany(Names).Contains(helper.Name, StringComparer.OrdinalIgnoreCase));
      if (unused is null)
        break;

      applied($"removed the helper {unused.Name}, which nothing calls");
      body.Remove(unused);
    }

    return body.Count == tree.Declarations.Count ? tree : tree with { Declarations = body };
  }

  /// <summary>Every name a declaration mentions: the names it calls, reads and assigns.</summary>
  /// <param name="declaration">The declaration.</param>
  /// <returns>The names, with their suffixes.</returns>
  public static IEnumerable<string> Names(PbDeclaration declaration) => declaration switch {
    PbProcedure procedure => procedure.Body.SelectMany(Names),
    PbMain main => main.Body.SelectMany(Names),
    _ => []
  };

  private static IEnumerable<string> Names(PbStatement statement) => statement switch {
    PbAssign assign => Names(assign.Target).Concat(Names(assign.Value)),
    PbCallStatement call => call.Arguments.SelectMany(Names).Prepend(call.Name),
    PbIf conditional => conditional.Branches.SelectMany(branch => Names(branch.Condition).Concat(branch.Body.SelectMany(Names))).Concat((conditional.Else ?? []).SelectMany(Names)),
    PbSelect select => Names(select.Value).Concat(select.Cases.SelectMany(section => section.Clauses.SelectMany(clause => Names(clause.Value)).Concat(section.Body.SelectMany(Names)))).Concat((select.Else ?? []).SelectMany(Names)),
    PbDoLoop loop => (loop.Pre is { } pre ? Names(pre.Condition) : []).Concat(loop.Body.SelectMany(Names)).Concat(loop.Post is { } post ? Names(post.Condition) : []),
    PbReDim redim => Names(redim.Target).Concat(Names(redim.Bounds.Lower)).Concat(Names(redim.Bounds.Upper)),
    PbShift shift => Names(shift.Target).Concat(Names(shift.Count)),
    PbError error => Names(error.Number),
    PbPrint print => Names(print.Value),
    PbRead read => Names(read.Target),
    _ => []
  };

  private static IEnumerable<string> Names(PbExpression expression) => expression switch {
    PbName name => [name.Name],
    PbArrayArgument array => [array.Name],
    PbMember member => Names(member.Target),
    PbCall call => Names(call.Target).Concat(call.Arguments.SelectMany(Names)),
    PbUnary unary => Names(unary.Operand),
    PbBinary binary => Names(binary.Left).Concat(Names(binary.Right)),
    _ => []
  };

}
