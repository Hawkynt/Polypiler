using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The procedures a call of which may make an array, a list or an object, and so grow an array that holds them, or
    /// change what an operand left of the call reads: every function of the module that does more than compute, the
    /// dispatchers and the callers of function values, and the makers of the stores.
    /// </summary>
    private readonly HashSet<string> _growing = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether evaluating a written expression may move the arrays that hold lists, shared arrays and objects.</summary>
    private bool MayMove(PbExpression written) => PowerBasicUnusedDeclarations.Names(written).Any(this._growing.Contains);

    /// <summary>A value kept in a temporary as it is passed: an array as its handle.</summary>
    private PbName KeptAs(IrType type, PbExpression value) => this.Kept(type.IsArray ? IrType.I32 : type, value);

    /// <summary>
    /// The operands of an element of a store, none of which calls a procedure of <see cref="_growing"/> any more: PowerBASIC takes
    /// the address of the store's array before it evaluates a subscript or the value stored, and a call may make an
    /// array, a list or an object, which grows the store with <c>REDIM PRESERVE</c> and moves it (#3781, #4529). What the
    /// IR evaluates before the last such call is held as well, unless no call can change it: a literal, a temporary or a
    /// local.
    /// </summary>
    private List<PbExpression> Settled(IReadOnlyList<IrExpr> source) {
      var operands = this.Sequence(source);
      var last = operands.FindLastIndex(this.MayMove);
      for (var index = 0; index <= last; ++index)
        if (!this.IsHeld(operands[index]) && source[index] is not IrLocalRef)
          operands[index] = this.KeptAs(source[index].Type, operands[index]);
      return operands;
    }

    /// <summary>
    /// The functions that only compute: they read, assign their own locals and call each other, but make no array, list or
    /// object and write nothing a caller can see. A call of one moves no store and changes no operand beside it.
    /// </summary>
    private static HashSet<string> QuietFunctions(IrModule module) {
      var quiet = module.Functions.ToDictionary(function => function.Name, System.StringComparer.Ordinal);
      bool Computes(IrExpr node) => node switch {
        IrCall call => quiet.ContainsKey(call.Function) && IsValue(call.Type),
        IrLocalRef or IrConstRef or IrGlobalRef or IrFieldLoad => true,
        // Of the operations on a collection that give a value, some change it.
        IrCollection operation => operation.Op is IrCollectionOp.ListGet or IrCollectionOp.ListCount,
        _ => IsValue(node.Type) && IrPurity.IsSideEffectFreeNode(node)
      };
      bool IsQuiet(IrFunction function) => AllStatements(function.Body).All(statement
        => statement is IrBlock or IrDeclare or IrAssign or IrReturn or IrIf or IrWhile or IrDoWhile or IrFor or IrSwitch or IrBreak or IrContinue
          && IrTree.Expressions(statement).SelectMany(IrTree.Nodes).All(Computes));

      // A function that calls one which is not quiet is not either: taken out until none is left to take.
      while (quiet.Values.Where(function => !IsQuiet(function)).ToList() is { Count: > 0 } louder)
        foreach (var function in louder)
          quiet.Remove(function.Name);
      return [.. quiet.Keys];
    }

    /// <summary>Whether a value is a number, a truth value or a string, which no store holds for it.</summary>
    private static bool IsValue(IrType type) => type.IsWord || type.IsLong || type.IsFloat || type.IsInteger || type.IsString || type.Representation == IrType.Bool;

  }

}
