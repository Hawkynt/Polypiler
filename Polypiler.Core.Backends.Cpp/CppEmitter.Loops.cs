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

      var loop = statements[index + 1] switch {
        IrFor { Step.Statements: [var step] } stepped when CppCounters.StepOf(step)?.Counter == counter => stepped,
        IrWhile tested when CppCounters.EndsWithStep(tested, counter)
          => new IrFor(tested.Condition, new IrBlock([.. tested.Body.Statements.SkipLast(1)]), new IrBlock([tested.Body.Statements[^1]])),
        _ => null
      };
      if (loop is null || statements.Skip(index + 2).SelectMany(IrClosures.Named).Contains(counter))
        return false;

      var value = declare.Initializer is { } initializer ? this.HeldValue(counter, initializer) : this.DefaultValue(counter.Type, null);
      return this.TryEmitStepped(loop, $"{this.TypeOf(counter)} {this.LocalName(counter)} = {Unwrapped(value)}", text, indent);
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
      text.Append(pad).Append("for (").Append(start).Append("; ").Append(Unwrapped(this.EmitExpr(loop.Condition))).Append("; ")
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
        if (wraps || (type.IsWideInteger && CppCounters.Fits(step, loop.Condition, loop.Body.Statements)))
          return step.IsByOne ? $"{(step.IsUp ? "++" : "--")}{name}" : $"{name} {(step.IsUp ? "+=" : "-=")} {this.FormatScalarConstant(amount.Type, amount.Value)}";

        if (step is { IsByOne: true, Traps: false }) {
          var helper = step.IsUp ? CppHelpers.PreIncrement : CppHelpers.PreDecrement;
          this.UseHelper(helper);
          return $"{helper}({name})";
        }
      }

      return statement is IrAssign assign ? $"{this.LocalAccess(assign.Local)} = {this.EmitExpr(assign.Value)}" : this.EmitExpr(((IrExprStmt)statement).Expression);
    }

  }

}
