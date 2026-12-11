using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Prototypes.EGraph;

/// <summary>
/// An operator node over class ids. <c>c</c> is a constant (Value), <c>v</c> a variable (Value = index),
/// <c>o</c> an opaque leaf (Value = index), anything else an operation of the IR by its enum name, or
/// <c>Conv</c> for a wrapping integer conversion to <see cref="Type"/>.
/// </summary>
public sealed record ENode(string Op, IrType Type, long Value, int[] Kids) {
  public string Key => $"{this.Op}|{this.Type}|{this.Value}|{string.Join(',', this.Kids)}";
  public bool IsLeaf => this.Op is "c" or "v" or "o";
}

/// <summary>A tree over the same operators; <c>@</c> refers to an existing class (Value = id).</summary>
public sealed record Term(string Op, IrType Type, long Value, Term[] Kids) {
  public static Term Const(IrType type, long value) => new("c", type, Bits.Norm(value, type), []);
  public static Term Ref(int cls, IrType type) => new("@", type, cls, []);
  public static Term Op2(string op, IrType type, Term a, Term b) => new(op, type, 0, [a, b]);

  public override string ToString() {
    var b = new StringBuilder();
    this.Write(b);
    return b.ToString();
  }

  private void Write(StringBuilder b) {
    switch (this.Op) {
      case "c": b.Append(this.Value).Append(':').Append(this.Type); return;
      case "v": b.Append('v').Append(this.Value); return;
      case "o": b.Append('o').Append(this.Value); return;
    }
    b.Append('(').Append(this.Op).Append('.').Append(this.Type);
    foreach (var k in this.Kids) {
      b.Append(' ');
      k.Write(b);
    }
    b.Append(')');
  }
}

/// <summary>Bit arithmetic on the IR's integer types.</summary>
public static class Bits {
  public static long Norm(long value, IrType type) {
    var bits = type.Bits;
    if (bits >= 64 || bits == 0)
      return value;
    var mask = (1L << bits) - 1;
    var low = value & mask;
    return type.IsSigned && (low >> (bits - 1)) != 0 ? low - (1L << bits) : low;
  }

  /// <summary>Folds an operation over constants the way the IR defines it; null where it does not fold (division, traps, unknown).</summary>
  public static long? Fold(string op, IrType type, IrType[] kidTypes, long[] k) {
    var w = type.Bits;
    ulong U(long v, IrType t) => t.Bits >= 64 ? (ulong)v : (ulong)v & ((1UL << t.Bits) - 1);
    int Count(long v) => (int)(v & (w - 1));
    long r;
    switch (op) {
      case "Add": r = k[0] + k[1]; break;
      case "Subtract": r = k[0] - k[1]; break;
      case "Multiply": r = unchecked(k[0] * k[1]); break;
      case "And": r = k[0] & k[1]; break;
      case "Or": r = k[0] | k[1]; break;
      case "Xor": r = k[0] ^ k[1]; break;
      case "ShiftLeft": r = (long)(U(k[0], type) << Count(k[1])); break;
      case "ShiftRight": r = type.IsSigned ? k[0] >> Count(k[1]) : (long)(U(k[0], type) >> Count(k[1])); break;
      case "ShiftRightLogical": r = (long)(U(k[0], type) >> Count(k[1])); break;
      case "Negate": r = -k[0]; break;
      case "BitNot": r = ~k[0]; break;
      case "Conv": r = k[0]; break;
      case "RotateLeft": {
          var c = Count(k[1]);
          var u = U(k[0], type);
          r = c == 0 ? (long)u : (long)((u << c) | (u >> (w - c)));
          break;
        }
      case "RotateRight": {
          var c = Count(k[1]);
          var u = U(k[0], type);
          r = c == 0 ? (long)u : (long)((u >> c) | (u << (w - c)));
          break;
        }
      case "PopCount": r = System.Numerics.BitOperations.PopCount(U(k[0], kidTypes[0])); break;
      default: return null;
    }
    return Norm(r, type);
  }
}

/// <summary>
/// Pure expression regions of a function: straight-line runs of statements in which a local assigned
/// from a pure integer expression is substituted forward (the data flow a DIR would give), with the
/// values that leave the run (returns, stores, conditions, the locals at the end of the run) as roots.
/// Anything not pure integer arithmetic is an opaque leaf.
/// </summary>
public sealed class Regions {
  private static readonly HashSet<string> _binary = ["Add", "Subtract", "Multiply", "And", "Or", "Xor", "ShiftLeft", "ShiftRight", "ShiftRightLogical"];

  public List<IrLocal> Vars { get; } = [];
  public List<IrExpr> Opaque { get; } = [];
  public List<Term> Roots { get; } = [];
  private readonly Dictionary<IrLocal, Term> _env = new(ReferenceEqualityComparer.Instance);
  private readonly List<IrLocal> _assigned = [];

  // liveness, coarse: the statement numbers at which each local is read, in the order the walk visits statements
  private readonly Dictionary<IrLocal, List<int>> _reads = new(ReferenceEqualityComparer.Instance);
  private int _seq;
  private int _loops;
  private bool _scanning;

  public static Regions Of(IrFunction function) {
    var r = new Regions { _scanning = true };
    r.Block(function.Body);
    var reads = r._reads;
    r = new Regions();
    foreach (var kv in reads) r._reads[kv.Key] = kv.Value;
    r.Block(function.Body);
    r.Flush();
    return r;
  }

  /// <summary>Whether a local's value at this point can still be read: read by a later statement, or by any statement while inside a loop.</summary>
  private bool LiveAfter(IrLocal local)
    => this._reads.TryGetValue(local, out var at) && (this._loops > 0 ? at.Count > 0 : at.Any(s => s > this._seq));

