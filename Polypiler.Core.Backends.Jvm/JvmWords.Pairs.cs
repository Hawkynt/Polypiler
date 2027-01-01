using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

internal static partial class JvmWords {

  /// <summary>
  /// The numbers of which more than the low 64 bits are wanted, as pairs of words (#3629): <c>x &gt;&gt; k</c> where
  /// its low 64 bits are enough and <c>k</c> is at most 64, or <c>x</c> is below 2^128, and the variables that are read that way. A pair is the number
  /// modulo 2^128, which the low 64 bits of such a shift are a part of whatever the number is. An internal field that is
  /// read that way is two fields (#3630).
  /// </summary>
  private sealed partial class Rewriter {

    private static readonly IrConst _zero = new(IrType.U64, 0);

    /// <summary>The words that hold a variable, by the variable.</summary>
    private Dictionary<IrLocal, (IrLocal Low, IrLocal High)> _pairs = [];

    /// <summary>The two fields in place of one, by the field.</summary>
    private readonly Dictionary<IrField, (IrField Low, IrField High)> _halves = new(ReferenceEqualityComparer.Instance);

    /// <summary>The fields taken back since the module was last rebuilt: each goes one step at a time too.</summary>
    private readonly HashSet<string> _fieldsBack = new(StringComparer.Ordinal);

    /// <summary>The variables the function gets for its pairs.</summary>
    private readonly List<IrLocal> _made = [];

    /// <summary>The statements that compute the pair at hand.</summary>
    private List<IrStmt> _steps = [];

    /// <summary>Whether a part of the pair at hand may write a variable another part reads.</summary>
    private bool _writes;

    /// <summary>How many closures are around what is rebuilt; their variables are no part of the function.</summary>
    private int _closures;

    /// <summary>The variables of the function taken back since it was last rebuilt: each goes one step at a time, however often it is read.</summary>
    private readonly HashSet<IrLocal> _takenBack = [];

    /// <summary>Takes back a variable that is read as what it is not held in.</summary>
    private void TakeBack(IrLocal local) => this._widened |= this._takenBack.Add(local) && facts.Widen(this._name, local);

    /// <summary>Takes back a field that is read as what it is not held in, or gets what it cannot hold.</summary>
    private void TakeBack(IrField field) => this._widened |= this._fieldsBack.Add(field.Name) && facts.Widen(field);

    /// <summary>The fields that hold the halves of one that is a pair.</summary>
    private (IrField Low, IrField High) HalvesOf(IrField field) {
      if (!this._halves.TryGetValue(field, out var halves))
        this._halves[field] = halves = (field with { Name = field.Name + JvmWordFields.Low, Type = IrType.U64 }, field with { Name = field.Name + JvmWordFields.High, Type = IrType.U64 });
      return halves;
    }

    /// <summary>The low word of a field that is a pair.</summary>
    private IrFieldLoad LowOf(IrFieldLoad load) => new(this.Value(load.Target), this.HalvesOf(load.Field).Low) { Origins = load.Origins };

    private void FindPairs(IrFunction function) {
      this._made.Clear();
      this._takenBack.Clear();
      this._pairs = [];
      if (facts.PairsOf(function.Name) is not { Count: > 0 } pairs)
        return;

      var bound = IrTree.Nodes(function.Body).OfType<IrBind>().Select(bind => bind.Local).ToHashSet();
      foreach (var local in pairs.Where(bound.Contains).ToList())
        this.TakeBack(local);
      foreach (var local in pairs) {
        var pair = (Low: local with { Name = local.Name + JvmWordFields.Low, Type = IrType.U64 }, High: local with { Name = local.Name + JvmWordFields.High, Type = IrType.U64 });
        this._pairs[local] = pair;
        if (!facts.IsParameter(function.Name, local))
          this._made.AddRange([pair.Low, pair.High]);
      }
    }

