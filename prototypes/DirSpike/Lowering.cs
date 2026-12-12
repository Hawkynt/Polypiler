using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace DirSpike;

/// <summary>A construct the prototype does not convert; the function is skipped and counted.</summary>
public sealed class UnsupportedException(string what) : Exception(what);

/// <summary>
/// Tree to DIR by Braun et al., "Simple and Efficient Construction of SSA Form" (CC 2013), with block
/// parameters in place of phis: an incomplete parameter of an unsealed block gets its arguments on the
/// incoming edges when the block is sealed, and a parameter whose arguments are all one value (or itself)
/// is replaced by that value and removed. Runs against any <see cref="IDirForm"/>.
/// </summary>
public sealed class Lowering {

  private readonly IDirForm _form;
  private readonly Dictionary<(IrLocal, int), int> _defs = [];
  private readonly HashSet<int> _sealed = [];
  private readonly Dictionary<int, List<(IrLocal Local, int Param)>> _incomplete = [];
  private readonly List<List<(int Pred, int Edge)>> _preds = [];
  private readonly Stack<(int Break, int Continue)> _loops = new();
  private readonly Action<int, object, IrBlock, int>? _observe;
  private int _entry;
  private int _current;
  private IrBlock? _block;
  private int _index;

  private Lowering(IDirForm form, Action<int, object, IrBlock, int>? observe) {
    this._form = form;
    this._observe = observe;
  }

  /// <summary>Whether the prototype can take a function at all.</summary>
  public static string? Refusal(IrFunction function) {
    foreach (var node in IrTree.Nodes(function.Body)) {
      switch (node) {
        case IrLambda or IrBlockValue or IrRef or IrRefLoad:
          return node.GetType().Name;
        case IrStep { Target: not IrLocalRef }:
          return "IrStep of a place";
      }
    }
    return null;
  }

  /// <summary>Converts a function into the form.</summary>
  /// <param name="observe">Called for every opaque instruction made from a tree node: its value, the node and the tree point (block, statement index) it runs at.</param>
  public static void Convert(IrFunction function, IDirForm form, Action<int, object, IrBlock, int>? observe = null) {
    var lowering = new Lowering(form, observe);
    lowering.Run(function);
    form.Freeze();
  }

  private void Run(IrFunction function) {
    this._entry = this.Block();
    this.Seal(this._entry);
    this._current = this._entry;
    foreach (var parameter in function.Parameters)
      this.Write(parameter, this._entry, this._form.AddParam(this._entry, parameter.Type));
    this.Statements(function.Body);
    if (this._form.Terminator(this._current).Kind == TermKind.None)
      this.Terminate(this._current, new Term(TermKind.Return, -1, [], []));
    for (var b = 0; b < this._form.BlockCount; ++b)
      if (this._form.Terminator(b).Kind == TermKind.None)
        this.Terminate(b, new Term(TermKind.Trap, -1, [], []));
  }

  private int Block() {
    this._preds.Add([]);
    return this._form.NewBlock();
  }

  private void Terminate(int block, Term term) {
    for (var e = 0; e < term.Edges.Length; ++e) {
      if (this._sealed.Contains(term.Edges[e].Target))
        throw new InvalidOperationException("an edge into a sealed block");
      this._preds[term.Edges[e].Target].Add((block, e));
    }
    this._form.Terminate(block, term);
  }

  private void Jump(int target, params int[] args) => this.Terminate(this._current, new Term(TermKind.Jump, -1, [new Edge(target, args)], []));

  private void Dead() {
    this._current = this.Block();
    this.Seal(this._current);
  }

  // --- Braun et al. ---

  private void Write(IrLocal local, int block, int value) => this._defs[(local, block)] = value;

  private int Read(IrLocal local, int block)
    => this._defs.TryGetValue((local, block), out var value) ? this._form.Resolve(value) : this.ReadRecursive(local, block);

