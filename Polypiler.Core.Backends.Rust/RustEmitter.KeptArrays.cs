using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// Refuses an array a field is given from a parameter, <c>this.data = data</c>, where a caller still names the array
    /// after the call and one side writes it (#2631): .NET shares the one array between the field and the caller's
    /// variable, the field's vector is a copy of it, and a write on either side would not reach the other. A caller that
    /// passes a new array, the result of a call, or its variable at its last use gives the array away; one where neither
    /// the variable after the call nor the field is ever written keeps two arrays that stay alike.
    /// </summary>
    private void RefuseDivergingKeptArray(IrFieldStore store) {
      if (store.Field.Type.IsArray && store.Value is IrLocalRef { Local: var parameter } && this._function.Parameters.Contains(parameter)
          && this.MayDiverge(this._function.Name, this._function.Parameters.ToList().IndexOf(parameter), store.Field, []))
        this.Refuse("an array a field keeps that its caller writes after");
    }

    /// <summary>Whether a caller of a function passes, at a position, an array it still names after the call while it or the field is written.</summary>
    private bool MayDiverge(string function, int position, IrField field, HashSet<(string, int)> seen) {
      if (!seen.Add((function, position)))
        return false;

      foreach (var caller in this._module.Functions)
        foreach (var statement in IrClosures.Within(caller.Body))
          foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
            var argument = node switch {
              IrCall call when call.Function == function && position < call.Arguments.Count => call.Arguments[position],
              IrMethodCall method when position > 0 && position - 1 < method.Arguments.Count && Implementations(method, this._classes).Contains(function, StringComparer.Ordinal)
                => method.Arguments[position - 1],
              _ => null
            };
            if (argument is not null && this.Diverges(caller, statement, argument, field, seen))
              return true;
          }

      return false;
    }

    /// <summary>Whether an argument is an array its caller, or the caller's caller, names after the call while one side writes it.</summary>
    private bool Diverges(IrFunction caller, IrStmt call, IrExpr argument, IrField field, HashSet<(string, int)> seen) {
      switch (argument) {
        case IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCall or IrMethodCall or IrNull:
          return false;
        case IrConditional choice:
          return this.Diverges(caller, call, choice.WhenTrue, field, seen) || this.Diverges(caller, call, choice.WhenFalse, field, seen);
        case IrLocalRef { Local: var local }:
          if (caller.Parameters.Contains(local) && this.MayDiverge(caller.Name, caller.Parameters.ToList().IndexOf(local), field, seen))
            return true;
          if (Moves.IsLast(caller.Body, call, local))
            return false;

          bool Names(IrExpr array) => array is IrLocalRef { Local: var other } && ReferenceEquals(other, local);
          return this.WrittenAfter(caller, call, Names) || this.FieldWritten(field);
        case IrFieldLoad load:
          return this.FieldWritten(load.Field) || this.FieldWritten(field);
        case IrGlobalRef { Global: var global }:
          // A table of the module nobody writes, kept by objects that never write it either (ecc/bacon-shor-code.js, hash/cubehash.js).
          return !this.IsUnwrittenTable(global) || this.FieldWritten(field);
        default:
          return true;
      }
    }

    /// <summary>
    /// Whether a function writes an array a test names after a statement: in a statement that follows it, or in a loop
    /// around both, which runs the write again after the statement. A variable the ownership analysis finds written
    /// where none of the writes looked for is counts as written after.
    /// </summary>
    private bool WrittenAfter(IrFunction function, IrStmt after, Func<IrExpr, bool> names) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      var at = statements.FindIndex(statement => ReferenceEquals(statement, after));
      var loops = statements.Where(statement => statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence)
        .Where(loop => ArrayOwnership.Statements(new IrBlock([loop])).Contains(after)).ToList();
      var writes = statements.Where(statement => this.WritesArray(statement, names)).ToList();
      if (writes.Count == 0)
        return this._arrays.TryGetValue(function.Name, out var facts) && facts.MutableLocals.Any(local => names(new IrLocalRef(local)));

      return at < 0 || writes.Any(write => statements.IndexOf(write) > at || loops.Any(loop => ArrayOwnership.Statements(new IrBlock([loop])).Contains(write)));
    }

    /// <summary>
    /// Whether any function of the module writes the elements of the arrays a field holds, through the field or a variable that
    /// names it. A method that writes the field of its own object counts only where an object it runs on may run the function
    /// that stores the array: a class that replaces the storing method keeps arrays of its own there (#2627, modes/xts.js, whose
    /// rijndael clears the key its own setter copied, not the one the base class's setter keeps).
    /// </summary>
    private bool FieldWritten(IrField field) {
      bool Loads(IrExpr array) => array is IrFieldLoad load && load.Field == field;
      return this._module.Functions.Any(function => IrClosures.Within(function.Body).Any(statement => this.WritesArray(statement, Loads)) && this.MayHoldStored(function, field))
        || this._arrays.Values.Any(facts => facts.FieldAliases.Any(alias => alias.Value.Field == field && facts.MutableLocals.Contains(alias.Key)));
    }

    /// <summary>
    /// Whether a function that writes a field may write the array the function being written stores there: it writes the field of an
    /// object other than its own, or it is a method of a class some object of which - of the class or one derived from it - runs the
    /// storing function where it calls the storing method.
    /// </summary>
    private bool MayHoldStored(IrFunction writer, IrField field) {
      var storing = this._classes.SelectMany(type => type.Methods).FirstOrDefault(method => method.Function == this._function.Name && !method.IsStatic);
      var owner = this._classes.FirstOrDefault(type => type.Methods.Any(method => method.Function == writer.Name && !method.IsStatic));
      if (storing is null || owner is null || writer.Parameters.Count == 0)
        return true;

      var self = writer.Parameters[0];
      bool Own(IrExpr array) => array is IrFieldLoad { Target: IrLocalRef { Local: var target } } load && load.Field == field && ReferenceEquals(target, self);
      bool Other(IrExpr array) => array is IrFieldLoad load && load.Field == field && !Own(array);
      if (IrClosures.Within(writer.Body).Any(statement => this.WritesArray(statement, Other)))
        return true;

      return this._classes.Where(type => Derives(type, owner)).Any(type => Resolved(type, storing.Root) == this._function.Name);

      static bool Derives(IrClassType type, IrClassType ancestor) {
        for (var at = type; at is not null; at = at.Base)
          if (ReferenceEquals(at, ancestor))
            return true;
        return false;
      }

      static string? Resolved(IrClassType type, IrMethod root) {
        for (var at = type; at is not null; at = at.Base)
          if (at.Methods.FirstOrDefault(method => ReferenceEquals(method.Root, root)) is { } found)
            return found.Function;
        return null;
      }
    }

    /// <summary>Whether a statement writes the elements of an array a test names: a store, a step, a fill or a copy into it, a writable view, a call that writes its parameter.</summary>
    private bool WritesArray(IrStmt statement, Func<IrExpr, bool> names)
      => statement is IrStore { Array: var stored } && names(stored)
        || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node switch {
          IrStep { Target: IrArrayLoad load } => names(load.Array),
          IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => names(copy.Arguments[2]),
          IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } fill => names(fill.Arguments[0]),
          IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsWritableSequence: true } view => names(view.Arguments[0]),
          IrCall call => this._arrays.TryGetValue(call.Function, out var callee) && callee.MutableParameters.Any(index => index < call.Arguments.Count && names(call.Arguments[index])),
          _ => false
        });

  }

}
