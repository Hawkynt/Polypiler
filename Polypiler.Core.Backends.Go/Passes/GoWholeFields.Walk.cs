using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// The statements in the order they run, and what each leaves behind.
public static partial class GoWholeFields {

  private sealed partial class Body {

    private static readonly IrConst _one = new(IrType.F64, BitConverter.DoubleToInt64Bits(1));

    /// <summary>How many closures and block values are around what is walked.</summary>
    private int _inner;

    /// <summary>Takes down what a method called for its effect left in the fields of its object.</summary>
    private void Leave(IrLocalRef target, string name, Body callee, Known known) {
      var written = fields.WrittenBy(name);
      foreach (var field in callee.Ended.Where(field => written?.Contains(field) != false))
        if (this.PlaceOf(new IrFieldLoad(target, field)) is { } place && callee.Left(field) is { } left)
          known.Set(place, left);
    }

    /// <summary>A block, and what is known behind it; <see langword="null"/> where nothing goes on.</summary>
    private (IrBlock Block, Known? Known) Block(IrBlock block, Known known) {
      Known? left = known.Copy();
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        (var made, left) = this.Statement(statement, left ?? new());
        statements.Add(made);
      }

      return (block with { Statements = statements }, left);
    }

    private (IrStmt Statement, Known? Known) Statement(IrStmt statement, Known known) {
      var blocks = IrTree.Blocks(statement);
      switch (statement) {
        case IrBlock block:
          return this.Block(block, known);
        case IrIf choice:
          known = this.Entered([choice.Condition], known);
          var condition = this.Expression(choice.Condition, known);
          var (then, behindThen) = this.Block(choice.Then, Left(this.If(choice.Condition, true, known)));
          var otherwise = Left(this.If(choice.Condition, false, known));
          var (other, behindElse) = choice.Else is { } alternative ? this.Block(alternative, otherwise) : (null, otherwise);
          return (choice with { Condition = condition, Then = then, Else = other }, behindThen is null ? behindElse : behindElse is null ? behindThen : behindThen.With(behindElse));
        case IrWhile or IrFor or IrDoWhile:
          return this.Loop(statement, known);
        case IrDeclare { Initializer: null } declaration:
          this.Write(declaration.Local, Interval.Of(0));
          known.Forget(place => place.Local == declaration.Local);
          if (this.PlaceOf(new IrLocalRef(declaration.Local)) is { } empty)
            known.Set(empty, Interval.Of(0));
          return (new IrDeclare(this.Now(declaration.Local), null), known);
        case IrDeclare { Initializer: { } first } declaration:
          return (new IrDeclare(this.Now(declaration.Local), this.Stored(declaration.Local, first, ref known)), known);
        case IrAssign assignment:
          return (new IrAssign(this.Now(assignment.Local), this.Stored(assignment.Local, assignment.Value, ref known)), known);
        case IrFieldStore store:
          return (this.Stored(store, ref known), known);
      }

      // Of any other statement with blocks nothing says which of them run, or how often, and some run code nobody names here.
      if (statement is not (IrExprStmt or IrStore or IrGlobalAssign or IrReturn or IrThrow))
        known = this.Without(statement, known);
      if (statement is IrForEachCollection { Element: var element, Value: var value })
        foreach (var local in new[] { element, value }.OfType<IrLocal>())
          this.Write(local, Interval.Of(local.Type));

      known = this.Entered(IrTree.Expressions(statement), known);
      IrExpr[] expressions = [.. IrTree.Expressions(statement).Select(expression => this.Expression(expression, known))];
      var left = Left(known);
      IrBlock[] inner = [.. blocks.Select(block => this.Block(block, left).Block)];
      if (statement is IrExprStmt { Expression: IrMethodCall { Target: IrLocalRef target } call } && fields.Leaving(call) is { } callee)
        this.Leave(target, call.Method.Function, callee, left);
      if (statement is IrReturn && this._inner == 0)
        this.Ends(left);
      return (IrTree.With(statement, expressions, inner), statement is IrReturn or IrThrow or IrRethrow or IrBreak or IrContinue ? null : left);
    }