  private int ReadRecursive(IrLocal local, int block) {
    int value;
    if (!this._sealed.Contains(block)) {
      value = this._form.AddParam(block, local.Type);
      if (!this._incomplete.TryGetValue(block, out var list))
        this._incomplete[block] = list = [];
      list.Add((local, value));
    } else if (this._preds[block].Count == 1) {
      value = this.Read(local, this._preds[block][0].Pred);
    } else if (this._preds[block].Count == 0) {
      value = this._form.Append(this._entry, Op.Opaque, local.Type, [], "undef");
    } else {
      value = this._form.AddParam(block, local.Type);
      this.Write(local, block, value);
      value = this.AddArguments(local, block, value);
    }
    this.Write(local, block, value);
    return value;
  }

  private int AddArguments(IrLocal local, int block, int param) {
    foreach (var (pred, edge) in this._preds[block])
      this._form.AddEdgeArg(pred, edge, this.Read(local, pred));
    return this.TryRemoveTrivial(block, param);
  }

  private int TryRemoveTrivial(int block, int param) {
    var index = IndexOf(this._form.Params(block), param);
    var same = -1;
    foreach (var (pred, edge) in this._preds[block]) {
      var arg = this._form.Resolve(this._form.Terminator(pred).Edges[edge].Args[index]);
      if (arg == same || arg == param)
        continue;
      if (same >= 0)
        return param;
      same = arg;
    }
    if (same < 0)
      return param;
    this._form.ReplaceUses(param, same);
    this._form.RemoveParam(block, index);
    return same;
  }

  private static int IndexOf(IReadOnlyList<int> values, int value) {
    for (var i = 0; i < values.Count; ++i)
      if (values[i] == value)
        return i;
    throw new InvalidOperationException("no such parameter");
  }

  private void Seal(int block) {
    if (this._incomplete.TryGetValue(block, out var list)) {
      for (var i = 0; i < list.Count; ++i)
        foreach (var (pred, edge) in this._preds[block])
          this._form.AddEdgeArg(pred, edge, this.Read(list[i].Local, pred));
      this._sealed.Add(block);
      foreach (var (_, param) in list.ToArray())
        if (this._form.Params(block).Contains(param))
          this.TryRemoveTrivial(block, param);
      this._incomplete.Remove(block);
    }
    this._sealed.Add(block);
  }

  // --- statements ---

  private void Statements(IrBlock block) {
    var (savedBlock, savedIndex) = (this._block, this._index);
    for (var i = 0; i < block.Statements.Count; ++i) {
      (this._block, this._index) = (block, i);
      this.Statement(block.Statements[i]);
    }
    (this._block, this._index) = (savedBlock, savedIndex);
  }

  private void Statement(IrStmt statement) {
    switch (statement) {
      case IrBlock block:
        this.Statements(block);
        break;
      case IrDeclare declare:
        this.Write(declare.Local, this._current, declare.Initializer is { } initial ? this.Expr(initial) : this.Default(declare.Local.Type));
        break;
      case IrAssign assign:
        this.Write(assign.Local, this._current, this.Expr(assign.Value));
        break;
      case IrExprStmt expression:
        this.Expr(expression.Expression);
        break;
      case IrIf choice:
        this.If(choice);
        break;
      case IrWhile loop:
        this.While(loop.Condition, loop.Body);
        break;
      case IrDoWhile loop:
        this.DoWhile(loop);
        break;
      case IrFor loop:
        this.For(loop);
        break;
      case IrSwitch selection:
        this.Switch(selection);
        break;
      case IrBreak:
        this.Jump(this._loops.Peek().Break);
        this.Dead();
        break;
      case IrContinue:
        this.Jump(this._loops.First(loop => loop.Continue >= 0).Continue);
        this.Dead();
        break;
      case IrReturn result:
        var value = result.Value is { } returned ? this.Expr(returned) : -1;
        this.Terminate(this._current, new Term(TermKind.Return, value, [], []));
        this.Dead();
        break;
      default:
        if (IrTree.Blocks(statement).Count > 0)
          throw new UnsupportedException(statement.GetType().Name);
        var args = IrTree.Expressions(statement).Select(this.Expr).ToArray();
        var made = this._form.Append(this._current, Op.Opaque, IrType.Void, args, statement.GetType().Name);
        this._observe?.Invoke(made, statement, this._block!, this._index);
        break;
    }
  }

