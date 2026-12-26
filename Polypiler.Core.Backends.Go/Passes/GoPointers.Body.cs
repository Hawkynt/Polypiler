using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

internal sealed partial class GoPointers {

  private IrModule Rewritten() {
    foreach (var scope in this._scopes)
      this.Name(scope);

    return this._module with { Functions = [.. this._scopes.Select(scope => new Body(this, scope).Written())] };
  }

  /// <summary>Gives the pointers of a function the variables they become, and the variables that live in an array theirs.</summary>
  private void Name(Scope scope) {
    var function = scope.Function;
    var names = function.Parameters.Concat(function.Locals).Concat(scope.Nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals)))
      .Where(local => !local.Type.IsPointer).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    string Free(string name) {
      var free = name;
      for (var number = 2; !names.Add(free); ++number)
        free = name + number;

      return free;
    }

    foreach (var owner in scope.Cells.Keys.ToList())
      scope.Cells[owner] = new(Free(owner.Name + "Cell"), IrType.Array(owner.Type.Representation));

    foreach (var pointer in scope.Pointers.Values) {
      var slice = pointer.Carries || pointer.Made is { } made && (HasSlice(scope, made) || this.IsNulled(made))
        ? pointer.Slice = new(Free(pointer.Local.Name), pointer is { Carries: false, Made: { Op: IrIntrinsicOp.Pin, Arguments: [var pinned, ..] } } ? pinned.Type : Held(pointer))
        : null;
      // A pointer to an element, never moved from it: the index itself, where nothing changes that.
      if (pointer.Made is { Arguments: [_, (IrConst or IrLocalRef { Local.IsReference: false }) and var at] } && !scope.Written.Contains(pointer.Local) && !IsChanged(scope, at))
        pointer.Fixed = Word(at);
      else if (pointer.Moves)
        pointer.Position = new(Free(slice is null ? pointer.Local.Name : pointer.Local.Name + "At"), IrType.I32);
    }
  }

  private static IrExpr Word(IrExpr value) => value.Type.Representation == IrType.I32 ? value : value is IrConst constant ? new IrConst(IrType.I32, unchecked((int)constant.Value)) : new IrConvert(IrType.I32, value);

  /// <summary>Whether an index is a variable something writes, itself or through its address.</summary>
  private static bool IsChanged(Scope scope, IrExpr index)
    => index is IrLocalRef { Local: var local } && (local.Type != IrType.I32 || scope.Written.Contains(local) || scope.Nodes.Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [IrLocalRef { Local: var owner }] } && owner == local));

  /// <summary>Whether what a pointer is declared with needs a variable: memory it allocates, and a source that is no variable or one written while the pointer stands in it.</summary>
  private static bool HasSlice(Scope scope, IrIntrinsic made)
    => made is not { Op: IrIntrinsicOp.Pin, Arguments: [IrLocalRef { Local: { IsReference: false } source }, ..] } || scope.Written.Contains(source);

  /// <summary>
  /// Whether a pin gives the array that is absent for one without elements: where the module asks for one of the two
  /// classes, an element of the null pointer has to be told from an index outside, as the backend does for an array that may be <c>null</c>.
  /// </summary>
  private bool IsNulled(IrIntrinsic made) => this._tells && made is { Op: IrIntrinsicOp.Pin, Arguments: [IrLocalRef { Type.IsArray: true }] };

  /// <summary>The type of the variable that holds the region of a pointer.</summary>
  private static IrType Held(Pointer pointer) => TypeOf(pointer.Form, pointer.Element!);

  private static IrType TypeOf(Form form, IrType element) => form switch {
    Form.Array => IrType.Array(element),
    Form.Span => IrType.Span(element),
    _ => IrType.ReadOnlySpan(element)
  };

  /// <summary>Writes one function again.</summary>
  private sealed class Body(GoPointers module, Scope scope) {

    private static readonly IrConst _start = new(IrType.I32, 0);

    public IrFunction Written() {
      var function = scope.Function;
      if (scope.Pointers.Count == 0 && !scope.Nodes.Exists(node => node.Type.IsPointer))
        return function;

      var parameters = function.Parameters.SelectMany(parameter => scope.Pointers.TryGetValue(parameter, out var pointer) ? Variables(pointer) : [parameter]).ToList();
      var locals = function.Locals.SelectMany(local => scope.Pointers.TryGetValue(local, out var pointer) ? Variables(pointer) : [scope.Cells.GetValueOrDefault(local, local)]).ToList();
      // A parameter whose address is taken goes into its array first.
      var copied = function.Parameters.Where(scope.Cells.ContainsKey).ToList();
      locals.AddRange(copied.Select(parameter => scope.Cells[parameter]));
      var body = this.Block(function.Body);
      if (copied.Count > 0)
        body = body with { Statements = [.. copied.Select(parameter => IrOrigins.MarkSynthetic(new IrDeclare(scope.Cells[parameter], Cell(new IrLocalRef(parameter))), "GoPointers")), .. body.Statements] };

      return function with { Parameters = parameters, Locals = locals, Body = body, Defaults = function.Parameters.Any(parameter => parameter.Type.IsPointer) ? [] : function.Defaults };
    }

    private static IEnumerable<IrLocal> Variables(Pointer pointer) => new[] { pointer.Slice, pointer.Position }.OfType<IrLocal>();

    /// <summary>An array of the one element a variable is.</summary>
    private static IrIntrinsic Cell(IrExpr value) => new(IrIntrinsicOp.ArrayOf, IrType.Array(value.Type.Representation), [value]);

    private IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.SelectMany(this.Placed)] };

    private IEnumerable<IrStmt> Placed(IrStmt statement) {
      // The block of a pin holds nothing any more: what it declares goes into the one around it, unless another has its name.
      if (statement is IrBlock inner && inner.Statements.OfType<IrDeclare>().Any(declare => declare.Local.Type.IsPointer)
          && inner.Statements.OfType<IrDeclare>().All(declare => scope.Declarations[declare.Local] == 1 && !scope.Function.Parameters.Contains(declare.Local)))
        return inner.Statements.SelectMany(this.Placed);

      return this.Statement(statement).Select(written => written.Origins.Count > 0 ? written : written with { Origins = statement.Origins });
    }

    private IEnumerable<IrStmt> Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock inner:
          return [this.Block(inner)];
        case IrDeclare declare when scope.Pointers.TryGetValue(declare.Local, out var pointer):
          return this.Declared(pointer, declare.Initializer);
        case IrDeclare declare when scope.Cells.TryGetValue(declare.Local, out var cell):
          return [new IrDeclare(cell, declare.Initializer is { } initial ? Cell(this.Expression(initial)) : new IrNewArray(cell.Type, new IrConst(IrType.I32, 1)))];
        case IrAssign assign when scope.Pointers.TryGetValue(assign.Local, out var pointer):
          return this.Assigned(pointer, assign.Value);
        case IrAssign assign when scope.Cells.TryGetValue(assign.Local, out var cell):
          return [new IrStore(new IrLocalRef(cell), _start, this.Expression(assign.Value))];
        case IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.PointerStore, Arguments: [var pointer, var value] } }:
          return [this.Stored(pointer, this.Expression(value))];
        default:
          return [IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)])];
      }
    }

    /// <summary>The declaration of a pointer: of the variables it becomes, none for one that stands at the start of another variable.</summary>
    private IEnumerable<IrStmt> Declared(Pointer pointer, IrExpr? initial) {
      if (pointer.Made is not { } made || !ReferenceEquals(made, initial)) {
        if (pointer.Carries)
          yield return new IrDeclare(pointer.Slice!, initial is null ? null : this.Slice(initial, pointer.Form, pointer.Element!));

        if (pointer.Position is { } position)
          yield return new IrDeclare(position, initial is null ? null : this.Placed(initial));

        yield break;
      }

      var source = this.Expression(made.Arguments[0]);
      if (pointer.Slice is { } slice)
        yield return new IrDeclare(slice, made.Op == IrIntrinsicOp.StackAlloc ? new IrNewArray(slice.Type, source)
          : module.IsNulled(made) && slice.Type.IsArray ? new IrConditional(IsNull(source), new IrNull(slice.Type), source with { })
          : As(source, slice.Type));

      if (pointer.Position is { } at)
        yield return new IrDeclare(at, made.Arguments is [_, var index] ? Word(this.Expression(index)) : _start);

      // The element has to be there, whether or not anything reads it.
      if (made.Arguments.Count == 2)
        yield return new IrExprStmt(new IrArrayLoad(this.Region(new(Origin.Declared, pointer.Local)), this.Position(new IrLocalRef(pointer.Local))));
    }

    private static IrExpr As(IrExpr region, IrType type) => region.Type == type ? region : new IrIntrinsic(IrIntrinsicOp.ViewOf, type, [region]);

    private IEnumerable<IrStmt> Assigned(Pointer pointer, IrExpr value) {
      // The position first: it may be read through the region the variable still holds.
      if (pointer.Position is { } position)
        yield return new IrAssign(position, this.Placed(value));

      if (pointer.Carries && !(Root(value) is IrLocalRef { Local: var same } && same == pointer.Local))
        yield return new IrAssign(pointer.Slice!, this.Slice(value, pointer.Form, pointer.Element!));
    }

    /// <summary>The slice a region is.</summary>
    private IrExpr Region(Region region) => region.Origin switch {
      Origin.Address => new IrLocalRef(scope.Cells[region.Owner!]),
      _ => scope.Pointers[region.Owner!] is { Slice: { } slice } ? new IrLocalRef(slice) : scope.Pointers[region.Owner!].Made!.Arguments[0] with { }
    };

    /// <summary>The slice a pointer is read in; <see langword="null"/> for the null pointer.</summary>
    private IrExpr? Slice(IrExpr pointer) => Root(pointer) switch {
      IrLocalRef { Local: var local } => scope.Pointers[local] is { Carries: true, Slice: { } own } ? new IrLocalRef(own) : this.Region(scope.Pointers[local].Regions.Single()),
      IrIntrinsic { Arguments: [IrLocalRef { Local: var owner }] } => this.Region(new(Origin.Address, owner)),
      _ => null
    };

    /// <summary>The slice of a pointer as a variable or a parameter holds it.</summary>
    private IrExpr Slice(IrExpr pointer, Form form, IrType element) {
      var type = TypeOf(form, element);
      if (this.Slice(pointer) is { } slice)
        return As(slice, type);

      return form == Form.Array ? new IrNull(type) : As(new IrNewArray(IrType.Array(element), _start), type);
    }

    /// <summary>The position of a pointer in its region, in elements of it.</summary>
    private IrExpr Position(IrExpr pointer) {
      switch (pointer) {
        case IrLocalRef { Local: var local }:
          return scope.Pointers[local] is { Position: { } position } ? new IrLocalRef(position) : scope.Pointers[local].Fixed is { } known ? known with { } : _start;
        case IrIntrinsic { Op: IrIntrinsicOp.PointerCast, Arguments: [var inner] }:
          return this.Position(inner);
        case IrIntrinsic { Op: IrIntrinsicOp.PointerAdd, Arguments: [var inner, var offset] }: {
          var (from, step, scale) = (this.Position(inner), this.Expression(offset), Scale(scope, inner));
          return scale == 1 && from is IrConst { Value: 0 } ? step : Sum(from, Scaled(Word(step), scale));
        }
        default:
          return _start;
      }
    }

    private static IrExpr Scaled(IrExpr step, int scale) => step switch {
      _ when scale == 1 => step,
      IrConst constant => new IrConst(IrType.I32, unchecked((int)constant.Value * scale)),
      _ => new IrBinary(IrBinaryOp.Multiply, step, new IrConst(IrType.I32, scale))
    };

    /// <summary>A position moved by a step, both an <c>i32</c>: <c>p - 1</c> for one backwards.</summary>
    private static IrExpr Sum(IrExpr from, IrExpr step) => (from, step) switch {
      (IrConst { Value: 0 }, _) => step,
      (_, IrConst { Value: 0 }) => from,
      (IrConst first, IrConst second) => new IrConst(IrType.I32, unchecked((int)first.Value + (int)second.Value)),
      (_, IrUnary { Op: IrUnaryOp.Negate, Operand: var back }) => new IrBinary(IrBinaryOp.Subtract, from, back),
      (_, IrConst { Value: < 0 and > int.MinValue } back) => new IrBinary(IrBinaryOp.Subtract, from, new IrConst(IrType.I32, -back.Value)),
      _ => new IrBinary(IrBinaryOp.Add, from, step)
    };

    /// <summary>How many elements of its region one element of a pointer spans.</summary>
    private static int Scale(Scope scope, IrExpr pointer) => ElementOf(scope, pointer) is { } element ? pointer.Type.Element!.Size / element.Size : 1;

    /// <summary>A position a variable takes, an <c>i32</c>.</summary>
    private IrExpr Placed(IrExpr pointer) => Word(this.Position(pointer));

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef { Local: var local } when scope.Cells.TryGetValue(local, out var cell):
          return new IrArrayLoad(new IrLocalRef(cell), _start) { Origins = expression.Origins };
        case IrIntrinsic { Op: IrIntrinsicOp.PointerLoad, Arguments: [var pointer] }:
          return IrOrigins.Replace(this.Loaded(pointer, expression.Type), expression);
        case IrIntrinsic { Op: IrIntrinsicOp.PointerDifference, Arguments: [var left, var right] }:
          return IrOrigins.Replace(this.Difference(left, right), expression);
        case IrIntrinsic comparison when IrPointers.IsComparison(comparison.Op):
          return IrOrigins.Replace(this.Comparison(comparison), expression);
        case IrBlockValue block:
          return block with { Body = this.Block(block.Body), Value = this.Expression(block.Value) };
        case IrCall call:
          return call with { Arguments = this.Arguments(call) };
        case IrMethodCall call:
          return call with { Target = call.Target is { } target ? this.Expression(target) : null, Arguments = this.Arguments(call) };
        case IrNew creation:
          return creation with { Arguments = this.Arguments(creation) };
        default:
          return IrTree.With(expression, [.. IrTree.Operands(expression).Select(this.Expression)]);
      }
    }

    /// <summary>The arguments of a call: of a pointer its slice, and its position where the parameter has one.</summary>
    private List<IrExpr> Arguments(IrExpr call) {
      var passed = new Dictionary<IrExpr, Pointer>(ReferenceEqualityComparer.Instance);
      foreach (var (argument, parameter) in module.Passed(call))
        passed[argument] = parameter;

      var arguments = new List<IrExpr>();
      foreach (var argument in Called(call)!.Value.Arguments) {
        if (!passed.TryGetValue(argument, out var parameter)) {
          arguments.Add(this.Expression(argument));
          continue;
        }

        arguments.Add(this.Slice(argument, parameter.Form, parameter.Element!));
        if (parameter.Moves)
          arguments.Add(this.Placed(argument));
      }

      return arguments;
    }

    /// <summary>What a pointer reads: the variable whose address it is, an element, or the bytes of a wider number, the lowest first.</summary>
    private IrExpr Loaded(IrExpr pointer, IrType type) {
      if (Variable(pointer) is { } variable)
        return Reinterpreted(new IrLocalRef(variable), type);

      var (slice, position) = (this.Slice(pointer) ?? new IrNull(IrType.Array(type.Representation)), this.Position(pointer));
      return slice.Type.Element!.Size == type.Size
        ? Reinterpreted(new IrArrayLoad(slice, position), type)
        : new IrIntrinsic(IrIntrinsicOp.LoadLittle, type, [slice, position]);
    }

    private IrStmt Stored(IrExpr pointer, IrExpr value) {
      if (Variable(pointer) is { } variable)
        return new IrAssign(variable, Reinterpreted(value, variable.Type));

      var (slice, position) = (this.Slice(pointer) ?? new IrNull(IrType.Array(value.Type.Representation)), this.Position(pointer));
      var element = slice.Type.Element!;
      return element.Size == value.Type.Size
        ? new IrStore(slice, position, Reinterpreted(value, element))
        : new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [slice, position, value]));
    }

    /// <summary>The variable a pointer is the address of, where that is still a variable.</summary>
    private IrLocal? Variable(IrExpr pointer) => AddressOf(scope, pointer) is { } owner && !scope.Cells.ContainsKey(owner) ? owner : null;

    /// <summary>The bits of a number as another of its width.</summary>
    private static IrExpr Reinterpreted(IrExpr value, IrType type) {
      if (value.Type == type)
        return value;

      var signed = type.Size == 4 ? IrType.I32 : IrType.I64;
      if (value.Type.IsFloat)
        return new IrIntrinsic(IrIntrinsicOp.FloatBits, signed, [value]) is var bits && type == signed ? bits : new IrConvert(type, bits);

      return type.IsFloat
        ? new IrIntrinsic(IrIntrinsicOp.BitsFloat, type, [value.Type == signed ? value : new IrConvert(signed, value)])
        : new IrConvert(type, value);
    }

    private IrExpr Difference(IrExpr left, IrExpr right) {
      IrExpr distance = new IrConvert(IrType.I64, this.Placed(left));
      if (this.Placed(right) is not IrConst { Value: 0 } and var start)
        distance = new IrBinary(IrBinaryOp.Subtract, distance, new IrConvert(IrType.I64, start));

      if (Scale(scope, left) is > 1 and var scale)
        distance = new IrBinary(IrBinaryOp.Divide, distance, new IrConst(IrType.I64, scale));

      return this.Together(left, right) is { } together ? Choice(together, distance, Apart(IrType.I64)) : distance;
    }

    private IrExpr Comparison(IrIntrinsic comparison) {
      var (left, right) = (comparison.Arguments[0], comparison.Arguments[1]);
      var positions = new IrBinary(comparison.Op switch {
        IrIntrinsicOp.PointerEqual => IrBinaryOp.Equal,
        IrIntrinsicOp.PointerNotEqual => IrBinaryOp.NotEqual,
        IrIntrinsicOp.PointerLess => IrBinaryOp.Less,
        IrIntrinsicOp.PointerLessOrEqual => IrBinaryOp.LessOrEqual,
        IrIntrinsicOp.PointerGreater => IrBinaryOp.Greater,
        _ => IrBinaryOp.GreaterOrEqual
      }, this.Placed(left), this.Placed(right));
      if (this.Together(left, right) is not { } together)
        return positions;

      if (IrPointers.Orders(comparison.Op))
        return Choice(together, positions, Apart(IrType.Bool));

      // The positions first: they are the shorter question, and what they evaluate is evaluated either way.
      return (comparison.Op, together, positions) switch {
        (IrIntrinsicOp.PointerEqual, _, { Left: IrConst { Value: 0 }, Right: IrConst { Value: 0 } }) => together,
        (IrIntrinsicOp.PointerEqual, _, _) => new IrBinary(IrBinaryOp.LogicalAnd, positions, together),
        (_, _, { Left: IrConst { Value: 0 }, Right: IrConst { Value: 0 } }) => Not(together),
        _ => new IrBinary(IrBinaryOp.LogicalOr, positions, Not(together))
      };
    }

    private static IrExpr Not(IrExpr condition) => condition is IrConst known ? Truth(known.Value == 0) : new IrUnary(IrUnaryOp.LogicalNot, condition);

    private static IrConst Truth(bool value) => new(IrType.Bool, value ? 1 : 0);

    /// <summary>What an ordering or a difference of pointers into two regions is: their addresses have no order any target gives.</summary>
    private static IrThrowExpression Apart(IrType type)
      => new(type, new IrNew(IrType.Object(IrExceptionClass.Of(IrTrap.InvalidOperation)), IrExceptionClass.Constructor(IrExceptionClass.Of(IrTrap.InvalidOperation), 1), [new IrStrConst("invalid operation")]));

    /// <summary>A choice by a condition that may be known.</summary>
    private static IrExpr Choice(IrExpr condition, IrExpr whenTrue, IrExpr whenFalse) => condition switch {
      IrConst { Value: 0 } => whenFalse,
      IrConst => whenTrue,
      _ => new IrConditional(condition, whenTrue, whenFalse)
    };

    /// <summary>Whether two pointers point into one region, asked of their slices; <see langword="null"/> where they are known to.</summary>
    private IrExpr? Together(IrExpr left, IrExpr right) {
      if (IsOneRegion(scope, left, right) || Root(left) is IrNull && Root(right) is IrNull)
        return null;

      if (Root(left) is IrNull || Root(right) is IrNull)
        return this.IsNullPointer(Root(left) is IrNull ? right : left);

      if (IsFresh(scope, left) || IsFresh(scope, right))
        return Truth(false);

      // Two pointers that are null are in one region as well, whatever arrays without elements they come from.
      IrExpr isOne = new IrReferenceEquals(this.Slice(left)!, this.Slice(right)!);
      return MayBeNull(scope, left) && MayBeNull(scope, right)
        ? new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.LogicalAnd, this.IsNullPointer(left), this.IsNullPointer(right)), isOne)
        : isOne;
    }

    /// <summary>Whether a pointer is based on the null pointer: one a pin of no elements gave, or that was given none.</summary>
    private IrExpr IsNullPointer(IrExpr pointer) => MayBeNull(scope, pointer) ? IsNull(this.Slice(pointer)!) : Truth(false);

    /// <summary>Whether a region is absent or has no elements; each read a node of its own, as what is proven of one is not of another.</summary>
    private static IrExpr IsNull(IrExpr region) {
      IrExpr length = region.Type.IsArray ? new IrArrayLength(region with { }) : new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [region]);
      var isEmpty = new IrBinary(IrBinaryOp.Equal, length, _start);
      return region.Type.IsArray ? new IrBinary(IrBinaryOp.LogicalOr, new IrIsNull(region), isEmpty) : isEmpty;
    }

  }

}