    private (IrStmt Statement, Known? Known) Loop(IrStmt statement, Known known) {
      var body = IrTree.Blocks(statement)[0];
      var isContinued = IrBodies.Statements(body).Any(inner => inner is IrContinue);
      var test = IrTree.Expressions(statement)[0];
      known = this.Without(statement, known);
      if (statement is IrDoWhile) {
        var (repeated, behind) = this.Block(body, known);
        var tested = this.Entered([test], isContinued || behind is null ? known : behind);
        return (new IrDoWhile(repeated, this.Expression(test, tested)), this.Behind(body, test, tested, known));
      }

      var entered = this.Entered([test], known);
      var condition = this.Expression(test, entered);
      var inside = Left(this.If(test, true, entered));
      var (made, ending) = this.Block(body, inside);
      if (statement is not IrFor loop)
        return (new IrWhile(condition, made), this.Behind(body, test, entered, known));

      var step = this.Block(loop.Step, isContinued || ending is null ? this.Without(body, inside) : ending).Block;
      return (loop with { Condition = condition, Body = made, Step = step }, this.Behind(body, test, entered, known));
    }

    /// <summary>What is known behind a loop: that its condition does not hold, unless something else ended it.</summary>
    private Known Behind(IrBlock body, IrExpr test, Known entered, Known known)
      => IrBodies.Statements(body).Any(inner => inner is IrBreak) ? known : Left(this.If(test, false, entered));

    /// <summary>What is known whatever part of a statement has run, and however often.</summary>
    private Known Without(IrStmt statement, Known known) {
      var written = new Written(fields, IrTree.Nodes(statement), IrBodies.Statements(new IrBlock([statement])));
      known = known.Copy();
      known.Forget(place => written.Reaches(place));
      return known;
    }

    /// <summary>The end of a statement: what its expressions wrote is written.</summary>
    private static Known Left(Known known) {
      known = known.Copy();
      known.Moving(null);
      return known;
    }

    /// <summary>What is known while the expressions of a statement run: what they write has its value from before or the one from behind.</summary>
    private Known Entered(IReadOnlyList<IrExpr> expressions, Known known) {
      var written = new Written(fields, expressions.SelectMany(IrTree.Nodes), []);
      if (written.IsNone)
        return known;

      known = known.Copy();
      var steps = expressions.SelectMany(IrTree.Nodes).Select(fields.StepOf).OfType<IrStep>().ToList();
      // A step alone moves its place by one; whatever else writes a place, the step counts from any value it ever has.
      var alone = steps.Count == 1 && this.PlaceOf(steps[0].Target) is { } stepped && !new Written(fields, expressions.SelectMany(IrTree.Nodes).Where(node => fields.StepOf(node) is null), []).Reaches(stepped) ? stepped : null;
      var before = alone is null ? null : this.Of(alone, known);
      if (alone is not null)
        this.Stepped(steps[0], known);
      known.Forget(place => place != alone && written.Reaches(place));
      if (alone is null) {
        foreach (var step in steps)
          this.Stepped(step, known);
      } else {
        known.Move(alone, steps[0].Increment ? new(0, 1) : new(-1, 0));
        if (before is { } held && Moved(held, steps[0]) is { } after)
          known.Set(alone, held.With(after));
      }

      known.Moving(place => written.Reaches(place));
      return known;
    }

    private static Interval? Moved(Interval held, IrStep step) => held.IsNone ? Interval.None : Interval.Of(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, held, Interval.Of(1)) is { } moved && moved.Low > -_limit && moved.High < _limit ? moved : null;