  private int Default(IrType type)
    => type.IsInteger || type.Representation == IrType.Bool
      ? this._form.Append(this._current, Op.Const, type, [], 0L)
      : this._form.Append(this._current, Op.Opaque, type, [], "default");

  private void If(IrIf choice) {
    var condition = this.Expr(choice.Condition);
    var then = this.Block();
    var join = this.Block();
    var otherwise = choice.Else is null ? join : this.Block();
    this.Terminate(this._current, new Term(TermKind.Branch, condition, [new Edge(then, []), new Edge(otherwise, [])], []));
    this.Seal(then);
    this._current = then;
    this.Statements(choice.Then);
    this.Jump(join);
    if (choice.Else is { } elseBlock) {
      this.Seal(otherwise);
      this._current = otherwise;
      this.Statements(elseBlock);
      this.Jump(join);
    }
    this.Seal(join);
    this._current = join;
  }

  private void While(IrExpr condition, IrBlock body) {
    var header = this.Block();
    this.Jump(header);
    this._current = header;
    var test = this.Expr(condition);
    var inside = this.Block();
    var exit = this.Block();
    this.Terminate(this._current, new Term(TermKind.Branch, test, [new Edge(inside, []), new Edge(exit, [])], []));
    this.Seal(inside);
    this._current = inside;
    this._loops.Push((exit, header));
    this.Statements(body);
    this.Jump(header);
    this._loops.Pop();
    this.Seal(header);
    this.Seal(exit);
    this._current = exit;
  }

  private void DoWhile(IrDoWhile loop) {
    var body = this.Block();
    this.Jump(body);
    var test = this.Block();
    var exit = this.Block();
    this._current = body;
    this._loops.Push((exit, test));
    this.Statements(loop.Body);
    this.Jump(test);
    this._loops.Pop();
    this.Seal(test);
    this._current = test;
    var condition = this.Expr(loop.Condition);
    this.Terminate(this._current, new Term(TermKind.Branch, condition, [new Edge(body, []), new Edge(exit, [])], []));
    this.Seal(body);
    this.Seal(exit);
    this._current = exit;
  }

  private void For(IrFor loop) {
    var header = this.Block();
    this.Jump(header);
    this._current = header;
    var condition = this.Expr(loop.Condition);
    var body = this.Block();
    var step = this.Block();
    var exit = this.Block();
    this.Terminate(this._current, new Term(TermKind.Branch, condition, [new Edge(body, []), new Edge(exit, [])], []));
    this.Seal(body);
    this._current = body;
    this._loops.Push((exit, step));
    this.Statements(loop.Body);
    this.Jump(step);
    this._loops.Pop();
    this.Seal(step);
    this._current = step;
    this.Statements(loop.Step);
    this.Jump(header);
    this.Seal(header);
    this.Seal(exit);
    this._current = exit;
  }

  private void Switch(IrSwitch selection) {
    var value = this.Expr(selection.Value);
    var exit = this.Block();
    var blocks = selection.Sections.Select(_ => this.Block()).ToArray();
    var edges = new List<Edge>();
    var labels = new List<long>();
    var fallback = exit;
    for (var s = 0; s < selection.Sections.Count; ++s) {
      foreach (var label in selection.Sections[s].Labels) {
        edges.Add(new Edge(blocks[s], []));
        labels.Add(label);
      }
      if (selection.Sections[s].IsDefault)
        fallback = blocks[s];
    }
    edges.Add(new Edge(fallback, []));
    this.Terminate(this._current, new Term(TermKind.Switch, value, [.. edges], [.. labels]));
    foreach (var block in blocks)
      this.Seal(block);
    var outer = this._loops.Count > 0 ? this._loops.Peek().Continue : -1;
    this._loops.Push((exit, -1));
    for (var s = 0; s < blocks.Length; ++s) {
      this._current = blocks[s];
      this.Statements(selection.Sections[s].Body);
      this.Jump(exit);
    }
    this._loops.Pop();
    _ = outer;
    this.Seal(exit);
    this._current = exit;
  }

