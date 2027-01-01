using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  /// <summary>
  /// Loops with a counter (#3370): <c>for (std::int32_t i = 0; i &lt; n; ++i)</c>. The declaration in front of
  /// the loop stands in its clause where nothing after the loop names the counter, and a <c>while</c> that ends
  /// with the step of the counter is such a loop too.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>Writes a declaration and the loop after it as one <c>for</c>, where the declared variable is its counter.</summary>
    /// <param name="statements">The statements of a block.</param>
    /// <param name="index">The position of the declaration.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the block.</param>
    /// <returns>Whether both are written.</returns>
    private bool TryEmitCounted(IReadOnlyList<IrStmt> statements, int index, StringBuilder text, int indent) {
      if (index + 1 >= statements.Count || statements[index] is not IrDeclare { Local: var counter } declare || this._capturedLocals.Contains(counter))
        return false;

      var loop = CppCounters.LoopOf(statements[index + 1], counter) ?? CppCounters.MovedLoopOf(statements[index + 1], counter);
      if (loop is null || statements.Skip(index + 2).SelectMany(IrClosures.Named).Contains(counter))
        return false;
      var first = declare.Initializer ?? new IrConst(counter.Type, 0);
      if (IrPurity.IsPure(first) && (this.TryEmitAppend(statements, index + 1, counter, first, loop, text, indent) || this.TryEmitRemoval(statements[index + 1], counter, first, loop, text, indent)))
        return true;

      var (start, reserves) = (text.Length, this.Reserves(counter, first, loop, indent));
      if (!(CppElementLoops.Of(declare, loop) is { } each && this.TryEmitElements(each, text, indent))
        && !this.TryEmitStepped(loop, $"{(this._unread.Contains(counter) ? "[[maybe_unused]] " : "")}{this.TypeOf(counter)} {this.LocalName(counter)} = {CppText.Alone(this.HeldValue(counter, first))}", text, indent))
        return false;

      text.Insert(start, reserves);
      return true;
    }

    /// <summary>
    /// Writes a loop over the elements of an array or a view as a range-based <c>for</c> (#3384), unless a
    /// closure shares one of the two: an element in a cell needs a new one for every pass, and an array in a
    /// cell may be replaced by whoever calls the closure. What is no variable has to be a table, which nobody replaces.
    /// </summary>
    /// <param name="each">The loop.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the loop.</param>
    /// <returns>Whether the loop is written.</returns>
    private bool TryEmitElements(CppElementLoop each, StringBuilder text, int indent) {
      if (this._capturedLocals.Contains(each.Element)
        || (each.Sequence is IrLocalRef { Local: var held } ? this._capturedLocals.Contains(held) : !this._tables.Holds(this.FunctionName, each.Sequence)))
        return false;

      var pad = Indent(indent);
      var unused = CollectReferencedLocals(each.Rest).Contains(each.Element) ? "" : "[[maybe_unused]] ";
      text.Append(pad).Append("for (").Append(unused).Append(this._forms.RowOf(this.FunctionName, each.Element) is null ? this.TypeOf(each.Element) : this.RowReference(each.Element)).Append(' ').Append(this.LocalName(each.Element))
        .Append(" : ").Append(CppText.Alone(this.EmitHeld(each.Sequence))).Append(") {\n");
      this.EmitBlockStatements(each.Rest, text, indent + 1);
      text.Append(pad).Append("}\n");
      return true;
    }

    /// <summary>Writes a loop whose step is one assignment or expression, and that makes no variable anew for a pass.</summary>
    /// <param name="loop">The loop.</param>
    /// <param name="start">The declaration in its clause, or nothing.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the loop.</param>
    /// <returns>Whether the loop is written.</returns>
    private bool TryEmitStepped(IrFor loop, string start, StringBuilder text, int indent) {
      if (loop.PerIteration.Any(this._capturedLocals.Contains) || loop.Step.Statements is not [IrAssign or IrExprStmt])
        return false;

      var pad = Indent(indent);
      text.Append(pad).Append("for (").Append(start).Append("; ").Append(this.EmitCondition(loop.Condition)).Append("; ")
        .Append(this.EmitAdvance(loop)).Append(") {\n");
      this.EmitBlockStatements(loop.Body, text, indent + 1);
      text.Append(pad).Append("}\n");
      return true;
    }

    /// <summary>The step of a loop: the operator of C++ where it computes what the IR does.</summary>
    private string EmitAdvance(IrFor loop) {
      var statement = loop.Step.Statements[0];
      if (CppCounters.StepOf(statement) is { Amount: { } amount } step && !this._capturedLocals.Contains(step.Counter)) {
        var name = this.LocalName(step.Counter);
        var type = step.Counter.Type;
        // Overflow is undefined for a signed type as wide as an int, and what is narrower is computed in one.
        var wraps = !step.Traps && !(type.IsInteger && type.IsSigned && type.Bits >= 32);
        if (wraps || (statement is IrAssign { Value: var next } && this._proven.Fits(next)) || (type.IsWideInteger && CppCounters.Fits(step, loop.Condition, loop.Body.Statements)))
          return step.IsByOne ? $"{(step.IsUp ? "++" : "--")}{name}" : $"{name} {(step.IsUp ? "+=" : "-=")} {this.FormatScalarConstant(amount.Type, amount.Value)}";

        if (step is { IsByOne: true, Traps: false }) {
          var helper = step.IsUp ? CppHelpers.PreIncrement : CppHelpers.PreDecrement;
          this.UseHelper(helper);
          return $"{helper}({name})";
        }
      }

      return statement is IrAssign assign ? this.EmitAssignment(this.LocalAccess(assign.Local), new IrLocalRef(assign.Local), assign.Value) : this.EmitUnread(((IrExprStmt)statement).Expression);
    }

  }

}
