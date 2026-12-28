using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The reads of globals whose value has to be copied (#3938). Perl puts a variable of a list on its stack as an alias, so that
    /// <c>add($g, swap())</c> hands <c>add</c> what <c>swap</c> left in <c>$g</c>; the IR reads an operand before the next one runs.
    /// </summary>
    private readonly HashSet<IrGlobalRef> _copiedReads = new(ReferenceEqualityComparer.Instance);

    /// <summary>Finds the reads of globals that an operand evaluated after them may write.</summary>
    private void FindCopiedReads(IrModule module) {
      if (module.Globals.Count == 0)
        return;

      var effects = IrEffectQuery.Of(module);
      foreach (var function in module.Functions) {
        foreach (var statement in IrClosures.Within(function.Body))
          this.CopyReads(IrTree.Expressions(statement), effects);

        foreach (var expression in IrTree.Nodes(function.Body))
          this.CopyReads(IrTree.Operands(expression), effects);
      }
    }

    private void CopyReads(IReadOnlyList<IrExpr> operands, IrEffectTable effects) {
      for (var at = 0; at < operands.Count - 1; ++at)
        foreach (var read in Aliased(operands[at])) {
          var place = new IrPlace(IrPlaceKind.Global, read.Global.Name);
          if (operands.Skip(at + 1).Select(effects.Expression).Any(later => later.WritesEverything || later.Writes.Contains(place)))
            this._copiedReads.Add(read);
        }
    }

    /// <summary>The globals an operand may give as themselves rather than as a new value: one alone, or as the result of a choice or a change of type.</summary>
    private static IEnumerable<IrGlobalRef> Aliased(IrExpr operand) => operand switch {
      IrGlobalRef read => [read],
      IrConditional choice => Aliased(choice.WhenTrue).Concat(Aliased(choice.WhenFalse)),
      IrCoalesce choice => Aliased(choice.Value).Concat(Aliased(choice.Fallback)),
      IrConvert conversion => Aliased(conversion.Operand),
      IrSome some => Aliased(some.Value),
      IrUnwrap unwrap => Aliased(unwrap.Value),
      IrCast cast => Aliased(cast.Value),
      IrAsCast cast => Aliased(cast.Value),
      _ => []
    };

    /// <summary>A global as it is read: the variable, or a copy of its value where an operand after it may write it.</summary>
    private string ReadGlobal(IrGlobalRef read) {
      var name = "$" + this._globalNames[read.Global];
      return this._copiedReads.Contains(read) ? $"(do {{ my $_g = {name} }})" : name;
    }

  }

}
