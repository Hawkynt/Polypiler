using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

internal static partial class CppWordNumbers {

  /// <summary>A function as it is there, or the copy of one: its numbers, what reads and writes them, and the function with integers in their place.</summary>
  /// <param name="function">The function.</param>
  /// <param name="calls">What its calls go to.</param>
  /// <param name="isFixed">Whether its parameters and its result keep their types.</param>
  /// <param name="isLeft">Whether it begins as it did: the code of a library, and a constructor, which begins with the one of its base.</param>
  /// <param name="isKept">Whether it stays for the callers of the package, which may give it an array or get one.</param>
  private sealed class Body(IrFunction function, Calls calls, bool isFixed, bool isLeft, bool isKept) {

    private readonly Dictionary<IrLocal, Number> _locals = function.Parameters.Concat(function.Locals).Where(local => !local.IsReference && IsFollowed(local.Type)).Distinct().ToDictionary(local => local, _ => new Number());

    /// <summary>The numbers in the arrays and lists an expression makes.</summary>
    private readonly Dictionary<IrExpr, Number> _made = new(ReferenceEqualityComparer.Instance);

    /// <summary>What the function returns.</summary>
    private readonly Number _result = new() { IsPinned = isFixed || !IsFollowed(function.ReturnType) };

    /// <summary>What a parameter that keeps its type holds in the function, by the parameter.</summary>
    private readonly Dictionary<IrLocal, Number> _entered = [];

    private readonly Dictionary<IrLocal, IrLocal> _retyped = [];

    private int _depth;

    /// <summary>The variables something writes.</summary>
    private readonly HashSet<IrLocal> _written = [.. IrBodies.Writes(function.Body).Keys];

    public IrFunction Function => function;

    /// <summary>The bodies it calls, and the loops around the calls.</summary>
    public List<(Body Callee, int Depth)> Sites { get; } = [];

    /// <summary>The most loops around a call of it.</summary>
    public int Depth { get; set; }

    /// <summary>The number of its expressions.</summary>
    public int Size => IrTree.Nodes(function.Body).Count();

    public bool IsKept => isKept;

    public string Name { get; set; } = function.Name;

    public IEnumerable<Number> Numbers => this._locals.Values.Concat(this._made.Values).Append(this._result);

    /// <summary>Whether a parameter or the result is an integer.</summary>
    public bool IsChanged => this._result.Root.Type is not null || function.Parameters.Any(parameter => this.Type(parameter) is not null);

    /// <summary>The integer a parameter takes from its callers; <see langword="null"/> where it takes what it did.</summary>
    private IrType? Type(IrLocal parameter) => !this._entered.ContainsKey(parameter) && this._locals.TryGetValue(parameter, out var number) ? number.Root.Type : null;

    // ---- What is read and written ---------------------------------------------------------------

    /// <summary>Collects the reads and the writes.</summary>
    public void Walk() {
      foreach (var number in function.Parameters.Select(parameter => this._locals.GetValueOrDefault(parameter)).OfType<Number>().Append(this._result))
        number.Root.Signatures.Add(this);
      if (isFixed)
        foreach (var parameter in function.Parameters)
          this.Enter(parameter);
      this.Block(function.Body);
    }

    /// <summary>Takes a parameter that keeps its type for a variable of the function that is written once where it begins: with any number.</summary>
    private void Enter(IrLocal parameter) {
      if (isLeft || parameter.Type != IrType.F64) {
        this.Pin(parameter);
      } else if (this._locals.ContainsKey(parameter)) {
        var number = this._locals[parameter] = new() { IsEntered = true };
        this._entered.Add(parameter, number);
        this.Writes(number, Held.Any, -2);
      }
    }

    private void Pin(IrLocal? local) {
      if (local is not null && this._locals.TryGetValue(local, out var number))
        number.Root.IsPinned = true;
    }

    private void Block(IrBlock block) {
      foreach (var statement in block.Statements)
        this.Statement(statement);
    }

