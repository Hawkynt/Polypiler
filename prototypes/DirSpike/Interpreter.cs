using System.Collections.Generic;
using System.Linq;

namespace DirSpike;

/// <summary>The outcome of a run: a value, a trap, or no answer (budget or an operation the prototype cannot run).</summary>
public readonly record struct Outcome(bool Answered, bool Trapped, long Value);

/// <summary>
/// A throw-away interpreter of the prototype's DIR, for scalar functions only, used to show that the
/// prototypes keep the behaviour IrInterpreter gives the tree. Every operation is evaluated through
/// <see cref="Semantics.Fold"/>, i.e. by IrInterpreter itself.
/// </summary>
public static class Interpreter {

  public static Outcome Run(IDirForm form, long[] arguments, long budget) {
    var values = new Dictionary<int, long>();
    var block = 0;
    var parameters = form.Params(0);
    for (var i = 0; i < parameters.Count; ++i)
      values[parameters[i]] = arguments[i];
    for (var steps = 0L; steps < budget; ++steps) {
      for (var i = 0; i < form.InstructionCount(block); ++i) {
        var inst = form.Instruction(block, i);
        switch (inst.Op) {
          case Op.Const:
            values[inst.Value] = (long)inst.Payload!;
            break;
          case Op.Opaque:
            return new Outcome(false, false, 0);
          default:
            var right = inst.Args.Length > 1 ? values[inst.Args[1]] : 0;
            var result = Semantics.Fold(inst.Op, inst.Payload, inst.Type, form.TypeOf(inst.Args[0]), values[inst.Args[0]], inst.Args.Length > 1 ? form.TypeOf(inst.Args[1]) : null, right);
            if (result is not { } value)
              return new Outcome(true, true, 0);
            values[inst.Value] = value;
            break;
        }
      }
      var term = form.Terminator(block);
      Edge taken;
      switch (term.Kind) {
        case TermKind.Return:
          return new Outcome(true, false, term.Value >= 0 ? values[term.Value] : 0);
        case TermKind.Trap or TermKind.None:
          return new Outcome(true, true, 0);
        case TermKind.Jump:
          taken = term.Edges[0];
          break;
        case TermKind.Branch:
          taken = term.Edges[values[term.Value] != 0 ? 0 : 1];
          break;
        default:
          var selector = values[term.Value];
          var index = System.Array.IndexOf(term.Labels, selector);
          taken = term.Edges[index >= 0 ? index : term.Edges.Length - 1];
          break;
      }
      var passed = taken.Args.Select(a => values[a]).ToArray();
      var targets = form.Params(taken.Target);
      for (var i = 0; i < passed.Length; ++i)
        values[targets[i]] = passed[i];
      block = taken.Target;
    }
    return new Outcome(false, false, 0);
  }

}
