using System.Collections.Generic;

namespace DirSpike;

/// <summary>
/// Constant propagation over block parameters, the same algorithm on every form: fold an operation whose
/// operands are constants, replace a parameter that receives one value on every edge (or one constant), and
/// turn a branch or switch on a constant into a jump; repeat until nothing changes. Constants are treated as
/// values of the function, usable in any block.
/// </summary>
public static class Propagation {

  /// <summary>Runs to a fixed point and returns the number of rewrites.</summary>
  public static int Run(IDirForm form) {
    var rewrites = 0;
    bool changed;
    do {
      changed = false;
      var constants = new Dictionary<int, long>();
      for (var b = 0; b < form.BlockCount; ++b)
        for (var i = 0; i < form.InstructionCount(b); ++i) {
          var inst = form.Instruction(b, i);
          if (inst.Op == Op.Const && Semantics.Scalar(inst.Type))
            constants[inst.Value] = (long)inst.Payload!;
        }

      for (var b = 0; b < form.BlockCount; ++b) {
        for (var i = 0; i < form.InstructionCount(b); ++i) {
          var inst = form.Instruction(b, i);
          if (inst.Op is not (Op.Binary or Op.Unary or Op.Convert))
            continue;
          if (!constants.TryGetValue(inst.Args[0], out var left))
            continue;
          var right = 0L;
          if (inst.Args.Length > 1 && !constants.TryGetValue(inst.Args[1], out right))
            continue;
          var folded = Semantics.Fold(inst.Op, inst.Payload, inst.Type, form.TypeOf(inst.Args[0]), left, inst.Args.Length > 1 ? form.TypeOf(inst.Args[1]) : null, right);
          if (folded is not { } value)
            continue;
          form.SetInstruction(b, i, Op.Const, value, []);
          constants[inst.Value] = value;
          ++rewrites;
          changed = true;
        }

        var term = form.Terminator(b);
        if (term.Kind is TermKind.Branch or TermKind.Switch && constants.TryGetValue(term.Value, out var selector)) {
          var taken = term.Kind == TermKind.Branch ? (selector != 0 ? 0 : 1) : TakenCase(term, selector);
          form.SetTerminator(b, new Term(TermKind.Jump, -1, [term.Edges[taken]], []));
          ++rewrites;
          changed = true;
        }
      }

      for (var b = 1; b < form.BlockCount; ++b) {
        var parameters = form.Params(b);
        for (var p = parameters.Count - 1; p >= 0; --p) {
          var param = parameters[p];
          var incoming = Incoming(form, b, p);
          if (incoming.Count == 0)
            continue;
          var same = -1;
          var constant = (long?)null;
          var uniform = true;
          foreach (var arg in incoming) {
            if (arg == param)
              continue;
            if (same < 0) {
              same = arg;
              constant = constants.TryGetValue(arg, out var c) ? c : null;
            } else if (arg != same && !(constant is { } k && constants.TryGetValue(arg, out var c2) && c2 == k && form.TypeOf(arg) == form.TypeOf(same))) {
              uniform = false;
              break;
            }
          }
          if (!uniform || same < 0)
            continue;
          form.ReplaceUses(param, same);
          form.RemoveParam(b, p);
          parameters = form.Params(b);
          ++rewrites;
          changed = true;
        }
      }
    } while (changed);
    return rewrites;
  }

  /// <summary>
  /// A rewrite-heavy pass that keeps behaviour: every commutative operation gets its operands in descending
  /// value order. It rewrites a large share of the instructions, where constant propagation on these fixtures
  /// rewrites few, and so measures what a rewrite costs in each form.
  /// </summary>
  public static int Canonicalize(IDirForm form) {
    var rewrites = 0;
    for (var b = 0; b < form.BlockCount; ++b)
      for (var i = 0; i < form.InstructionCount(b); ++i) {
        var inst = form.Instruction(b, i);
        if (inst.Op != Op.Binary || inst.Args[0] >= inst.Args[1])
          continue;
        if ((Polypiler.Core.IR.IrBinaryOp)inst.Payload! is not (Polypiler.Core.IR.IrBinaryOp.Add or Polypiler.Core.IR.IrBinaryOp.Multiply or Polypiler.Core.IR.IrBinaryOp.And
            or Polypiler.Core.IR.IrBinaryOp.Or or Polypiler.Core.IR.IrBinaryOp.Xor or Polypiler.Core.IR.IrBinaryOp.Equal or Polypiler.Core.IR.IrBinaryOp.NotEqual))
          continue;
        form.SetInstruction(b, i, inst.Op, inst.Payload, [inst.Args[1], inst.Args[0]]);
        ++rewrites;
      }
    return rewrites;
  }

  private static int TakenCase(Term term, long selector) {
    for (var i = 0; i < term.Labels.Length; ++i)
      if (term.Labels[i] == selector)
        return i;
    return term.Edges.Length - 1;
  }

  private static List<int> Incoming(IDirForm form, int block, int index) {
    var args = new List<int>();
    foreach (var (pred, edge) in form.Preds(block))
      args.Add(form.Terminator(pred).Edges[edge].Args[index]);
    return args;
  }

}