  // --- expressions ---

  private int Expr(IrExpr expression) {
    switch (expression) {
      case IrConst constant:
        return this._form.Append(this._current, Op.Const, constant.Type, [], constant.Value);
      case IrLocalRef reference:
        return this.Read(reference.Local, this._current);
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical:
        return this.ShortCircuit(logical);
      case IrBinary binary: {
        var left = this.Expr(binary.Left);
        var right = this.Expr(binary.Right);
        return this._form.Append(this._current, Op.Binary, binary.Type, [left, right], binary.Op);
      }
      case IrUnary unary:
        return this._form.Append(this._current, Op.Unary, unary.Type, [this.Expr(unary.Operand)], unary.Op);
      case IrConvert conversion:
        return this._form.Append(this._current, Op.Convert, conversion.Type, [this.Expr(conversion.Operand)], conversion.Contract);
      case IrConditional choice:
        return this.Conditional(choice);
      case IrStep { Target: IrLocalRef local } step: {
        var old = this.Read(local.Local, this._current);
        var one = this._form.Append(this._current, Op.Const, step.Type, [], 1L);
        var op = (step.Increment, step.Trap) switch {
          (true, false) => IrBinaryOp.Add,
          (true, true) => IrBinaryOp.AddChecked,
          (false, false) => IrBinaryOp.Subtract,
          _ => IrBinaryOp.SubtractChecked
        };
        var updated = this._form.Append(this._current, Op.Binary, step.Type, [old, one], op);
        this.Write(local.Local, this._current, updated);
        return step.Postfix ? old : updated;
      }
      default: {
        var args = IrTree.Operands(expression).Select(this.Expr).ToArray();
        var payload = expression is IrIntrinsic intrinsic ? "Intrinsic." + intrinsic.Op : expression.GetType().Name;
        var made = this._form.Append(this._current, Op.Opaque, expression.Type, args, payload);
        this._observe?.Invoke(made, expression, this._block!, this._index);
        return made;
      }
    }
  }

  private int ShortCircuit(IrBinary logical) {
    var left = this.Expr(logical.Left);
    var right = this.Block();
    var join = this.Block();
    var result = this._form.AddParam(join, IrType.Bool);
    var shortValue = this._form.Append(this._current, Op.Const, IrType.Bool, [], logical.Op == IrBinaryOp.LogicalOr ? 1L : 0L);
    var edges = logical.Op == IrBinaryOp.LogicalAnd
      ? new[] { new Edge(right, []), new Edge(join, [shortValue]) }
      : new[] { new Edge(join, [shortValue]), new Edge(right, []) };
    this.Terminate(this._current, new Term(TermKind.Branch, left, edges, []));
    this.Seal(right);
    this._current = right;
    var value = this.Expr(logical.Right);
    this.Jump(join, value);
    this.Seal(join);
    this._current = join;
    return result;
  }

  private int Conditional(IrConditional choice) {
    var condition = this.Expr(choice.Condition);
    var then = this.Block();
    var otherwise = this.Block();
    var join = this.Block();
    var result = this._form.AddParam(join, choice.Type);
    this.Terminate(this._current, new Term(TermKind.Branch, condition, [new Edge(then, []), new Edge(otherwise, [])], []));
    this.Seal(then);
    this.Seal(otherwise);
    this._current = then;
    this.Jump(join, this.Expr(choice.WhenTrue));
    this._current = otherwise;
    this.Jump(join, this.Expr(choice.WhenFalse));
    this.Seal(join);
    this._current = join;
    return result;
  }

}