    /// <summary>Takes down what a step writes.</summary>
    private void Stepped(IrStep step, Known known) {
      var next = this.Of(step.Target, known) is { } held ? Moved(held, step) : null;
      switch (step.Target) {
        case IrLocalRef target:
          this.Write(target.Local, next);
          break;
        case IrFieldLoad target:
          this.Write(target.Field, target.Field.Type.IsInteger && next?.IsIn(target.Field.Type) != true ? Interval.Of(target.Field.Type) : next);
          if (step.Increment)
            this.Keep(target.Target, target.Field, new IrBinary(IrBinaryOp.Add, target.Field.Type.Kind == IrTypeKind.F64 ? target : new IrConvert(IrType.F64, target), _one), known);
          break;
      }
    }

    private void Write(IrLocal local, Interval? value) {
      if (this._writes || !IsNumber(local.Type) || this._open.Contains(local))
        return;

      if (!this._held.TryGetValue(local, out var held))
        this._held.Add(local, held = new(Interval.None));
      this._grew |= held.With(value);
    }

    private void Write(IrField field, Interval? value) {
      if (!this._writes && !this._isStep)
        this._grew |= fields.Write(field, value);
    }

    /// <summary>Asks whether a value written to a field stays below what bounds the field, or one written to a bound above what it bounds.</summary>
    private void Keep(IrExpr target, IrField field, IrExpr value, Known known) {
      if (this._writes || this._isStep)
        return;

      var place = this.PlaceOf(new IrFieldLoad(target, field));
      foreach (var bound in fields.Bounds(field).ToList())
        if (place is null || !this.IsAtMost(value, place with { Field = bound }, known))
          this._grew |= fields.Exceeds(field, bound);
      foreach (var bounded in fields.Bounded(field).ToList())
        if (place is null || this.Of(place with { Field = bounded }, known) is not { } held || this.Of(value, known) is not { } least || (!held.IsNone && !least.IsNone && held.High > least.Low))
          this._grew |= fields.Exceeds(bounded, field);
    }

    /// <summary>The value a variable gets, and what is known behind it.</summary>
    private IrExpr Stored(IrLocal local, IrExpr value, ref Known known) {
      known = this.Entered([value], known);
      var number = IsNumber(local.Type) ? this.Of(value, known) : null;
      this.Write(local, number);
      var made = this._retyped.TryGetValue(local, out var retyped) ? this.Typed(value, retyped.Type, known) : this.Expression(value, known);
      known = this.Given(this.PlaceOf(new IrLocalRef(local)), place => place.Local == local, value, number, known);
      return made;
    }

    private IrFieldStore Stored(IrFieldStore store, ref Known known) {
      known = this.Entered([store.Target, store.Value], known);
      var number = IsNumber(store.Field.Type) ? this.Of(store.Value, known) : null;
      this.Write(store.Field, number);
      this.Keep(store.Target, store.Field, store.Value, known);
      var field = fields.Now(store.Field);
      var made = new IrFieldStore(this.Expression(store.Target, known), field, field == store.Field ? this.Expression(store.Value, known) : this.Typed(store.Value, field.Type, known));
      // The objects of two variables may be the same one.
      known = this.Given(this.PlaceOf(new IrFieldLoad(store.Target, store.Field)), place => ReferenceEquals(place.Field, store.Field), store.Value, number, known);
      return made;
    }

    private Known Given(Place? place, Func<Place, bool> gone, IrExpr value, Interval? number, Known known) {
      // x = x + 2 moves what is known of x.
      Int128? by = place is not null && this.SumOf(value, known) is { Second: null } sum && sum.First == place ? sum.By : null;
      var isFresh = place is not null && !IrTree.Nodes(value).Any(node => this.PlaceOf(node) is { } read && gone(read));
      known = known.Copy();
      if (by is { } much)
        known.Move(place!, Interval.Of(much));
      known.Forget(other => gone(other) && (by is null || other != place));
      if (place is not null && number is { } held) {
        known.Set(place, held);
        if (isFresh)
          this.Given(place, value, known);
      }

      known.Moving(null);
      return known;
    }

    // ---- The integers ---------------------------------------------------------------------------