    protected override IEnumerable<IrStmt> Statements(IrStmt statement) => statement switch {
      IrDeclare { Local: var local, Initializer: null } when this._pairs.TryGetValue(local, out var pair) => [new IrDeclare(pair.Low, null), new IrDeclare(pair.High, null)],
      IrDeclare { Local: var local, Initializer: { } value } when this._pairs.TryGetValue(local, out var pair) => this.Assigned(value, () => this.TakeBack(local), words => [new IrDeclare(pair.Low, words.Low), new IrDeclare(pair.High, words.High)]),
      IrAssign { Local: var local, Value: var value } when this._pairs.TryGetValue(local, out var pair) => this.Assigned(value, () => this.TakeBack(local), words => {
        // The low word is written first, so the high one must not read it any more.
        var high = words.High is IrLocalRef { Local: var read } && read == pair.Low ? this.Kept(words.High) : words.High;
        return [new IrAssign(pair.Low, words.Low), new IrAssign(pair.High, high)];
      }),
      IrFieldStore { Field: var field } store when facts.IsPairField(field) => this.Stored(store, this.HalvesOf(field)),
      // What a call computes for its parameters stands in front of it.
      IrExprStmt { Expression: IrCall call } evaluated when this.Inside(call) is var inside => inside is IrBlockValue block
        ? [.. block.Body.Statements, evaluated with { Expression = block.Value }]
        : [evaluated with { Expression = inside }],
      _ => base.Statements(statement)
    };

    /// <summary>The two stores in place of one; the object is a variable, which is read twice, so nothing in between may write it.</summary>
    private List<IrStmt> Stored(IrFieldStore store, (IrField Low, IrField High) halves) {
      if (store.Target is IrLocalRef { Local: var holder } && !JvmWordWalk.Written([new([store])]).Contains(holder))
        return this.Assigned(store.Value, () => this.TakeBack(store.Field), words => [new IrFieldStore(this.Value(store.Target), halves.Low, words.Low), new IrFieldStore(this.Value(store.Target), halves.High, words.High)]);
      this.TakeBack(store.Field);
      return [];
    }

    /// <summary>The statements that put a number into a variable or a field that is a pair; one that is none takes it back.</summary>
    private List<IrStmt> Assigned(IrExpr value, Action takeBack, Func<(IrExpr Low, IrExpr High), IrStmt[]> write) {
      if (!this.IsPair(value)) {
        takeBack();
        return [];
      }

      var outer = this.Begin(value);
      this._steps.AddRange(write(this.Halves(value)));
      return this.End(outer);
    }

    /// <summary>
    /// Whether the low 64 bits of a number shifted to the right are those of a pair. The statements that compute them stand
    /// inside of an expression, where none may await.
    /// </summary>
    private bool IsPairToShift(IrExpr number, int count)
      => !this.IsSplit(number) && (count <= 64 || this.Range(number).IsIn(JvmWholeRange.Double)) && this.IsPair(number) && !IrTree.Nodes(number).Any(node => node is IrAwait);

    /// <summary>The low 64 bits of a pair that is shifted to the right.</summary>
    private IrExpr LowOfShifted(IrBinary shift, int count) {
      var outer = this.Begin(shift.Left);
      var (low, high) = this.Halves(shift.Left, count < 64);
      var result = Join(low, high, count);
      var steps = this.End(outer);
      // What was computed last needs no name.
      if (result is IrLocalRef { Local: var last } && steps is [.., IrDeclare { Local: var declared, Initializer: { } value }] && ReferenceEquals(last, declared)) {
        steps.RemoveAt(steps.Count - 1);
        this._made.Remove(last);
        result = value;
      }

      return steps.Count == 0 ? result : new IrBlockValue(new(steps), result) { Origins = shift.Origins };
    }

    private (List<IrStmt> Steps, bool Writes) Begin(IrExpr number) {
      var outer = (this._steps, this._writes);
      (this._steps, this._writes) = ([], IrTree.Nodes(number).Any(node => node is IrBind or IrStep or IrBlockValue));
      return outer;
    }

    private List<IrStmt> End((List<IrStmt> Steps, bool Writes) outer) {
      var steps = this._steps;
      (this._steps, this._writes) = outer;
      return steps;
    }

    /// <summary>The count of a shift, where it is one number for sure and nothing happens as it is computed.</summary>
    private int? CountOf(IrExpr count)
      => this.Range(count) is { Low: var one, High: var other } && one == other && one >= 0 && one < 128 && IrTree.Nodes(count).All(node => node is IrConst or IrBigConst or IrConvert or IrLocalRef) ? (int)one : null;

    /// <summary>Whether a number that is no pair itself has one of a <c>long</c>, signed or not.</summary>
    private bool IsPart(IrExpr expression) => this.IsWord(expression) || this.Range(expression).IsIn(JvmWholeRange.Of(IrType.I64));