  private void Flush() {
    foreach (var local in this._assigned)
      if (this._env.TryGetValue(local, out var t) && this.LiveAfter(local))
        this.Root(t);
    this._env.Clear();
    this._assigned.Clear();
  }

  private void Root(Term t) {
    if (!this._scanning && !t.IsLeafTerm())
      this.Roots.Add(t);
  }

  private void Block(IrBlock block) {
    foreach (var s in block.Statements)
      this.Statement(s);
  }

  private void Statement(IrStmt s) {
    ++this._seq;
    switch (s) {
      case IrBlock b: this.Block(b); break;
      case IrDeclare { Initializer: { } init } d: this.Assign(d.Local, init); break;
      case IrDeclare: break;
      case IrAssign a: this.Assign(a.Local, a.Value); break;
      case IrReturn { Value: { } v }: this.Root(this.Of(v)); break;
      case IrExprStmt e: this.Root(this.Of(e.Expression)); this.Flush(); break;
      case IrStore st: this.Root(this.Of(st.Index)); this.Root(this.Of(st.Value)); break;
      case IrIf i:
        this.Root(this.Of(i.Condition));
        this.Flush();
        this.Block(i.Then);
        this.Flush();
        if (i.Else is { } e2) {
          this.Block(e2);
          this.Flush();
        }
        break;
      case IrWhile w: this.Flush(); ++this._loops; this.Root(this.Of(w.Condition)); this.Block(w.Body); this.Flush(); --this._loops; break;
      case IrDoWhile d: this.Flush(); ++this._loops; this.Block(d.Body); this.Root(this.Of(d.Condition)); this.Flush(); --this._loops; break;
      case IrFor f: this.Flush(); ++this._loops; this.Root(this.Of(f.Condition)); this.Block(f.Body); this.Flush(); this.Block(f.Step); this.Flush(); --this._loops; break;
      default: this.Flush(); break;
    }
  }

  private void Assign(IrLocal local, IrExpr value) {
    if (!local.Type.IsInteger) {
      this.Flush();
      return;
    }
    var t = this.Of(value);
    this._env[local] = t;
    if (!this._assigned.Contains(local))
      this._assigned.Add(local);
  }

  public Term Of(IrExpr e) {
    switch (e) {
      case IrConst c when c.Type.IsInteger: return Term.Const(c.Type, c.Value);
      case IrLocalRef r when r.Type.IsInteger:
        if (this._scanning) {
          if (!this._reads.TryGetValue(r.Local, out var list))
            this._reads[r.Local] = list = [];
          list.Add(this._seq);
        }
        if (this._env.TryGetValue(r.Local, out var bound))
          return bound;
        var index = this.Vars.IndexOf(r.Local);
        if (index < 0) {
          index = this.Vars.Count;
          this.Vars.Add(r.Local);
        }
        return new Term("v", r.Type, index, []);
      case IrBinary b when _binary.Contains(b.Op.ToString()) && b.Type.IsInteger && b.Left.Type.IsInteger && b.Right.Type.IsInteger:
        return new Term(b.Op.ToString(), b.Type, 0, [this.Of(b.Left), this.Of(b.Right)]);
      case IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.BitNot } u when u.Type.IsInteger:
        return new Term(u.Op.ToString(), u.Type, 0, [this.Of(u.Operand)]);
      case IrConvert { Contract: IrConversion.Wrap } cv when cv.Type.IsInteger && cv.Operand.Type.IsInteger:
        return new Term("Conv", cv.Type, 0, [this.Of(cv.Operand)]);
      case IrIntrinsic { Op: IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight or IrIntrinsicOp.PopCount } i when i.Type.IsInteger && i.Arguments.All(a => a.Type.IsInteger):
        return new Term(i.Op.ToString(), i.Type, 0, [.. i.Arguments.Select(this.Of)]);
      case IrArrayLoad load:
        this.Root(this.Of(load.Index));
        goto default;
      default:
        this.Opaque.Add(e);
        return new Term("o", e.Type, this.Opaque.Count - 1, []);
    }
  }
}

public static class TermExtensions {
  public static bool IsLeafTerm(this Term t) => t.Op is "c" or "v" or "o";

  public static int Size(this Term t) => 1 + t.Kids.Sum(k => k.Size());

  /// <summary>The term as IR over parameters: the variables, then the opaque leaves.</summary>
  public static IrExpr ToIr(this Term t, IReadOnlyList<IrLocal> parameters, int opaqueBase) => t.Op switch {
    "c" => new IrConst(t.Type, t.Value),
    "v" => new IrLocalRef(parameters[(int)t.Value]),
    "o" => new IrLocalRef(parameters[opaqueBase + (int)t.Value]),
    "Negate" => new IrUnary(IrUnaryOp.Negate, t.Kids[0].ToIr(parameters, opaqueBase)),
    "BitNot" => new IrUnary(IrUnaryOp.BitNot, t.Kids[0].ToIr(parameters, opaqueBase)),
    "Conv" => new IrConvert(t.Type, t.Kids[0].ToIr(parameters, opaqueBase)),
    "RotateLeft" or "RotateRight" or "PopCount" => new IrIntrinsic(Enum.Parse<IrIntrinsicOp>(t.Op), t.Type, [.. t.Kids.Select(k => k.ToIr(parameters, opaqueBase))]),
    _ => new IrBinary(Enum.Parse<IrBinaryOp>(t.Op), t.Kids[0].ToIr(parameters, opaqueBase), t.Kids[1].ToIr(parameters, opaqueBase))
  };
}