    private void Statement(IrStmt statement) {
      switch (statement) {
        case IrDeclare { Initializer: { } first } declaration:
          this.Into(this._locals.GetValueOrDefault(declaration.Local), first);
          return;
        case IrAssign assignment:
          this.Into(this._locals.GetValueOrDefault(assignment.Local), assignment.Value);
          return;
        case IrReturn { Value: { } value }:
          this.Into(this._result, value);
          return;
        case IrStore store when IsList(store.Array.Type):
          var array = this.List(store.Array);
          this.Visit(store.Index);
          this.Into(array, store.Value);
          return;
        case IrFieldStore store when calls.Field(store.Field) is { } field:
          this.Visit(store.Target);
          this.Into(field, store.Value);
          return;
        case IrGlobalAssign assignment when calls.Table(assignment.Global) is { } table:
          this.Into(table, assignment.Value);
          return;
        case IrExprStmt { Expression: var left } when IsList(left.Type):
          this.List(left);
          return;
        case IrExprStmt { Expression: var left } when left.Type == IrType.F64:
          this.Value(left, null, Use.None);
          return;
        case IrForEachCollection loop:
          this.Pin(loop.Element);
          this.Pin(loop.Value);
          break;
        case IrForEachSequence loop:
          this.Pin(loop.Element);
          break;
      }

      var blocks = IrTree.Blocks(statement);
      var loops = blocks.Count > 0 && statement is not (IrBlock or IrIf or IrSwitch or IrTry or IrUsing) ? 1 : 0;
      this._depth += loops;
      foreach (var expression in IrTree.Expressions(statement))
        this.Visit(expression);
      foreach (var block in blocks)
        this.Block(block);
      this._depth -= loops;
    }

    /// <summary>A value written to a number, or an array to a variable; <see langword="null"/> for a variable of another type.</summary>
    private void Into(Number? target, IrExpr value) {
      if (target is null || !IsFollowed(value.Type))
        this.Visit(value);
      else if (value.Type == IrType.F64)
        this.Value(value, target, Use.Float);
      else
        Number.Join(target, this.List(value));
    }

    /// <summary>An expression used for what the walk does not follow.</summary>
    private void Visit(IrExpr expression) {
      if (IsList(expression.Type))
        this.List(expression).Root.IsPinned = true;
      else if (expression.Type == IrType.F64)
        this.Value(expression, null, Use.Float);
      else
        this.Inside(expression);
    }