    /// <summary>
    /// Whether a number is computed as a pair: every part of it is a word, a <c>long</c> with a sign, a constant or a
    /// variable that is a pair, or may still become one, or such a field of an object in a variable. Any other field is
    /// split into its words where it is read (#3645).
    /// </summary>
    private bool IsPair(IrExpr expression) => this._closures == 0 && (this.IsPart(expression) || expression switch {
      IrBigConst => true,
      IrLocalRef { Local: var local } => this._pairs.ContainsKey(local) || this._words.ContainsKey(local),
      IrFieldLoad { Target: IrLocalRef } => true,
      IrBlockValue block => this.IsPair(block.Value),
      IrUnary { Op: IrUnaryOp.BitNot or IrUnaryOp.Negate, Operand: var operand } => this.IsPair(operand),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor } binary => this.IsPair(binary.Left) && this.IsPair(binary.Right),
      IrBinary { Op: IrBinaryOp.ShiftLeft } shift => this.CountOf(shift.Right) is not null && this.IsPair(shift.Left),
      // The bits that come down into the high word are zero only then.
      IrBinary { Op: IrBinaryOp.ShiftRight } shift => this.CountOf(shift.Right) is not null && this.Range(shift.Left).IsIn(JvmWholeRange.Double) && this.IsPair(shift.Left),
      _ => false
    });

    /// <summary>Whether an expression reads a field that stays an arbitrary-precision integer, of which a pair is made with a shift.</summary>
    private bool IsSplit(IrExpr expression) => expression is IrFieldLoad load && !this.IsPart(load) && !facts.MayBePair(load.Field);

    /// <summary>The two words of a number, each a constant or a variable; the statements that compute them are added to the steps, every part once and in its order.</summary>
    /// <param name="expression">A number that <see cref="IsPair"/>.</param>
    /// <param name="low">Whether the low word is wanted; it is zero where it is not.</param>
    private (IrExpr Low, IrExpr High) Halves(IrExpr expression, bool low = true) {
      if (expression is IrBigConst { Value: var constant })
        return (Word(constant), Word(constant >> 64));
      if (this.IsPart(expression)) {
        var word = this.Named(this.Low(expression));
        return (word, this.IsWord(expression) ? _zero : this.Named(new IrConvert(IrType.U64, new IrBinary(IrBinaryOp.ShiftRight, new IrConvert(IrType.I64, word), new IrConst(IrType.I32, 63)))));
      }

      switch (expression) {
        case IrLocalRef { Local: var local }:
          if (this._pairs.TryGetValue(local, out var pair))
            return (this.Named(new IrLocalRef(pair.Low)), this.Named(new IrLocalRef(pair.High)));
          // One word is not enough for it: it is a pair when the module is rebuilt the next time.
          this.TakeBack(local);
          return (_zero, _zero);
        case IrFieldLoad load when this.IsSplit(load) && facts.IsHeldField(load.Field):
          // Two fields cannot stand for it, and the one long it was does not do.
          this.TakeBack(load.Field);
          return (_zero, _zero);
        case IrFieldLoad load when this.IsSplit(load): {
          var number = this.Kept(new IrFieldLoad(this.Value(load.Target), load.Field) { Origins = load.Origins });
          return (low ? this.Named(new IrConvert(IrType.U64, number)) : _zero, this.Named(new IrConvert(IrType.U64, new IrBinary(IrBinaryOp.ShiftRight, number, new IrConst(IrType.I32, WordBits)))));
        }
        case IrBlockValue block:
          this._steps.AddRange(this.Block(block.Body).Statements);
          return this.Halves(block.Value, low);
        case IrFieldLoad load:
          if (facts.IsPairField(load.Field))
            return (low ? this.Named(this.LowOf(load)) : _zero, this.Named(new IrFieldLoad(this.Value(load.Target), this.HalvesOf(load.Field).High) { Origins = load.Origins }));
          this.TakeBack(load.Field);
          return (_zero, _zero);
        case IrUnary unary: {
          var (a, b) = this.Halves(unary.Operand, low || unary.Op == IrUnaryOp.Negate);
          return unary.Op == IrUnaryOp.Negate ? this.Sum(IrBinaryOp.Subtract, (_zero, _zero), (a, b)) : (low ? this.Named(new IrUnary(IrUnaryOp.BitNot, a)) : _zero, this.Named(new IrUnary(IrUnaryOp.BitNot, b)));
        }
        case IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift: {
          var count = this.CountOf(shift.Right)!.Value;
          var number = this.Halves(shift.Left);
          var isRight = shift.Op == IrBinaryOp.ShiftRight;
          return (low ? this.Named(isRight ? Join(number.Low, number.High, count) : Shifted(shift.Op, number.Low, count)) : _zero,
            this.Named(isRight ? Shifted(shift.Op, number.High, count) : count < 64 ? Join(number.Low, number.High, 64 - count) : Shifted(shift.Op, number.Low, count - 64)));
        }
        default: {
          var binary = (IrBinary)expression;
          var isBitwise = binary.Op is IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor;
          var left = this.Halves(binary.Left, low || !isBitwise);
          var right = this.Halves(binary.Right, low || !isBitwise);
          return isBitwise ? (low ? this.Named(Of(binary.Op, left.Low, right.Low)) : _zero, this.Named(Of(binary.Op, left.High, right.High)))
            : binary.Op == IrBinaryOp.Multiply ? this.Product(left, right, low)
            : this.Sum(binary.Op, left, right);
        }
      }
    }

