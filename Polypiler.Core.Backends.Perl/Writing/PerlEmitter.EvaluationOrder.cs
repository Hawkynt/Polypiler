using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  // Perl puts a variable, an element and a field on its stack as an alias, not as its value: `$k + do { $k = 5; $k }` adds 5
  // twice, and `add($a->[0], swap())` hands `add` what `swap` left in the element. The IR reads an operand before the next one
  // runs, so an operand one behind it may write is copied first: `(do { my $_h = $k })` (#3938, #3042, #3021).
  private sealed partial class Writer {

    /// <summary>The operands whose value is copied, as an operand behind them may write what they name.</summary>
    private readonly HashSet<IrExpr> _held = new(ReferenceEqualityComparer.Instance);

    private PerlWrites _writes = null!;

    /// <summary>Finds the operands that have to be copied, in every function of the module and in the first values of its globals.</summary>
    private void FindHeldOperands(IrModule module) {
      this._writes = new(module);
      foreach (var function in module.Functions) {
        foreach (var statement in IrClosures.Within(function.Body))
          this.Hold(statement);

        foreach (var node in IrTree.Nodes(function.Body))
          this.Hold(node);
      }

      foreach (var node in module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))
        this.Hold(node);
    }

    private void Hold(IrStmt statement) {
      // A struct a field is written in is a place, which a copy would take the store away from.
      if (statement is not IrFieldStore { Target.Type.IsObject: false })
        this.Hold(IrTree.Expressions(statement));
    }

    private void Hold(IrExpr node) {
      switch (node) {
        // The condition of a choice is done before its arms run.
        case IrConditional or IrCoalesce or IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr }:
          return;
        // The object and the function of a call are in a variable of their own before the arguments run.
        case IrMethodCall { Target: not null } call:
          this.Hold(call.Arguments);
          return;
        case IrInvoke invocation:
          this.Hold(invocation.Arguments);
          return;
        default:
          this.Hold(IrTree.Operands(node));
          return;
      }
    }

    private void Hold(IReadOnlyList<IrExpr> operands) {
      for (var at = 0; at < operands.Count - 1; ++at)
        foreach (var read in Aliases(operands[at]))
          if (operands.Skip(at + 1).Any(later => this._writes.MayWrite(later, read)))
            this._held.Add(read);
    }

    /// <summary>The places an operand may leave on the stack as themselves rather than as a new value.</summary>
    private static IEnumerable<IrExpr> Aliases(IrExpr operand) => operand switch {
      IrLocalRef or IrGlobalRef or IrRefLoad or IrArrayLoad or IrFieldLoad or IrCollection { Op: IrCollectionOp.ListGet } or IrUnionValue { IsTested: true } => [operand],
      IrConditional choice => Aliases(choice.WhenTrue).Concat(Aliases(choice.WhenFalse)),
      IrCoalesce choice => Aliases(choice.Value).Concat(Aliases(choice.Fallback)),
      // An integer that becomes a float, and a float that becomes an integer, is computed.
      IrConvert conversion => conversion.Type.Integral.IsFloat == conversion.Operand.Type.Integral.IsFloat ? Aliases(conversion.Operand) : [],
      IrSome some => Aliases(some.Value),
      IrUnwrap unwrap => Aliases(unwrap.Value),
      _ => []
    };

    /// <summary>
    /// The text of an operand that is copied. A <c>do</c> block of more than one statement gives a copy already, and the load of
    /// a struct from a field a hash of its own.
    /// </summary>
    private string EmitHeld(IrExpr operand, string text)
      => text.StartsWith("do {", StringComparison.Ordinal) || text.StartsWith("{ %", StringComparison.Ordinal) ? text : $"(do {{ my $_h = {this.CopyIfStruct(operand.Type, text)} }})";

  }

}