    /// <summary>The numbers of an array or a list.</summary>
    private Number List(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference when this._locals.TryGetValue(reference.Local, out var number):
          return number.Root;
        case IrFieldLoad load when calls.Field(load.Field) is { } field:
          this.Visit(load.Target);
          return field;
        case IrGlobalRef reference when calls.Table(reference.Global) is { } table:
          return table;
        case IrBind bind when this._locals.TryGetValue(bind.Local, out var bound):
          return Number.Join(bound, this.List(bind.Value));
        case IrConditional choice:
          this.Visit(choice.Condition);
          return Number.Join(this.List(choice.WhenTrue), this.List(choice.WhenFalse));
        case IrNull:
          return this.Made(expression);
        case IrNewArray creation:
          this.Visit(creation.Length);
          return this.Made(expression);
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements }:
          return this.Elements(expression, elements);
        case IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf, Arguments: var elements }:
          return this.Elements(expression, elements);
        // A row has the numbers all rows have.
        case IrArrayLoad { Array: var rows, Index: var row } when IsList(rows.Type):
          this.Visit(row);
          return this.List(rows);
        case IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var outer, var place] } when IsList(outer.Type):
          this.Visit(place);
          return this.List(outer);
        // The elements of one are written to the other. Nobody else has the array that is made for it: one type for both,
        // and rows are in both.
        case var copy when Source(copy) is { } source:
          var (read, written) = (this.List(source), this.Made(expression));
          if (IsNew(source) || !IsFlat(source.Type))
            return Number.Join(written, read);

          calls.Flows.Add((read, written));
          ++this._depth;
          this.Reads(read, written, Use.Float);
          --this._depth;
          return written;
        case IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [var part] } when IsOfList(part):
          return Number.Join(this.Made(expression), this.Viewed(part));
        case IrCall { Arguments: [var integers] } call when calls.Copies.Widened(call.Function) is { } integer:
          this.Visit(integers);
          var widened = this.Made(expression);
          ++this._depth;
          this.Writes(widened, Holding(integer), 1);
          --this._depth;
          return widened;
        case IrBlockValue value:
          this.Block(value.Body);
          return this.List(value.Value);
        case IrCall or IrMethodCall:
          return this.Called(expression)?._result.Root ?? new Number { IsPinned = true };
        default:
          this.Inside(expression);
          return new() { IsPinned = true };
      }
    }

    /// <summary>The numbers of the array or the list a view shows, whose range is read.</summary>
    private Number Viewed(IrExpr view) {
      var operands = IrTree.Operands(view);
      var number = view is IrIntrinsic { Op: IrIntrinsicOp.Slice } ? this.Viewed(operands[0]) : this.List(operands[0]);
      foreach (var bound in operands.Skip(1))
        this.Visit(bound);
      return number;
    }

    private Number Made(IrExpr expression) {
      if (!this._made.TryGetValue(expression, out var number))
        this._made.Add(expression, number = new());
      return number.Root;
    }

    private Number Elements(IrExpr expression, IReadOnlyList<IrExpr> elements) {
      var number = this.Made(expression);
      foreach (var element in elements)
        this.Into(number, element);
      return number;
    }

    /// <summary>A number read, and written to another one or used.</summary>
    private void Value(IrExpr expression, Number? target, Use use) {
      switch (expression) {
        case IrLocalRef reference when this._locals.TryGetValue(reference.Local, out var number):
          this.Reads(number, target, use);
          return;
        case IrFieldLoad load when calls.Field(load.Field) is { } field:
          this.Visit(load.Target);
          this.Reads(field, target, use);
          return;
        case IrBind bind when this._locals.TryGetValue(bind.Local, out var bound):
          this.Value(bind.Value, bound, Use.Float);
          this.Reads(bound, target, use);
          return;
        case IrArrayLoad load when IsList(load.Array.Type):
          var array = this.List(load.Array);
          this.Visit(load.Index);
          this.Reads(array, target, use);
          return;
        case IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var source, var index] } when IsList(source.Type):
          var list = this.List(source);
          this.Visit(index);
          this.Reads(list, target, use);
          return;
        // An integer passes the test as it is.
        case IrCall { Arguments: [var tested] } call when target is null && calls.Tests.Contains(call.Function):
          this.Value(tested, null, use is Use.Float ? use : Use.Integer);
          return;
        case IrCall or IrMethodCall when this.Called(expression) is { } called:
          this.Reads(called._result, target, use);
          return;
        case IrConditional choice:
          this.Visit(choice.Condition);
          this.Value(choice.WhenTrue, target, use);
          this.Value(choice.WhenFalse, target, use);
          return;
        case IrBlockValue value:
          this.Block(value.Body);
          this.Value(value.Value, target, use);
          return;
        case IrConst constant:
          this.Writes(target, Holding(BitConverter.Int64BitsToDouble(constant.Value)), 0);
          return;
        case IrConvert { Operand: { Type.IsInteger: true } integer }:
          var held = this.IsSmall(integer, null) ? Held.None : this.Holding(expression) ?? Holding(Inner(integer).Type);
          this.Writes(target, held, held == Held.Any ? -2 : 1);
          this.Visit(integer);
          return;
        // Whole numbers O0030 computes with integers once they are written to one.
        case IrBinary when this.Holding(expression) is { } whole and not Held.Any:
          this.Writes(target, whole, 1);
          this.Inside(expression);
          return;
        // What it is read from has been walked with the call.
        case IrCall or IrMethodCall:
          this.Writes(target, Held.Any, -2);
          return;
        default:
          this.Writes(target, Held.Any, -2);
          this.Inside(expression);
          return;
      }
    }

    private void Reads(Number number, Number? target, Use use) {
      var place = new Place(this, this._depth);
      number.Root.Reads.Add(new(target, use, place));
      target?.Root.Writes.Add(new(number, Held.None, 0, place));
    }

    private void Writes(Number? target, Held held, long cost) => target?.Root.Writes.Add(new(null, held, cost, new(this, this._depth)));

    /// <summary>What an integer of a type may be.</summary>
    private static Held Holding(IrType type) => type.Bits > 32 ? Held.Any : type.IsSigned ? Held.Negative : type.Bits == 32 ? Held.Large : Held.None;

    /// <summary>What a float made of integers may be, by their ranges; <see langword="null"/> where nothing is known of it.</summary>
    private Held? Holding(IrExpr value) => calls.Whole.Of(value) is not { } range ? null
      : range.Min < int.MinValue || range.Max > uint.MaxValue ? Held.Any
      : (range.Min < 0 ? Held.Negative : Held.None) | (range.Max > int.MaxValue ? Held.Large : Held.None);

    private static Held Holding(double value)
      => Math.Truncate(value) != value || (value == 0 && double.IsNegative(value)) ? Held.Any : value switch { >= 0 and <= int.MaxValue => Held.None, > 0 and <= uint.MaxValue => Held.Large, < 0 and >= int.MinValue => Held.Negative, _ => Held.Any };

    /// <summary>Whether a function returns nothing but numbers from 0 to 2^31 - 1 for arguments some of which are such numbers.</summary>
    public bool IsSmall(IReadOnlyList<bool> arguments) {
      var given = function.Parameters.Zip(arguments).Where(pair => pair.Second && !this._written.Contains(pair.First)).Select(pair => pair.First).ToHashSet();
      var returned = IrBodies.Statements(function.Body).OfType<IrReturn>().Select(result => result.Value).OfType<IrExpr>().ToList();
      return returned.Count > 0 && returned.TrueForAll(value => this.IsSmall(value, given));
    }

    /// <summary>Whether an integer lies between 0 and 2^31 - 1, so that it is the same in both types.</summary>
    /// <param name="integer">The integer.</param>
    /// <param name="given">The variables known to.</param>
    private bool IsSmall(IrExpr integer, HashSet<IrLocal>? given) {
      bool Is(IrExpr operand) => this.IsSmall(operand, given);
      return integer switch {
        IrConst constant => constant.Value is >= 0 and <= int.MaxValue,
        { Type: { IsInteger: true, IsSigned: false, Bits: < 32 } } => true,
        { Type: not { IsInteger: true, Bits: >= 32 } } => false,
        IrLocalRef reference => given?.Contains(reference.Local) == true,
        IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength } or IrCollection { Op: IrCollectionOp.ListCount } => true,
        IrConvert { Operand: { Type.IsInteger: true } operand } => Is(operand),
        IrConditional choice => Is(choice.WhenTrue) && Is(choice.WhenFalse),
        IrBinary { Op: IrBinaryOp.And } both => Is(both.Left) || Is(both.Right),
        IrBinary { Op: IrBinaryOp.Or or IrBinaryOp.Xor } both => Is(both.Left) && Is(both.Right),
        IrBinary { Op: IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical, Right: var count } shift => Is(shift.Left) || (shift.Type.Bits == 32 && (shift.Op == IrBinaryOp.ShiftRightLogical || !shift.Type.IsSigned) && count is IrConst { Value: var bits } && (bits & 31) != 0),
        IrCall call => calls.IsSmall(call.Function, [.. call.Arguments.Select(Is)]),
        IrMethodCall { Kind: IrMethodCallKind.Direct } call => calls.IsSmall(call.Method.Function, [.. IrTree.Operands(call).Select(Is)]),
        _ => false
      };
    }

    /// <summary>An integer before it was widened.</summary>
    public static IrExpr Inner(IrExpr integer)
      => integer is IrConvert { Operand: { Type.IsInteger: true } inner } && inner.Type.Bits < integer.Type.Bits && (integer.Type.IsSigned || !inner.Type.IsSigned) ? Inner(inner) : integer;

    /// <summary>What is inside an expression, by its kind.</summary>
    private void Inside(IrExpr expression) {
      switch (expression) {
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ } number] } when number.Type == IrType.F64:
          this.Value(number, null, Use.Word);
          return;
        case IrConvert { Type: { IsInteger: true } or { IsBigInt: true }, Operand: { } number } when number.Type == IrType.F64:
          this.Value(number, null, Use.Integer);
          return;
        case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when comparison.Left.Type == IrType.F64:
          this.Value(comparison.Left, null, IsWhole(comparison.Right) ? Use.Compared : Use.Float);
          this.Value(comparison.Right, null, IsWhole(comparison.Left) ? Use.Compared : Use.Float);
          return;
        case IrArrayLength { Array: var array } when IsList(array.Type):
          this.List(array);
          return;
        case IrIsNull { Value: var value } when IsList(value.Type):
          this.List(value);
          return;
        case IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListAdd or IrCollectionOp.ListSet or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListClear, Arguments: var filled } when IsList(filled[0].Type):
          this.Filled(filled);
          return;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear, Arguments: var stored } when IsList(stored[0].Type):
          this.Filled(stored);
          return;
        case IrIntrinsic { Op: IrIntrinsicOp.ViewFill, Arguments: [var view, var fill] } when IsOfList(view):
          this.Into(this.Viewed(view), fill);
          return;
        case IrIntrinsic { Op: IrIntrinsicOp.ViewCopy, Arguments: [var source, var target] } when IsOfList(source) && IsOfList(target):
          Number.Join(this.Viewed(source), this.Viewed(target));
          return;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy, Arguments: [var source, var from, var target, var to, var length] } when IsList(source.Type):
          Number.Join(this.List(source), this.List(target));
          foreach (var argument in new[] { from, to, length })
            this.Visit(argument);
          return;
        case IrCall or IrMethodCall:
          this.Called(expression);
          return;
        case IrBlockValue value:
          this.Block(value.Body);
          break;
        case IrLambda lambda:
          foreach (var local in lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals))
            this.Pin(local);
          foreach (var field in FieldsOf(lambda))
            calls.Field(field)?.Pin();
          foreach (var global in GlobalsOf(lambda))
            calls.Table(global)?.Pin();
          return;
        // The place itself: it is written as well.
        case IrStep { Target: var place }:
          this.Place(place);
          return;
        case IrRef or IrIntrinsic { Op: >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast }:
          foreach (var operand in IrTree.Operands(expression))
            this.Place(operand);
          return;
      }

      foreach (var operand in IrTree.Operands(expression))
        this.Visit(operand);
    }

    /// <summary>The fields a closure reads and writes, those inside of it too.</summary>
    private static IEnumerable<IrField> FieldsOf(IrLambda lambda)
      => IrTree.Nodes(lambda.Body).OfType<IrFieldLoad>().Select(load => load.Field).Concat(StatementsOf(lambda).OfType<IrFieldStore>().Select(store => store.Field));

    /// <summary>The variables of the module a closure reads and writes, those inside of it too.</summary>
    private static IEnumerable<IrGlobal> GlobalsOf(IrLambda lambda)
      => IrTree.Nodes(lambda.Body).OfType<IrGlobalRef>().Select(reference => reference.Global).Concat(StatementsOf(lambda).OfType<IrGlobalAssign>().Select(assignment => assignment.Global));

    private static IEnumerable<IrStmt> StatementsOf(IrLambda lambda)
      => IrTree.Nodes(lambda.Body).Select(node => node switch { IrLambda inner => inner.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>().Prepend(lambda.Body).SelectMany(IrBodies.Statements);

    private static bool IsWhole(IrExpr side) => side is IrConvert { Operand.Type.IsInteger: true } || (side is IrConst constant && Holding(BitConverter.Int64BitsToDouble(constant.Value)) != Held.Any);

    /// <summary>An operation on an array or a list, which writes the number among the other operands to it.</summary>
    private void Filled(IReadOnlyList<IrExpr> operands) {
      var number = this.List(operands[0]);
      foreach (var operand in operands.Skip(1))
        this.Into(IsFollowed(operand.Type) ? number : null, operand);
    }

    private void Place(IrExpr place) {
      switch (place) {
        case IrLocalRef reference:
          this.Pin(reference.Local);
          break;
        case IrFieldLoad load:
          calls.Field(load.Field)?.Pin();
          this.Visit(load.Target);
          break;
        case IrArrayLoad load:
          this.Visit(load.Array);
          this.Visit(load.Index);
          break;
        default:
          this.Visit(place);
          break;
      }
    }

    /// <summary>Walks a call; gives the body it goes to, or <see langword="null"/> where the object chooses the method or the library has it.</summary>
    private Body? Called(IrExpr expression) {
      var body = this.Callee(expression);
      if (body is not null)
        this.Sites.Add((body, this._depth));

      var operands = IrTree.Operands(expression);
      foreach (var (index, operand) in operands.Index())
        this.Into(body?.Taken(body.Function.Parameters[index]), operand);
      return body;
    }

    /// <summary>The number the callers write to a parameter; <see langword="null"/> where its type stays.</summary>
    private Number? Taken(IrLocal parameter) => this._entered.ContainsKey(parameter) ? null : this._locals.GetValueOrDefault(parameter);

    private Body? Callee(IrExpr expression) => expression switch {
      IrCall call => calls.Called(this, call.Function),
      IrMethodCall { Kind: IrMethodCallKind.Direct } call => calls.Called(this, call.Method.Function),
      _ => null
    };

    // ---- The integers ---------------------------------------------------------------------------

    /// <summary>The function with integers for the numbers that are; the function itself where it has none and calls nothing that takes any.</summary>
    public IrFunction Lowered() {
      foreach (var (local, number) in this._locals)
        if (number.Root.Type is { } type)
          this._retyped.TryAdd(local, this.Named(local.Name, Of(local.Type, type)));

      var body = this.Lowered(function.Body);
      if (ReferenceEquals(body, function.Body) && !this.IsChanged && !this._entered.Keys.Any(this._retyped.ContainsKey))
        return function;

      var entered = this._entered.Keys.Where(this._retyped.ContainsKey).ToList();
      if (entered.Count > 0)
        body = body with { Statements = [.. entered.Select(parameter => new IrDeclare(this._retyped[parameter], Typed(new IrLocalRef(parameter), this._retyped[parameter].Type))), .. body.Statements] };

      return function with {
        ReturnType = this._result.Root.Type is { } result ? Of(function.ReturnType, result) : function.ReturnType,
        Parameters = [.. function.Parameters.Select(parameter => this._entered.ContainsKey(parameter) ? parameter : this.Now(parameter))],
        Locals = [.. function.Locals.Select(this.Now), .. entered.Select(parameter => this._retyped[parameter])],
        Body = body
      };
    }

    private IrLocal Now(IrLocal local) => this._retyped.GetValueOrDefault(local, local);

    /// <summary>A variable of a type under a name the function has no variable of that type for.</summary>
    private IrLocal Named(string name, IrType type) {
      var taken = function.Parameters.Concat(function.Locals).Concat(this._retyped.Values).ToHashSet();
      var local = new IrLocal(name, type);
      for (var number = 2; taken.Contains(local); ++number)
        local = new IrLocal($"{name}${number}", type);
      return local;
    }

    private IrBlock Lowered(IrBlock block) {
      IReadOnlyList<IrStmt> statements = [.. block.Statements.Select(this.Lowered)];
      return statements.Zip(block.Statements).All(pair => ReferenceEquals(pair.First, pair.Second)) ? block : block with { Statements = statements };
    }

    private IrStmt Lowered(IrStmt statement) {
      if (statement is IrBlock inner)
        return this.Lowered(inner);

      var before = IrTree.Expressions(statement);
      IReadOnlyList<IrExpr> expressions = [.. before.Select(this.Lowered)];
      IReadOnlyList<IrBlock> blocks = [.. IrTree.Blocks(statement).Select(this.Lowered)];
      switch (statement) {
        case IrDeclare declaration when this._retyped.TryGetValue(declaration.Local, out var local):
          return declaration with { Local = local, Initializer = expressions.Count == 0 ? null : Typed(expressions[0], local.Type) };
        case IrAssign assignment when this._retyped.TryGetValue(assignment.Local, out var local):
          return assignment with { Local = local, Value = Typed(expressions[0], local.Type) };
        case IrFieldStore store when calls.Now(store.Field) is var field && !ReferenceEquals(field, store.Field):
          return store with { Target = expressions[0], Field = field, Value = Typed(expressions[1], field.Type) };
        case IrGlobalAssign assignment when calls.Now(assignment.Global) is var global && !ReferenceEquals(global, assignment.Global):
          return assignment with { Global = global, Value = expressions[0] };
        case IrStore store when expressions[0].Type != store.Array.Type:
          return store with { Array = expressions[0], Index = expressions[1], Value = Typed(expressions[2], expressions[0].Type.Element!) };
        case IrReturn { Value: { } } when this._result.Root.Type is { } type:
          return new IrReturn(Typed(expressions[0], Of(function.ReturnType, type))) { Origins = statement.Origins };
      }

      var isSame = expressions.Zip(before).All(pair => ReferenceEquals(pair.First, pair.Second)) && blocks.Zip(IrTree.Blocks(statement)).All(pair => ReferenceEquals(pair.First, pair.Second));
      var written = isSame ? statement : IrTree.With(statement, expressions, blocks);
      return written is IrFor loop && loop.PerIteration.Any(this._retyped.ContainsKey) ? loop with { PerIteration = [.. loop.PerIteration.Select(this.Now)] } : written;
    }

    private IrExpr Lowered(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference when this._retyped.TryGetValue(reference.Local, out var local):
          return Read(new IrLocalRef(local) { Origins = reference.Origins });
        case IrBind bind when this._retyped.TryGetValue(bind.Local, out var bound):
          return Read(new IrBind(bound, Typed(this.Lowered(bind.Value), bound.Type)) { Origins = bind.Origins });
        case IrBlockValue value:
          var (body, last) = (this.Lowered(value.Body), this.Lowered(value.Value));
          return ReferenceEquals(body, value.Body) && ReferenceEquals(last, value.Value) ? value : new IrBlockValue(body, last) { Origins = value.Origins };
        case IrFieldLoad load when calls.Now(load.Field) is var field && !ReferenceEquals(field, load.Field):
          return Read(new IrFieldLoad(this.Lowered(load.Target), field) { Origins = load.Origins });
        case IrGlobalRef reference when calls.Now(reference.Global) is var global && !ReferenceEquals(global, reference.Global):
          return new IrGlobalRef(global) { Origins = reference.Origins };
        case IrLambda:
          return expression;
      }

      var before = IrTree.Operands(expression);
      IReadOnlyList<IrExpr> operands = [.. before.Select(this.Lowered)];
      if (expression is IrCall { Arguments.Count: 1 } test && calls.Tests.Contains(test.Function) && operands[0] is IrConvert { Operand: { Type: { IsInteger: true, Bits: <= 32 } } })
        return operands[0];

      if (expression is IrCall or IrMethodCall && this.Callee(expression) is { IsChanged: true } callee) {
        operands = [.. operands.Zip(callee.Function.Parameters, (operand, parameter) => callee.Type(parameter) is { } type ? Typed(operand, Of(parameter.Type, type)) : operand)];
        var given = callee._result.Root.Type is { } result ? Of(expression.Type, result) : expression.Type;
        var called = IrTree.With(expression is IrCall call ? call with { Function = callee.Name, Type = given } : expression with { Type = given }, operands);
        return expression.Type == IrType.F64 ? Read(called) : called;
      }

      if (this._made.TryGetValue(expression, out var made) && this.Copied(expression, operands.Count > 0 ? operands[0] : null, made.Root.Type) is { } copy)
        return copy;

      if (made?.Root.Type is { } element) {
        var type = Of(expression.Type, element);
        return IrTree.With(expression with { Type = type }, [.. operands.Select(operand => operand.Type == IrType.F64 ? Typed(operand, element) : operand)]);
      }

      if (operands.Zip(before).All(pair => ReferenceEquals(pair.First, pair.Second)))
        return expression;

      // An array or a list of integers by now: what is written to it is one, and what is read of it.
      if (operands[0].Type != before[0].Type && operands[0].Type.Element is { } held)
        switch (expression) {
          case IrArrayLoad:
            return Read(IrTree.With(expression, operands));
          case IrCollection { Op: IrCollectionOp.ListGet }:
            return Read(IrTree.With(expression with { Type = held }, operands));
          case IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } view:
            return IrTree.With(view with { Type = view.Type.Kind == IrTypeKind.Span ? IrType.Span(held) : IrType.ReadOnlySpan(held) }, operands);
          case IrCollection or IrIntrinsic:
            return IrTree.With(expression, [.. operands.Select(operand => operand.Type == IrType.F64 ? Typed(operand, held) : operand)]);
        }

      return expression switch {
        IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when Common(operands[0], operands[1]) is { } common => new IrBinary(comparison.Op, Typed(operands[0], common), Typed(operands[1], common)) { Origins = comparison.Origins },
        IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 } when operands[0] is IrConvert { Operand: { Type.IsInteger: true, Type.Bits: <= 32 } } => Typed(operands[0], expression.Type),
        // No float is left in between.
        IrConvert { Type.IsBigInt: true } when operands[0] is IrConvert { Operand: { Type.IsInteger: true } integer } => new IrConvert(expression.Type, integer) { Origins = expression.Origins },
        _ => IrTree.With(expression, operands)
      };
    }

    /// <summary>A copy of an array whose elements change their type on the way; <see langword="null"/> where they do not.</summary>
    /// <param name="copy">The expression as it was.</param>
    /// <param name="operand">What it copies, as it is now.</param>
    /// <param name="type">The integers it holds from now on; <see langword="null"/> for the numbers of before.</param>
    private IrExpr? Copied(IrExpr copy, IrExpr? operand, IrType? type) {
      if (copy is IrCall)
        return type is null ? null : operand!.Type.Element != type ? calls.Copies.Of(operand, type) : operand is not IrNull && IsNew(operand) ? operand
          // Nothing to convert is left: a copy of the words as they are.
          : new IrIntrinsic(IrIntrinsicOp.ViewToArray, operand.Type, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(type), [operand])]) { Origins = copy.Origins };
      if (Source(copy) is not { } copied || !IsFlat(copied.Type))
        return null;

      var source = operand is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var viewed] } ? viewed : operand!;
      if (source.Type.Element == (type ?? IrType.F64))
        return null;

      var converted = calls.Copies.Of(source, type ?? IrType.F64);
      return copy.Type.IsList ? new IrCollection(IrCollectionOp.ListFromArray, IrType.List(converted.Type.Element!), [converted]) { Origins = copy.Origins } : converted with { Origins = copy.Origins };
    }

    /// <summary>An integer as the number it was; anything else as it is.</summary>
    private static IrExpr Read(IrExpr value) => value.Type.IsInteger ? new IrConvert(IrType.F64, value) { Origins = value.Origins } : value;

    /// <summary>A number as the word <c>ToInt32</c> or <c>ToUint32</c> makes of it; an array as it is.</summary>
    private IrExpr Typed(IrExpr value, IrType type) => value switch {
      _ when !type.IsInteger => value,
      IrConvert { Operand: { Type.IsInteger: true, Type.Bits: <= 32 } integer } => integer.Type == type ? integer : new IrConvert(type, integer) { Origins = value.Origins },
      IrConvert { Operand: IrConvert { Operand.Type.IsInteger: true } wide } when Inner(wide) is { Type.Bits: <= 32 } integer => integer.Type == type ? integer : new IrConvert(type, integer) { Origins = value.Origins },
      // One of 64 bits a double holds exactly.
      IrConvert { Operand: { Type.IsInteger: true } exact } when calls.Whole.Of(value) is not null => new IrConvert(type, exact) { Origins = value.Origins },
      IrConst constant => new IrConst(type, Word(BitConverter.Int64BitsToDouble(constant.Value), type)) { Origins = value.Origins },
      IrConditional choice => new IrConditional(choice.Condition, Typed(choice.WhenTrue, type), Typed(choice.WhenFalse, type)) { Origins = value.Origins },
      _ => new IrIntrinsic(type.IsSigned ? IrIntrinsicOp.ToInt32 : IrIntrinsicOp.ToUint32, type, [value]) { Origins = value.Origins }
    };

    /// <summary>The type two numbers can be compared in, one of them an integer of 32 bits and the other one of the same type or a constant of it; <see langword="null"/> for others.</summary>
    private static IrType? Common(IrExpr left, IrExpr right) {
      // A comparison of integers has its type already: `uint32(len(a)) > uint32(i)` is not one of `int32`.
      if (left.Type != IrType.F64)
        return null;

      return Of(left) is { } first && Of(right) is { } second && first == second ? first : Of(left) is { } type && Fits(right, type) ? type : Of(right) is { } other && Fits(left, other) ? other : null;

      static IrType? Of(IrExpr side) => side is IrConvert { Operand: { Type: { IsInteger: true, Bits: 32 } type } } ? type : null;
      static bool Fits(IrExpr side, IrType type) => side is IrConst constant && Holding(BitConverter.Int64BitsToDouble(constant.Value)) is var held && (held == Held.None || held == (type.IsSigned ? Held.Negative : Held.Large));
    }

    private static long Word(double value, IrType type) {
      var word = double.IsFinite(value) ? (uint)(long)(Math.Truncate(value) % 4294967296.0) : 0;
      return type.IsSigned ? (int)word : word;
    }

  }

}
