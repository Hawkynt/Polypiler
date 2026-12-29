using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoBigWords {

  /// <summary>Statements with other variables in the place of some.</summary>
  /// <param name="names">The variables by the ones they replace.</param>
  private sealed class Renaming(Dictionary<IrLocal, IrLocal> names) {

    public IrStmt Statement(IrStmt statement) {
      if (statement is IrBlock block)
        return this.Block(block);

      var written = IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]);
      return written is IrAssign assignment && names.TryGetValue(assignment.Local, out var assigned) ? assignment with { Local = assigned } : written;
    }

    private IrBlock Block(IrBlock block) => new([.. block.Statements.Select(this.Statement)]) { Origins = block.Origins };

    private IrExpr Expression(IrExpr expression) => expression switch {
      IrLocalRef reference => names.TryGetValue(reference.Local, out var read) ? new IrLocalRef(read) { Origins = reference.Origins } : reference,
      IrBind bind => new IrBind(names.GetValueOrDefault(bind.Local, bind.Local), this.Expression(bind.Value)) { Origins = bind.Origins },
      IrBlockValue value => new IrBlockValue(this.Block(value.Body), this.Expression(value.Value)) { Origins = value.Origins },
      IrLambda => expression,
      _ => IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(this.Expression)]) : expression
    };

  }

  private sealed partial class Body {

    // ---- What needs a number whole --------------------------------------------------------------

    /// <summary>Takes back every place a read of which needs more than the low 64 bits.</summary>
    public void Read() => this.Read(this._function.Body);

    private void Read(IrBlock block) {
      foreach (var statement in block.Statements) {
        if (statement is IrBlock inner) {
          this.Read(inner);
          continue;
        }

        var (target, value) = statement switch {
          IrDeclare { Initializer: { } first } declaration => (this._locals.GetValueOrDefault(declaration.Local), first),
          IrAssign assignment => (this._locals.GetValueOrDefault(assignment.Local), assignment.Value),
          IrReturn { Value: { } returned } => (this._result, returned),
          IrStore store => (this.PlaceOf(store.Array), store.Value),
          _ => ((Place?)null, (IrExpr?)null)
        };
        foreach (var expression in IrTree.Expressions(statement))
          this.Read(expression, target?.Root.IsWord == true && ReferenceEquals(expression, value));
        foreach (var body in IrTree.Blocks(statement))
          this.Read(body);
      }
    }

    /// <summary>Goes through the reads of an expression, of which the low 64 bits alone are needed, or the whole value.</summary>
    private void Read(IrExpr expression, bool isLow) {
      if (expression is IrLambda)
        return;

      if (!isLow && expression.Type.IsBigInt && this.PlaceOf(expression) is { IsLow: true } place) {
        place.IsLow = false;
        this._calls.IsRefuted = true;
      }

      if (expression is IrBlockValue block) {
        this.Read(block.Body);
        this.Read(block.Value, isLow);
        return;
      }

      foreach (var (index, operand) in IrTree.Operands(expression).Index())
        this.Read(operand, this.NeedsLow(expression, index, isLow));
    }

    /// <summary>Whether an expression needs only the low 64 bits of an operand.</summary>
    private bool NeedsLow(IrExpr expression, int index, bool isLow) {
      switch (expression) {
        case IrConvert { Type: { IsInteger: true, Bits: <= WordBits }, Contract: IrConversion.Wrap, Operand.Type.IsBigInt: true }:
          return true;
        case IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.And } mask:
          return isLow || this.IsWord(mask.Left) || this.IsWord(mask.Right);
        case IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor } or IrUnary { Type.IsBigInt: true }:
          return isLow;
        case IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft } shift:
          return isLow && index == 0 && this.RangeOf(shift.Right) is { Min: var least } && least >= 0;
        case IrConditional { Type.IsBigInt: true }:
          return isLow && index > 0;
        case IrBind bind:
          return this.IsWord(bind.Local);
        case IrCall or IrMethodCall:
          return this._calls.Called(this, expression) is { } called && called.IsWord(called.Function.Parameters[index]);
        default:
          return this.Filled(expression) is { IsWord: true };
      }
    }

    /// <summary>The place an expression makes or writes elements of from its operands; <see langword="null"/> for any other expression.</summary>
    private Place? Filled(IrExpr expression) => expression switch {
      IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.ListOf } => this._made.GetValueOrDefault(expression)?.Root,
      IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListSet or IrCollectionOp.ListInsert, Arguments: [var list, ..] } => this.PlaceOf(list),
      _ => null
    };

    // ---- The words ------------------------------------------------------------------------------

    /// <summary>The variables that change their type, by the ones they were; one in the place of a parameter is the parameter again where both are the same.</summary>
    private Dictionary<IrLocal, IrLocal> _words = [];

    /// <summary>The function with words for the places that are; the function itself where nothing is computed with fewer numbers of any size.</summary>
    public IrFunction Lowered() {
      var locals = this._function.Parameters.Concat(this._function.Locals).ToHashSet();
      foreach (var local in this._locals.Keys.Where(this.IsWord)) {
        var word = local with { Type = Of(local.Type) };
        this._words.Add(local, locals.Add(word) ? word : Named(locals, local.Name, word.Type));
      }

      foreach (var (own, parameter) in this._own.Where(pair => this.IsWord(pair.Key) == this.IsWord(pair.Value)))
        this._words[own] = this.Now(parameter);

      var body = this.Lowered(this._function.Body, true);
      var callsWords = IrTree.Nodes(this._function.Body).Any(node => node is IrCall or IrMethodCall && this._calls.Called(this, node) is { IsChanged: true });
      if (!this.IsChanged && !callsWords && this._words.Values.All(word => word.Type.IsBigInt) && Counted(body) >= Counted(this.Function.Body))
        return this.Function;

      return this.Function with {
        ReturnType = this._result.Root.IsWord ? Of(this.Function.ReturnType) : this.Function.ReturnType,
        Parameters = [.. this.Function.Parameters.Select(this.Now)],
        Locals = [.. this._function.Locals.Select(this.Now).Distinct().Except(this.Function.Parameters.Select(this.Now))],
        Body = body
      };

      static int Counted(IrBlock body) => IrTree.Nodes(body).Count(node => node.Type.IsBigInt || IsOperator(node) || node is IrConvert { Type.IsInteger: true, Contract: IrConversion.Trap });
    }

    private IrLocal Now(IrLocal local) => this._words.GetValueOrDefault(local, local);

    /// <summary>A block with its words.</summary>
    /// <param name="block">The block.</param>
    /// <param name="returns">Whether a <c>return</c> in it is one of the function.</param>
    private IrBlock Lowered(IrBlock block, bool returns) => new([.. block.Statements.Select(statement => this.Lowered(statement, returns)).OfType<IrStmt>()]) { Origins = block.Origins };

    /// <summary>A statement with its words; <see langword="null"/> where that leaves nothing to do.</summary>
    private IrStmt? Lowered(IrStmt statement, bool returns) {
      IrStmt? written = statement switch {
        IrBlock inner => this.Lowered(inner, returns),
        IrDeclare { Initializer: { } first } declaration when this._own.TryGetValue(declaration.Local, out var parameter) && this.Now(declaration.Local) == this.Now(parameter) => this.Assigned(this.Now(parameter), declaration.Local, first),
        IrDeclare declaration => declaration with { Local = this.Now(declaration.Local), Initializer = declaration.Initializer is { } first ? this.Stored(first, this.IsWord(declaration.Local)) : null },
        IrAssign assignment => this.Assigned(this.Now(assignment.Local), assignment.Local, assignment.Value),
        IrStore store => store with { Array = this.Value(store.Array), Index = this.Value(store.Index), Value = this.Stored(store.Value, this.PlaceOf(store.Array) is { IsWord: true }) },
        IrReturn { Value: { } value } returned when returns => returned with { Value = this.Stored(value, this._result.Root.IsWord) },
        _ => IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Value)], [.. IrTree.Blocks(statement).Select(block => this.Lowered(block, returns))])
      };
      written = written switch {
        IrForEachCollection { Element: { } element } loop => loop with { Element = this.Now(element) },
        IrFor { PerIteration.Count: > 0 } loop => loop with { PerIteration = [.. loop.PerIteration.Select(this.Now)] },
        _ => written
      };
      return written is { Origins.Count: 0 } && statement.Origins.Count > 0 ? written with { Origins = statement.Origins } : written;
    }

    /// <summary>An assignment; none for one of a variable to itself, which go vet reports.</summary>
    private IrAssign? Assigned(IrLocal target, IrLocal local, IrExpr value)
      => this.Stored(value, this.IsWord(local)) is var stored && stored is IrLocalRef { Local: var read } && read == target ? null : new(target, stored);

    /// <summary>A value for a place: the word it is, or an array as it is.</summary>
    private IrExpr Stored(IrExpr value, bool isWord) => isWord && value.Type.IsBigInt ? this.Word(value) : this.Value(value);

    /// <summary>An expression of the type it has but for the arrays of words, the words in it computed as such.</summary>
    private IrExpr Value(IrExpr expression) {
      var value = expression switch {
        IrBigConst or IrConvert { Type.IsBigInt: true, Operand: IrConst or IrConstRef } => expression,
        { Type.IsBigInt: true } when this.Native(expression) is { } word => new IrConvert(IrType.BigInt, word),
        IrBinary { Type.IsBigInt: true } or IrConditional { Type.IsBigInt: true } when this.IsWord(expression) => new IrConvert(IrType.BigInt, this.Word(expression)),
        // A mask cuts what it is laid on, whatever that is.
        IrConvert { Type: { IsInteger: true, Bits: <= WordBits }, Operand.Type.IsBigInt: true } cut when cut.Contract == IrConversion.Wrap || this.IsWord(cut.Operand) => Converted(cut.Type, this.Word(cut.Operand), cut.Contract),
        // One of 31 bits is an `int32`, which O0030 follows.
        IrConvert { Type.IsFloat: true, Operand: { Type.IsBigInt: true } operand } when this.IsWord(operand) => new IrConvert(expression.Type, this.Size(operand) < 32 ? Converted(IrType.I32, this.Word(operand)) : this.Word(operand)),
        IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left.Type.IsBigInt: true } comparison when this.IsWord(comparison.Left) && this.IsWord(comparison.Right)
          => comparison with { Left = this.Word(comparison.Left), Right = this.Word(comparison.Right) },
        IrBinary { Op: IrBinaryOp.Or, Type.Kind: IrTypeKind.U64 } joined when this.Rotation(Cut(joined.Left), Cut(joined.Right)) is { } rotation => rotation,
        IrBinary { Op: IrBinaryOp.And, Type.Kind: IrTypeKind.U64 } mask when this.IsFull(mask.Right) => this.Value(mask.Left),
        // A count that is known by now needs no helper that asks for its sign.
        IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift when shift.Right is not IrConst && this.Known(shift.Right) is { } count && count >= int.MinValue && count <= int.MaxValue
          => shift with { Left = this.Value(shift.Left), Right = new IrConst(IrType.I32, (long)count) },
        _ => this.Inside(expression)
      };
      return value.Origins.Count == 0 && expression.Origins.Count > 0 ? value with { Origins = expression.Origins } : value;
    }

    /// <summary>An expression with its words in the operands, and with the arrays it makes or gives of the type they have by now.</summary>
    private IrExpr Inside(IrExpr expression) {
      switch (expression) {
        case IrLambda:
          return expression;
        case IrLocalRef reference:
          return this._words.TryGetValue(reference.Local, out var local) ? new IrLocalRef(local) { Origins = reference.Origins } : reference;
        case IrBind bind:
          return new IrBind(this.Now(bind.Local), this.Stored(bind.Value, this.IsWord(bind.Local))) { Origins = bind.Origins };
        case IrBlockValue value:
          return new IrBlockValue(this.Lowered(value.Body, true), this.Value(value.Value)) { Origins = value.Origins };
        case IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift:
          return this.Shifted(shift);
        case IrCall or IrMethodCall when this._calls.Called(this, expression) is { IsChanged: true } called:
          var arguments = IrTree.Operands(expression).Zip(called.Function.Parameters, (argument, parameter) => this.Stored(argument, called.IsWord(parameter)));
          var type = called._result.Root.IsWord ? Of(expression.Type) : expression.Type;
          return IrTree.With(expression is IrCall call ? call with { Function = called.Name, Type = type } : expression with { Type = type }, [.. arguments]);
      }

      var filled = this.Filled(expression) is { IsWord: true };
      var written = IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(operand => this.Stored(operand, filled))]) : expression;
      // An element of any size that is a word is read by `Native`.
      return IsArray(expression.Type) && this.PlaceOf(expression) is { IsWord: true } && written is IrNull or IrNewArray or IrIntrinsic or IrCollection && written.Type == expression.Type ? written with { Type = Of(expression.Type) } : written;
    }

    /// <summary>A place that is held in a word, read as one; <see langword="null"/> for anything else.</summary>
    private IrExpr? Native(IrExpr expression) => this.PlaceOf(expression) is { IsWord: true }
      ? this.Inside(expression) is var read && read is IrCollection ? read with { Type = IrType.U64 } : read
      : null;

    /// <summary>The low 64 bits of an expression of type <c>bigint</c>, as a <c>u64</c>.</summary>
    private IrExpr Word(IrExpr expression) {
      if (this.Native(expression) is { } native)
        return native;

      switch (expression) {
        case IrBigConst constant:
          return new IrConst(IrType.U64, IrBigInts.Wrap(IrType.U64, constant.Value));
        case IrConvert { Operand: var operand } when this.Plain(operand) is { Type.IsInteger: true } integer:
          return Converted(IrType.U64, this.Value(integer));
        case IrUnary { Op: IrUnaryOp.Negate } negation:
          return new IrBinary(IrBinaryOp.Subtract, new IrConst(IrType.U64, 0), this.Word(negation.Operand));
        case IrUnary complement:
          return new IrUnary(IrUnaryOp.BitNot, this.Word(complement.Operand));
        case IrConditional choice:
          return new IrConditional(this.Value(choice.Condition), this.Word(choice.WhenTrue), this.Word(choice.WhenFalse));
        case IrBlockValue value:
          return new IrBlockValue(this.Lowered(value.Body, true), this.Word(value.Value));
        case IrBinary { Op: IrBinaryOp.And } mask when this.IsFull(mask.Right):
          return this.Word(mask.Left);
        case IrBinary { Op: IrBinaryOp.And } mask when this.IsFull(mask.Left):
          return this.Word(mask.Right);
        case IrBinary { Op: IrBinaryOp.Or } joined when this.Rotation(joined.Left, joined.Right) is { } rotation:
          return rotation;
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor } binary:
          return new IrBinary(binary.Op, this.Word(binary.Left), this.Word(binary.Right));
        case IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder } division when this.IsWord(division.Left) && this.IsWord(division.Right):
          return new IrBinary(division.Op, this.Word(division.Left), this.Word(division.Right));
        // The bits a shift to the right brings down are there only in a word.
        case IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift when this.IsCount(shift.Right) && (shift.Op == IrBinaryOp.ShiftLeft || this.IsWord(shift.Left)):
          return new IrBinary(shift.Op, this.Word(shift.Left), this.Count(shift.Right));
        default:
          return Converted(IrType.U64, this.Inside(expression));
      }
    }

    /// <summary>A count from 0 to 63 as an <c>i32</c>.</summary>
    private IrExpr Count(IrExpr count) => count is IrConst ? count : this.Plain(count) is { Type.IsInteger: true } plain ? Converted(IrType.I32, this.Value(plain)) : this.Value(count);

    /// <summary>A shift of any size by a count that is written; one that went through a <c>number</c> or an integer of any size is the integer it was, checked where it may be no <c>i32</c> (#4307).</summary>
    private IrBinary Shifted(IrBinary shift) {
      var count = shift.Right is IrConvert { Type.Kind: IrTypeKind.I32, Contract: IrConversion.Trap, Operand: var operand } && this.Plain(operand) is { Type.IsInteger: true } plain && (!operand.Type.IsInteger || this.IsI32(plain))
        ? Converted(IrType.I32, this.Value(plain), this.IsI32(plain) ? IrConversion.Wrap : IrConversion.Trap)
        : this.Value(shift.Right);
      return shift with { Left = this.Stored(shift.Left, false), Right = count };
    }

    /// <summary>Whether an integer is known to be one of 32 bits.</summary>
    private bool IsI32(IrExpr value) => this.RangeOf(value) is { } range && ValueRange.Of(IrType.I32).Covers(range);

    /// <summary>Whether an integer is <c>2^64 - 1</c>.</summary>
    private bool IsFull(IrExpr value) => value switch {
      IrBigConst constant => constant.Value == ulong.MaxValue,
      IrConst { Type.Kind: IrTypeKind.U64, Value: -1 } => true,
      IrConstRef { Type.Kind: IrTypeKind.U64, Constant.Values: [-1] } => true,
      IrLocalRef { Local: var local } => this._masks.Contains(local),
      IrConvert { Type.IsBigInt: true, Operand: { Type.Kind: IrTypeKind.U64 } operand } => this.IsFull(operand),
      _ => false
    };

    // ---- Rotations ------------------------------------------------------------------------------

    /// <summary><c>x &gt;&gt; n | x &lt;&lt; 64 - n</c> of a word <c>x</c> and a count from 0 to 63, which is a rotation; for 0 the second part has no bit below 2^64.</summary>
    private IrIntrinsic? Rotation(IrExpr first, IrExpr second) {
      if (first is not IrBinary { Left: { Type.IsBigInt: true } rotated, Op: var op, Right: var count } || second is not IrBinary { Left: { Type.IsBigInt: true } other, Op: var opposite, Right: var rest }
        || (op, opposite) is not ((IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight) or (IrBinaryOp.ShiftRight, IrBinaryOp.ShiftLeft))
        || Read(rotated) is not { } value || Read(other) != value || !this.IsWord(rotated))
        return null;

      // The part with the count itself names the direction.
      var (by, direction) = this.Completes(count, rest) ? (count, op) : this.Completes(rest, count) ? (rest, opposite) : default;
      return by is null ? null : new(direction == IrBinaryOp.ShiftLeft ? IrIntrinsicOp.RotateLeft : IrIntrinsicOp.RotateRight, IrType.U64, [this.Word(rotated), this.Count(by)]);

      static IrLocal? Read(IrExpr value) => value switch {
        IrLocalRef { Local: var local } => local,
        IrConvert { Operand: IrLocalRef { Type.Kind: IrTypeKind.U64, Local: var local } } => local,
        _ => null
      };
    }

    /// <summary>The integer of any size a conversion to <c>u64</c> cuts; anything else as it is.</summary>
    private static IrExpr Cut(IrExpr value) => value is IrConvert { Type.Kind: IrTypeKind.U64, Contract: IrConversion.Wrap, Operand: { Type.IsBigInt: true } operand } ? operand : value;

    /// <summary>Whether two counts are <c>n</c>, a variable or a constant from 0 to 63, and <c>64 - n</c>.</summary>
    private bool Completes(IrExpr count, IrExpr rest) {
      if (!this.IsCount(count))
        return false;

      if (this.Known(count) is { } number)
        return this.Known(rest) == WordBits - number;

      return this.Plain(rest) is IrBinary { Op: IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } difference && this.Known(difference.Left) == WordBits
        && this.Plain(difference.Right) is IrLocalRef { Local: var subtracted } && this.Plain(count) is IrLocalRef { Local: var counted } && subtracted == counted;
    }

    /// <summary>The only value a number has; <see langword="null"/> where it may have others.</summary>
    private Int128? Known(IrExpr value) => this.RangeOf(value) is { Min: var least, Max: var most } && least == most ? least : null;

    private static IrExpr Converted(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => value.Type == type ? value : new IrConvert(type, value, contract);

  }

}
