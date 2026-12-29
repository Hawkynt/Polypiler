using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoBigWords {

  /// <summary>A function as it is there, or the copy of one: its places, what reads and writes them, and the function with words in them.</summary>
  private sealed partial class Body {

    private readonly Calls _calls;

    /// <summary>The function whose parameters are variables of their own from where it assigns them.</summary>
    private readonly IrFunction _function;

    /// <summary>The parameters by the variables that took their place.</summary>
    private readonly Dictionary<IrLocal, IrLocal> _own = [];

    private readonly Dictionary<IrLocal, Place> _locals;

    /// <summary>The elements of the arrays and lists an expression makes.</summary>
    private readonly Dictionary<IrExpr, Place> _made = new(ReferenceEqualityComparer.Instance);

    /// <summary>What the function returns.</summary>
    private readonly Place _result;

    /// <summary>The intervals of the integers that become numbers of any size or count a shift, where they stand.</summary>
    private readonly Dictionary<IrExpr, ValueRange> _ranges = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables that hold <c>2^64 - 1</c> for as long as they live.</summary>
    private readonly HashSet<IrLocal> _masks;

    /// <summary>What holds in front of a statement; <see langword="null"/> in a function whose variables change where no assignment stands.</summary>
    private RangeAnalysis? _facts;

    /// <param name="function">The function.</param>
    /// <param name="calls">What its calls go to.</param>
    /// <param name="isFixed">Whether its parameters and its result keep their types.</param>
    /// <param name="isKept">Whether it stays for the callers of the package, which may give it an array or get one.</param>
    public Body(IrFunction function, Calls calls, bool isFixed, bool isKept) {
      this.Function = function;
      this.Name = function.Name;
      this.IsKept = isKept;
      this._calls = calls;
      var isOfAnySize = IrTree.Nodes(function.Body).Any(node => IsFollowed(node.Type)) || function.Parameters.Concat(function.Locals).Any(local => IsFollowed(local.Type));
      this._function = isOfAnySize ? this.Split(function) : function;
      this._locals = this._function.Parameters.Concat(this._function.Locals).Where(local => !local.IsReference && IsFollowed(local.Type)).Distinct().ToDictionary(local => local, _ => new Place());
      this._result = new() { IsPinned = isFixed || !IsFollowed(function.ReturnType) };
      foreach (var parameter in function.Parameters.Where(_ => isFixed))
        this.Pin(parameter);

      var writes = isOfAnySize ? IrBodies.Writes(this._function.Body) : [];
      this._masks = isOfAnySize ? [.. IrBodies.Statements(this._function.Body).OfType<IrDeclare>().Where(declaration => declaration is { Local.Type.Kind: IrTypeKind.U64, Initializer: IrConst { Value: -1 } } && !writes.ContainsKey(declaration.Local)).Select(declaration => declaration.Local)] : [];
      var blocks = isOfAnySize ? Blocks(this._function.Body).ToList() : [];
      if (isOfAnySize && IrReferences.Bound(this._function).Count == 0 && !IrTree.Nodes(this._function.Body).Any(node => node is IrBlockValue) && blocks.Distinct(ReferenceEqualityComparer.Instance).Count() == blocks.Count)
        this._facts = new(this._function, Budget);
    }

    public IrFunction Function { get; }

    public bool IsKept { get; }

    public string Name { get; set; }

    public IEnumerable<Place> Places => this._locals.Values.Concat(this._made.Values).Append(this._result);

    /// <summary>Whether a parameter or the result is a word, or an array of such.</summary>
    public bool IsChanged => this._result.Root.IsWord || this.Function.Parameters.Any(this.IsWord);

    private bool IsWord(IrLocal local) => this._locals.TryGetValue(local, out var place) && place.Root.IsWord;

    private static IEnumerable<IrBlock> Blocks(IrBlock block)
      => block.Statements.SelectMany(statement => statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(Blocks).Prepend(block);

    /// <summary>
    /// The function with a variable of its own for every parameter of any size that a statement of its body assigns:
    /// <c>value = value &amp; mask</c> says nothing about what the callers give, but all about what follows.
    /// </summary>
    private IrFunction Split(IrFunction function) {
      foreach (var parameter in function.Parameters.Where(parameter => parameter is { Type.IsBigInt: true, IsReference: false })) {
        var statements = function.Body.Statements;
        var first = statements.TakeWhile(statement => statement is not IrAssign { Local: var assigned } || assigned != parameter).Count();
        if (first == statements.Count || IrReferences.Bound(function).Contains(parameter)
          || IrTree.Nodes(function.Body).Any(node => node is IrLambda lambda && lambda.Captures.Contains(parameter))
          || IrBodies.Writes(new IrBlock([.. statements.Take(first)])).ContainsKey(parameter))
          continue;

        var own = Named(function.Parameters.Concat(function.Locals), parameter.Name, parameter.Type);
        this._own.Add(own, parameter);
        var renaming = new Renaming(new() { [parameter] = own });
        function = function with {
          Locals = [.. function.Locals, own],
          Body = new([.. statements.Take(first), new IrDeclare(own, ((IrAssign)statements[first]).Value) { Origins = statements[first].Origins }, .. statements.Skip(first + 1).Select(renaming.Statement)]) { Origins = function.Body.Origins }
        };
      }

      return function;
    }

    /// <summary>A variable of a type under a name none of the others has.</summary>
    private static IrLocal Named(IEnumerable<IrLocal> others, string name, IrType type) {
      var taken = others.Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
      return new(Enumerable.Range(2, taken.Count + 1).Select(number => $"{name}${number}").First(candidate => !taken.Contains(candidate)), type);
    }

    // ---- What is read and written ---------------------------------------------------------------

    private void Pin(IrLocal? local) {
      if (local is not null && this._locals.TryGetValue(local, out var place))
        place.Root.IsPinned = true;
    }

    /// <summary>The place an expression reads, or the one of the elements of the array it gives; <see langword="null"/> for what is not followed.</summary>
    private Place? PlaceOf(IrExpr expression) => expression switch {
      _ when !IsFollowed(expression.Type) => null,
      IrLocalRef reference => this._locals.GetValueOrDefault(reference.Local)?.Root,
      IrBind bind => this._locals.GetValueOrDefault(bind.Local)?.Root,
      IrArrayLoad load => this.PlaceOf(load.Array),
      IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListRemoveLast, Arguments: [var list, ..] } => this.PlaceOf(list),
      IrCall or IrMethodCall => this._calls.Called(this, expression) is { } called && IsFollowed(called.Function.ReturnType) ? called._result.Root : null,
      IrConditional { Type.IsBigInt: false } choice => this.PlaceOf(choice.WhenTrue),
      IrBlockValue { Type.IsBigInt: false } value => this.PlaceOf(value.Value),
      _ => this._made.GetValueOrDefault(expression)?.Root
    };

    /// <summary>Collects what is written to the places.</summary>
    public void Walk() => this.Block(this._function.Body, true, []);

    /// <summary>Goes through the statements of a block.</summary>
    /// <param name="block">The block.</param>
    /// <param name="isPlain">Whether the range analysis knows its points.</param>
    /// <param name="known">The constants variables hold in front of it.</param>
    private void Block(IrBlock block, bool isPlain, Dictionary<IrLocal, BigInteger> known) {
      foreach (var (index, statement) in block.Statements.Index()) {
        if (statement is IrBlock inner) {
          this.Block(inner, isPlain, known);
          continue;
        }

        var expressions = IrTree.Expressions(statement);
        // The condition of a loop and a filter run again behind the statement's own blocks.
        ProgramPoint? point = !isPlain || statement is IrWhile or IrFor or IrDoWhile or IrTry || expressions.Any(expression => TreeDataflow<ValueRange>.Writes(expression).Count > 0) ? null : new(block, index);
        foreach (var expression in expressions)
          this.Visit(expression, point);

        var gathered = this.Gathered(statement, known);
        this.Written(statement, expressions);
        // What the loop gathers fits, so the statement writes nothing that has to be looked at.
        if (gathered is not null)
          this._gathered.Add(gathered);
        foreach (var body in IrTree.Blocks(statement))
          this.Block(body, isPlain, []);

        foreach (var changed in IrBodies.Writes(new([statement])).Keys)
          known.Remove(changed);
        if (statement is not (IrDeclare or IrAssign))
          continue;

        var (local, value) = Target(statement);
        if ((value is null ? BigInteger.Zero : Constant(value)) is { } constant)
          known[local] = constant;
        else
          known.Remove(local);
      }
    }

    /// <summary>The statements with which a counted loop gathers a word.</summary>
    private readonly HashSet<IrStmt> _gathered = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variable an assignment or a declaration writes, and the value.</summary>
    private static (IrLocal Local, IrExpr? Value) Target(IrStmt statement) {
      if (statement is IrAssign assignment)
        return (assignment.Local, assignment.Value);

      var declaration = (IrDeclare)statement;
      return (declaration.Local, declaration.Initializer);
    }

    /// <summary>Notes what a statement writes itself.</summary>
    private void Written(IrStmt statement, IReadOnlyList<IrExpr> expressions) {
      switch (statement) {
        case IrDeclare or IrAssign when this._gathered.Contains(statement):
          return;
        case IrDeclare or IrAssign:
          var (local, value) = Target(statement);
          if (value is not null)
            this.Flow(this._locals.GetValueOrDefault(local), value);
          return;
        case IrReturn { Value: { } returned }:
          this.Flow(this._result, returned);
          return;
        case IrStore store:
          this.Flow(this.PlaceOf(store.Array), store.Value);
          return;
        case IrForEachCollection { Element: { } element } loop when this._locals.TryGetValue(element, out var each):
          if (loop.Collection.Type.Element == element.Type && this.PlaceOf(loop.Collection) is { } elements)
            Place.Join(each, elements);
          else
            each.Root.IsPinned = true;
          this.Pin(loop.Value);
          return;
        case IrForEachCollection loop:
          this.Pin(loop.Value);
          break;
        case IrForEachSequence loop:
          this.Pin(loop.Element);
          break;
      }

      foreach (var expression in expressions.Where(expression => statement is not IrExprStmt && IsArray(expression.Type)))
        this.Flow(null, expression);
    }

    /// <summary>A value that goes to a place, or to where nothing is followed.</summary>
    private void Flow(Place? target, IrExpr value) {
      if (value.Type.IsBigInt) {
        target?.Root.Writes.Add((this, value));
        return;
      }

      if (!IsArray(value.Type)) {
        // The value of a type parameter.
        if (target is not null)
          target.Root.IsPinned = true;
        return;
      }

      var source = this.PlaceOf(value);
      if (target is not null && source is not null)
        Place.Join(target, source);
      else if ((target ?? source)?.Root is { } alone)
        alone.IsPinned = true;
    }

    /// <summary>Walks an expression.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="point">Where it stands, for the range analysis.</param>
    private void Visit(IrExpr expression, ProgramPoint? point) {
      if (expression is IrLambda lambda) {
        foreach (var local in lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals))
          this.Pin(local);
        return;
      }

      if (expression is IrBlockValue block)
        this.Block(block.Body, false, []);

      var operands = IrTree.Operands(expression);
      foreach (var operand in operands)
        this.Visit(operand, point);

      switch (expression) {
        case IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift:
          this.Note(shift.Right, point);
          return;
        case IrConvert { Type.IsBigInt: true } or IrConvert { Type.IsInteger: true, Operand.Type.IsBigInt: true }:
          this.Note(expression, point);
          return;
        case IrBind bind:
          this.Flow(this._locals.GetValueOrDefault(bind.Local), bind.Value);
          return;
        case IrNull or IrNewArray when IsArray(expression.Type):
          this.Made(expression);
          return;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray } when IsArray(expression.Type):
          var made = this.Made(expression);
          foreach (var element in operands.Where(operand => !operand.Type.IsInteger))
            this.Flow(made, element);
          return;
        case IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListSet or IrCollectionOp.ListInsert } when IsArray(operands[0].Type):
          foreach (var stored in operands.Skip(1).Where(operand => IsFollowed(operand.Type)))
            this.Flow(this.PlaceOf(operands[0]), stored);
          return;
        case IrArrayLoad or IrArrayLength or IrIsNull:
        case IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast or IrCollectionOp.ListClear }:
        case IrBlockValue:
          return;
        case IrConditional { Type: var type } choice when IsArray(type):
          this.Flow(this.PlaceOf(choice.WhenTrue), choice.WhenFalse);
          return;
        case IrCall or IrMethodCall when this._calls.Called(this, expression) is { } called:
          foreach (var (parameter, argument) in called.Function.Parameters.Zip(operands))
            this.Flow(called._locals.GetValueOrDefault(parameter), argument);
          return;
        // The place itself: it is written as well.
        case IrRef { Place: var bound }:
          if (this.PlaceOf(bound) is { } place)
            place.IsPinned = true;
          return;
      }

      foreach (var operand in operands.Where(operand => IsArray(operand.Type)))
        this.Flow(null, operand);
    }

    private Place Made(IrExpr expression) {
      if (!this._made.TryGetValue(expression, out var place))
        this._made.Add(expression, place = new());
      return place;
    }

    // ---- Intervals ------------------------------------------------------------------------------

    /// <summary>Notes the interval of the integer behind a conversion or a count.</summary>
    private void Note(IrExpr value, ProgramPoint? point) {
      var carried = Carried(value, this._calls.Functions);
      if (carried is IrBinary { Type.Kind: IrTypeKind.F64, Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } sum) {
        this.Note(sum.Left, point);
        this.Note(sum.Right, point);
      }

      if (carried is IrConst || !carried.Type.IsInteger)
        return;

      var range = this.Range(carried, point);
      this._ranges[carried] = this._ranges.TryGetValue(carried, out var known) ? new(Int128.Min(known.Min, range.Min), Int128.Max(known.Max, range.Max)) : range;
    }

    /// <summary>The interval of an integer.</summary>
    private ValueRange Range(IrExpr expression, ProgramPoint? point) {
      var type = ValueRange.Of(expression.Type);
      switch (expression) {
        case IrConst constant:
          return ValueRange.Of(IrOperators.Number(constant.Type, constant.Value));
        case IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount }:
          return new(0, int.MaxValue);
        case IrConvert { Operand: { Type.IsInteger: true } operand }:
          return this.Range(operand, point) is var kept && type.Covers(kept) ? kept : type;
        // A function of one operator, as `And32(a, b)`, is still a call here.
        case IrCall call when this._calls.Functions.GetValueOrDefault(call.Function) is { Body.Statements: [IrReturn { Value: { } given }] } function && function.Parameters.All(parameter => !parameter.IsReference) && !IrTree.Nodes(given).Any(node => node is IrCall or IrLambda or IrBlockValue):
          return this.Range(With(given, function.Parameters.Zip(call.Arguments).ToDictionary(pair => pair.First, pair => pair.Second)), point);
        // What is declared with its value and never written again is that value, wherever it is read (#4330).
        case IrLocalRef { Local: var local } when this.Fixed.Remove(local, out var value):
          var bound = this.Range(value, null);
          this.Fixed.Add(local, value);
          return point is not null && this.Found(expression, point) is { } here ? new(Int128.Max(bound.Min, here.Min), Int128.Min(bound.Max, here.Max)) : bound;
        case IrBinary { Op: IrBinaryOp.And } mask:
          var (left, right) = (this.Range(mask.Left, point), this.Range(mask.Right, point));
          return left.Min >= 0 && right.Min >= 0 ? new(0, Int128.Min(left.Max, right.Max)) : right.Min >= 0 ? right with { Min = 0 } : left.Min >= 0 ? left with { Min = 0 } : type;
      }

      return this.Found(expression, point) ?? type;
    }

    /// <summary>An expression with other expressions in the place of its variables.</summary>
    private static IrExpr With(IrExpr expression, Dictionary<IrLocal, IrExpr> values)
      => expression is IrLocalRef { Local: var local } ? values.GetValueOrDefault(local, expression)
        : IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(operand => With(operand, values))]) : expression;

    /// <summary>The interval the range analysis knows at a point; <see langword="null"/> where it knows none.</summary>
    private ValueRange? Found(IrExpr expression, ProgramPoint? point) {
      if (point is not { } at || this._facts is not { } facts || !IrTree.Nodes(expression).OfType<IrLocalRef>().All(read => facts.Layout.Defined(read.Local, at)))
        return null;

      try {
        return facts.At(expression, at) is { IsEmpty: false } found && ValueRange.Of(expression.Type).Covers(found) ? found : null;
      } catch (FactBudgetException) {
        this._facts = null;
        return null;
      }
    }

    private Dictionary<IrLocal, IrExpr>? _fixed;

    /// <summary>The values of the integers one declaration writes and nothing else.</summary>
    private Dictionary<IrLocal, IrExpr> Fixed => this._fixed ??= FixedOf(this._function);

    private static Dictionary<IrLocal, IrExpr> FixedOf(IrFunction function) {
      var writes = IrBodies.Writes(function.Body);
      return IrBodies.Statements(function.Body).OfType<IrDeclare>().GroupBy(declaration => declaration.Local)
        .Where(group => group.Key is { Type.IsInteger: true, IsReference: false } && !writes.ContainsKey(group.Key) && !function.Parameters.Contains(group.Key) && group.Count() == 1 && group.Single().Initializer is not null)
        .ToDictionary(group => group.Key, group => group.Single().Initializer!);
    }

    /// <summary>The interval of an integer, also of one held in a <c>number</c> or in an integer of any size; <see langword="null"/> where none is known.</summary>
    private ValueRange? RangeOf(IrExpr value) => value switch {
      IrConst { Type.IsInteger: true } constant => ValueRange.Of(IrOperators.Number(constant.Type, constant.Value)),
      IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is var number && Math.Truncate(number) == number && Math.Abs(number) <= int.MaxValue => ValueRange.Of((Int128)number),
      IrConvert { Operand: var operand, Type: var type } => this.RangeOf(operand) is { } kept && IsHeldBy(kept, type) ? kept : type.IsInteger ? ValueRange.Of(type) : null,
      IrCall { Arguments: [var argument] } when !ReferenceEquals(Carried(value, this._calls.Functions), value) => this.RangeOf(argument),
      { Type.IsInteger: true } => this._ranges.TryGetValue(value, out var noted) ? noted : ValueRange.Of(value.Type),
      // What whole numbers give below 2^53 is exact.
      IrBinary { Type.Kind: IrTypeKind.F64, Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } sum when this.RangeOf(sum.Left) is { } left && this.RangeOf(sum.Right) is { } right
        => Computed(sum.Op, left, right) is var range && IsHeldBy(range, IrType.F64) ? range : null,
      _ => null
    };

    /// <summary>The interval of a sum, a difference or a product; every number where the product may leave the 128 bits it is counted in.</summary>
    private static ValueRange Computed(IrBinaryOp op, ValueRange left, ValueRange right) {
      if (!IsHeldBy(left, IrType.F64) || !IsHeldBy(right, IrType.F64))
        return ValueRange.Unknown;

      if (op == IrBinaryOp.Add)
        return new(left.Min + right.Min, left.Max + right.Max);

      if (op == IrBinaryOp.Subtract)
        return new(left.Min - right.Max, left.Max - right.Min);

      Int128[] corners = [left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max];
      return new(corners.Min(), corners.Max());
    }

    /// <summary>Whether a type holds every integer of an interval exactly.</summary>
    private static bool IsHeldBy(ValueRange range, IrType type)
      => type.IsBigInt || (type.IsInteger ? ValueRange.Of(type).Covers(range) : type == IrType.F64 && range.Min >= -_mostExact && range.Max <= _mostExact);

    /// <summary>The largest integer up to which a <c>number</c> holds every one.</summary>
    private static readonly Int128 _mostExact = Int128.One << 53;

    /// <summary>A number without the conversions that keep it.</summary>
    private IrExpr Plain(IrExpr value) => value switch {
      IrConvert { Operand: var operand, Type: var type } when this.RangeOf(operand) is { } kept && IsHeldBy(kept, type) => this.Plain(operand),
      IrCall { Arguments: [var argument] } when !ReferenceEquals(Carried(value, this._calls.Functions), value) && this.RangeOf(argument) is not null => this.Plain(argument),
      _ => value
    };

    /// <summary>Whether the count of a shift is known to be from 0 to 63.</summary>
    private bool IsCount(IrExpr count) => this.RangeOf(count) is { Min: var least, Max: var most } && least >= 0 && most < WordBits;

    // ---- Values ---------------------------------------------------------------------------------

    /// <summary>Whether every value of an expression of type <c>bigint</c> is in <c>[0, 2^64)</c>.</summary>
    public bool IsWord(IrExpr value) => this.Size(value) <= WordBits;

    /// <summary>The number of bits that hold every value of an expression of type <c>bigint</c>, which is then not negative; <see langword="null"/> where none is known.</summary>
    private int? Size(IrExpr value) {
      switch (value) {
        case IrBigConst { Value.Sign: >= 0 } constant:
          return (int)constant.Value.GetBitLength();
        case IrConvert conversion:
          return this.RangeOf(conversion.Operand) is { Min: var least, Max: var highest } && least >= 0 ? BitLength(highest) : null;
        case IrConditional choice:
          return Max(this.Size(choice.WhenTrue), this.Size(choice.WhenFalse));
        case IrBlockValue block:
          return this.Size(block.Value);
        case IrBinary { Type.IsBigInt: true }:
          break;
        default:
          return this.PlaceOf(value) is { IsExact: true } ? WordBits : null;
      }

      var binary = (IrBinary)value;
      var left = this.Size(binary.Left);
      if (binary.Op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight)
        return left is not { } bits || this.RangeOf(binary.Right) is not { } by || by.Min < 0 ? null
          : binary.Op == IrBinaryOp.ShiftRight ? Math.Max(0, bits - (int)Int128.Min(by.Min, bits))
          : by.Max <= WordBits ? bits + (int)by.Max : null;

      var right = this.Size(binary.Right);
      return binary.Op switch {
        // The two's complement of a value that is not negative has no bit above its own, whatever the other one is.
        IrBinaryOp.And => left is { } a && right is { } b ? Math.Min(a, b) : left ?? right,
        IrBinaryOp.Or or IrBinaryOp.Xor => Max(left, right),
        IrBinaryOp.Add => Max(left, right) + 1,
        IrBinaryOp.Multiply => left + right,
        IrBinaryOp.Divide when right is not null => left,
        IrBinaryOp.Remainder when left is not null => right is { } most ? Math.Min(left.Value, most) : null,
        _ => null
      };
    }

    private static int BitLength(Int128 value) => (int)((BigInteger)value).GetBitLength();

    private static int? Max(int? left, int? right) => left is { } a && right is { } b ? Math.Max(a, b) : null;

    // ---- What a loop gathers --------------------------------------------------------------------

    /// <summary>
    /// The statement with which a counted loop gathers a word, eight times <c>value = value &lt;&lt; 8 | next</c>, where the
    /// variable is 0 in front of the loop and every pass moves as many bits as <c>next</c> has.
    /// </summary>
    private IrStmt? Gathered(IrStmt statement, Dictionary<IrLocal, BigInteger> known) {
      var (condition, body, step) = statement switch {
        IrFor { Step.Statements: [var last] } loop => (loop.Condition, loop.Body.Statements, last),
        // What a `for` became: a `continue` would leave out the step.
        IrWhile { Body.Statements: [.., var last] } loop when !loop.Body.Statements.Any(Continues) => (loop.Condition, [.. loop.Body.Statements.SkipLast(1)], last),
        _ => ((IrExpr?)null, (IReadOnlyList<IrStmt>)[], (IrStmt?)null)
      };
      var writes = IrBodies.Writes(new(body));
      return condition is null || step is null || Passes(condition, writes, step, known) is not { } passes
        ? null
        : body.FirstOrDefault(part => part is IrAssign { Local: var local, Value: IrBinary { Op: IrBinaryOp.Or or IrBinaryOp.Add } joined }
          && known.TryGetValue(local, out var first) && first.IsZero && writes[local] == 1
          && (this.Gathers(local, joined.Left, joined.Right, passes) || this.Gathers(local, joined.Right, joined.Left, passes)));
    }

    /// <summary>Whether a <c>continue</c> in a statement goes on with the loop around it.</summary>
    private static bool Continues(IrStmt statement) => statement switch {
      IrContinue => true,
      IrBlock block => block.Statements.Any(Continues),
      IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => false,
      _ => IrTree.Blocks(statement).Any(Continues)
    };

    /// <summary>Whether <c>value &lt;&lt; count</c> and as many bits, once for every pass, stay below 2^64.</summary>
    private bool Gathers(IrLocal local, IrExpr moved, IrExpr next, BigInteger passes) {
      if (moved is not IrBinary { Op: IrBinaryOp.ShiftLeft, Left: IrLocalRef { Local: var read }, Right: var by } || read != local || next is not (IrBigConst or IrConvert)
        || this.RangeOf(by) is not { Min: var count, Max: var most } || count <= 0 || count != most || passes * (BigInteger)count > WordBits)
        return false;

      // The body has not been walked yet: the types and the masks have to do.
      this.Note(next, null);
      return this.Size(next) <= (int)count;
    }

    /// <summary>How often a loop runs at most whose counter goes by one from a constant to a constant and is written by its step alone; <see langword="null"/> for any other.</summary>
    private static BigInteger? Passes(IrExpr condition, Dictionary<IrLocal, int> writes, IrStmt step, Dictionary<IrLocal, BigInteger> known) {
      if (condition is not IrBinary { Left: IrLocalRef { Local: var counter }, Right: IrConst { Type.IsInteger: true } limit } test || !known.TryGetValue(counter, out var start) || writes.ContainsKey(counter))
        return null;

      var end = IrBigInts.Of(limit.Type, limit.Value);
      return (test.Op, Direction(step, counter)) switch {
        (IrBinaryOp.Less, 1) => end - start,
        (IrBinaryOp.LessOrEqual, 1) => end - start + 1,
        (IrBinaryOp.Greater, -1) => start - end,
        (IrBinaryOp.GreaterOrEqual, -1) => start - end + 1,
        _ => null
      };
    }

    /// <summary>1 for a step up by one, -1 for one down, 0 for any other statement.</summary>
    private static int Direction(IrStmt step, IrLocal counter) => step switch {
      IrExprStmt { Expression: IrStep { Target: IrLocalRef { Local: var stepped }, Increment: var isUp } } when stepped == counter => isUp ? 1 : -1,
      IrAssign { Local: var written, Value: IrBinary { Left: IrLocalRef { Local: var read }, Right: IrConst { Type.IsInteger: true, Value: var by }, Op: var op } } when by is 1 or -1 && written == counter && read == counter => op switch {
        IrBinaryOp.Add or IrBinaryOp.AddChecked => (int)by,
        IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked => -(int)by,
        _ => 0
      },
      _ => 0
    };

    private static BigInteger? Constant(IrExpr value) => value switch {
      IrBigConst constant => constant.Value,
      IrConst { Type: { IsInteger: true, IsEnum: false } type } constant => IrBigInts.Of(type, constant.Value),
      IrConvert { Type.IsBigInt: true, Operand: { Type.IsInteger: true } operand } => Constant(operand),
      _ => null
    };

  }

}