    /// <summary>The product modulo 2^128: the high word of the low ones, and what each high one adds.</summary>
    private (IrExpr Low, IrExpr High) Product((IrExpr Low, IrExpr High) left, (IrExpr Low, IrExpr High) right, bool low) {
      var product = low ? this.Named(Of(IrBinaryOp.Multiply, left.Low, right.Low)) : _zero;
      var high = IsConstant(left.Low, 0) || IsConstant(right.Low, 0) ? _zero : (IrExpr)new IrIntrinsic(IrIntrinsicOp.MulHigh, IrType.U64, [left.Low, right.Low]);
      return (product, this.Named(Of(IrBinaryOp.Add, Of(IrBinaryOp.Add, high, Of(IrBinaryOp.Multiply, left.Low, right.High)), Of(IrBinaryOp.Multiply, left.High, right.Low))));
    }

    /// <summary>The sum or difference modulo 2^128: a low word below the addend has wrapped around, and so has a difference whose first word is below the second.</summary>
    private (IrExpr Low, IrExpr High) Sum(IrBinaryOp op, (IrExpr Low, IrExpr High) left, (IrExpr Low, IrExpr High) right) {
      var low = this.Named(Of(op, left.Low, right.Low));
      IrExpr carry = IsConstant(right.Low, 0) ? _zero : new IrConditional(new IrBinary(IrBinaryOp.Less, op == IrBinaryOp.Add ? low : left.Low, right.Low), new IrConst(IrType.U64, 1), _zero);
      return (low, this.Named(Of(op, Of(op, left.High, right.High), carry)));
    }

    /// <summary>A word as a constant or a variable, which can be read more than once.</summary>
    private IrExpr Named(IrExpr word) => word is IrConst || word is IrLocalRef && !this._writes ? word : this.Kept(word);

    /// <summary>A variable of its own with a word, or with what else is read more than once.</summary>
    private IrLocalRef Kept(IrExpr word) {
      var local = new IrLocal($"$pair{this._made.Count}", word.Type);
      this._made.Add(local);
      this._steps.Add(new IrDeclare(local, word));
      return new IrLocalRef(local);
    }

    /// <summary>The 64 bits of a pair from a bit on, zeros above its last one.</summary>
    private static IrExpr Join(IrExpr low, IrExpr high, int count) => count switch {
      0 => low,
      >= 64 => Shifted(IrBinaryOp.ShiftRight, high, count - 64),
      _ => Of(IrBinaryOp.Or, Shifted(IrBinaryOp.ShiftRight, low, count), Shifted(IrBinaryOp.ShiftLeft, high, 64 - count))
    };

    private static IrExpr Shifted(IrBinaryOp op, IrExpr word, int count)
      => count == 0 ? word : count >= 64 || IsConstant(word, 0) ? _zero : new IrBinary(op, word, new IrConst(IrType.I32, count));

    /// <summary>An operator on words, without what a zero makes needless, as half of a word is.</summary>
    private static IrExpr Of(IrBinaryOp op, IrExpr left, IrExpr right) => op switch {
      IrBinaryOp.Multiply or IrBinaryOp.And when IsConstant(left, 0) || IsConstant(right, 0) => _zero,
      IrBinaryOp.And when IsConstant(right, -1) => left,
      IrBinaryOp.Add or IrBinaryOp.Or or IrBinaryOp.Xor when IsConstant(left, 0) => right,
      IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Or or IrBinaryOp.Xor when IsConstant(right, 0) => left,
      _ => new IrBinary(op, left, right)
    };

    private static bool IsConstant(IrExpr word, long value) => word is IrConst constant && constant.Value == value;

    private static IrConst Word(BigInteger value) => new(IrType.U64, IrBigInts.Wrap(IrType.U64, value));

  }

}