    /// <summary>An expression with the integers in it read as the floats they were.</summary>
    private IrExpr Expression(IrExpr expression, Known known) {
      switch (expression) {
        case IrLocalRef reference:
          return this._retyped.TryGetValue(reference.Local, out var local) ? new IrConvert(IrType.F64, new IrLocalRef(local)) : expression;
        case IrFieldLoad load:
          return Float(load, this.Read(load, known));
        case IrStep step:
          return Float(step, this.Read(step, known));
        case IrBind bind:
          this.Write(bind.Local, IsNumber(bind.Local.Type) ? this.Of(bind.Value, known) : null);
          return Float(bind, this.Read(bind, known));
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } both:
          return new IrBinary(both.Op, this.Expression(both.Left, known), this.Expression(both.Right, this.If(both.Left, both.Op == IrBinaryOp.LogicalAnd, known)));
        case IrBinary { Left.Type.Kind: IrTypeKind.F64 } test when this._writes && (this.IsInteger(test.Left) || this.IsInteger(test.Right)) && this.Answer(test, known) is { } answer:
          return new IrConst(IrType.Bool, answer ? 1 : 0);
        case IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Type.Kind: IrTypeKind.F64, Arguments: [var rounded] } when this._writes && this.IsInteger(rounded) && this.Of(rounded, known) is not null:
          return this.Expression(rounded, known);
        case IrConditional choice when this._writes && this.Expression(choice.Condition, known) is IrConst { Value: var chosen }:
          return this.Expression(chosen != 0 ? choice.WhenTrue : choice.WhenFalse, this.If(choice.Condition, chosen != 0, known));
        case IrConditional choice:
          return new IrConditional(this.Expression(choice.Condition, known), this.Expression(choice.WhenTrue, this.If(choice.Condition, true, known)), this.Expression(choice.WhenFalse, this.If(choice.Condition, false, known)));
        case IrConvert { Type.IsInteger: true, Operand.Type.Kind: IrTypeKind.F64 } conversion when this._writes && this.Of(conversion.Operand, known) is { } whole && whole.IsIn(conversion.Type) && this.IsInteger(conversion.Operand):
          return this.Typed(conversion.Operand, conversion.Type, known);
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } cut] } when this._writes && this.Of(cut, known) is { } number && number.IsIn(expression.Type) && this.IsInteger(cut):
          return this.Typed(cut, expression.Type, known);
        case IrLambda lambda:
          return lambda with { Body = this.Inner(lambda.Body) };
        case IrBlockValue value:
          return new IrBlockValue(this.Inner(value.Body), this.Expression(value.Value, new()));
        default:
          var operands = IrTree.Operands(expression);
          return operands.Count == 0 || expression is IrRef ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Expression(operand, known))]);
      }
    }

    /// <summary>Whether leaving out an expression takes nothing away: it computes with variables alone, and none of its operators traps.</summary>
    private static bool IsSilent(IrExpr expression)
      => IrPurity.IsPure(expression) || IrTree.Nodes(expression).All(node => node is IrLocalRef or IrConst or IrConvert { Operand.Type.Kind: IrTypeKind.F64, Contract: IrConversion.Saturate } or IrConvert { Type.Kind: IrTypeKind.F64 } or IrBinary { Type.Kind: IrTypeKind.F64 or IrTypeKind.Bool });

    /// <summary>What a comparison of numbers that do nothing always gives; <see langword="null"/> where that depends.</summary>
    private bool? Answer(IrBinary test, Known known)
      => !IsSilent(test) || this.Of(test.Left, known) is not { IsNone: false } left || this.Of(test.Right, known) is not { IsNone: false } right ? null : test.Op switch {
        IrBinaryOp.Less => left.High < right.Low ? true : left.Low >= right.High ? false : null,
        IrBinaryOp.LessOrEqual => left.High <= right.Low ? true : left.Low > right.High ? false : null,
        IrBinaryOp.Greater => left.Low > right.High ? true : left.High <= right.Low ? false : null,
        IrBinaryOp.GreaterOrEqual => left.Low >= right.High ? true : left.High < right.Low ? false : null,
        // The test the frontend writes in front of an index, f64(i32(i)) == i.
        IrBinaryOp.Equal => this.SumOf(test.Left, known) is { First: not null } one && one == this.SumOf(test.Right, known) ? true : null,
        _ => null
      };

    /// <summary>The body of a closure or a block value, which may run at any time.</summary>
    private IrBlock Inner(IrBlock body) {
      ++this._inner;
      var (block, _) = this.Block(body, new());
      --this._inner;
      return block;
    }

    /// <summary>A place, a step or a variable written and read, of the type it has now.</summary>
    private IrExpr Read(IrExpr expression, Known known) => expression switch {
      IrLocalRef reference => new IrLocalRef(this.Now(reference.Local)),
      IrFieldLoad load => new IrFieldLoad(this.Expression(load.Target, known), fields.Now(load.Field)),
      // A copy made by `with` would keep the type of the float.
      IrStep step => new IrStep(this.Read(step.Target, known), step.Increment, step.Postfix, step.Trap),
      IrBind bind => this._retyped.TryGetValue(bind.Local, out var local) ? new IrBind(local, this.Typed(bind.Value, local.Type, known)) : bind with { Value = this.Expression(bind.Value, known) },
      _ => this.Expression(expression, known)
    };

    /// <summary>What was read, as the float it was before.</summary>
    private static IrExpr Float(IrExpr was, IrExpr read) => was.Type.Kind == IrTypeKind.F64 && read.Type.IsInteger ? new IrConvert(IrType.F64, read) : read;

    /// <summary>Whether a number is computed from an integer that was a float.</summary>
    private bool IsInteger(IrExpr expression) => expression switch {
      IrLocalRef reference => this._retyped.ContainsKey(reference.Local),
      IrFieldLoad load => fields.Now(load.Field) != load.Field,
      IrStep step => this.IsInteger(step.Target),
      IrBinary or IrIntrinsic => IrTree.Operands(expression).Any(this.IsInteger),
      _ => false
    };

    /// <summary>A whole number computed with integers; every number on the way there fits the type it is computed with.</summary>
    private IrExpr Typed(IrExpr expression, IrType type, Known known) {
      switch (expression) {
        case IrConst or IrConstRef when this.Of(expression, known) is { IsNone: false } number:
          return new IrConst(type, (long)number.Low);
        case IrConvert conversion when IsNumber(conversion.Operand.Type) && conversion.Operand.Type.IsInteger:
          return To(this.Expression(conversion.Operand, known), type);
        case IrLocalRef or IrFieldLoad or IrStep or IrBind when this.Read(expression, known) is { Type.IsInteger: true } read:
          return To(read, type);
        case IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Arguments: [var rounded] } when this.Of(rounded, known) is not null:
          return this.Typed(rounded, type, known);
        case IrConditional choice:
          var (yes, no) = (this.If(choice.Condition, true, known), this.If(choice.Condition, false, known));
          return new IrConditional(this.Expression(choice.Condition, known), this.Typed(choice.WhenTrue, type, yes), this.Typed(choice.WhenFalse, type, no));
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Remainder } or IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max } when this.Of(expression, known) is not null:
          var operands = IrTree.Operands(expression);
          var wide = operands.Append(expression).All(part => this.Of(part, known) is { } value && value.IsIn(IrType.I32)) ? IrType.I32 : IrType.I64;
          IrExpr[] parts = [.. operands.Select(operand => this.Typed(operand, wide, known))];
          return To(expression is IrIntrinsic chosen ? chosen with { Type = wide, Arguments = parts } : IrTree.With(expression, parts), type);
        default:
          return new IrConvert(type, this.Expression(expression, known), IrConversion.Saturate);
      }

      static IrExpr To(IrExpr value, IrType type) => value.Type == type ? value : new IrConvert(type, value);
    }

  }

}
