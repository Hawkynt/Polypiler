using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The bounded pointers of a module (#3696, <c>docs/reference/pointers.md</c>) written as the arrays and views they point
/// into and a position in them, counted in elements: Go has no pointer that is moved. This part finds the regions each
/// pointer may point into, over the whole module, since a parameter points where its callers say; the other part writes
/// the functions again. What is left is arrays, views and integers, which every later pass knows.
/// </summary>
internal sealed partial class GoPointers {

  /// <summary>Where a region comes from.</summary>
  private enum Origin {

    /// <summary>None: the null pointer.</summary>
    Null,

    /// <summary>The array or view the declaration of a pointer pins, or the memory it allocates.</summary>
    Declared,

    /// <summary>A variable whose address is taken.</summary>
    Address,

    /// <summary>What the callers pass for a parameter.</summary>
    Parameter

  }

  /// <summary>How the elements of a region are held, each form also taking what those in front of it hold.</summary>
  private enum Form { Array, Span, ReadOnlySpan }

  /// <summary>A region, by the variable it belongs to; without one for the null pointer.</summary>
  private readonly record struct Region(Origin Origin, IrLocal? Owner);

  /// <summary>What is known of a variable that holds a pointer.</summary>
  private sealed class Pointer(IrLocal local, bool isParameter) {

    public IrLocal Local { get; } = local;

    public bool IsParameter { get; } = isParameter;

    /// <summary>The regions it may point into.</summary>
    public HashSet<Region> Regions { get; } = [];

    /// <summary>The type of the elements of its regions; <see langword="null"/> while none is known.</summary>
    public IrType? Element { get; set; }

    public Form Form { get; set; }

    /// <summary>Whether it ever stands anywhere but at the start of its region, so that it needs a position.</summary>
    public bool Moves { get; set; }

    /// <summary>The value its declaration pins or allocates; <see langword="null"/> for any other.</summary>
    public IrIntrinsic? Made { get; set; }

    /// <summary>Whether it carries its region with it rather than standing in one that is known.</summary>
    public bool Carries { get; set; }

    /// <summary>The variable of its region, where it has one, and of its position.</summary>
    public IrLocal? Slice { get; set; }

    public IrLocal? Position { get; set; }

    /// <summary>The position of one that never leaves its element: a number, or a variable nothing writes.</summary>
    public IrExpr? Fixed { get; set; }

  }

  /// <summary>A function and its pointers.</summary>
  private sealed class Scope(IrFunction function) {

    public IrFunction Function { get; } = function;

    public Dictionary<IrLocal, Pointer> Pointers { get; } = [];

    /// <summary>The blocks each variable is declared in, from the outermost one to its own; none for a parameter.</summary>
    public Dictionary<IrLocal, IReadOnlyList<IrBlock>> Blocks { get; } = [];

    /// <summary>How often each variable is declared.</summary>
    public Dictionary<IrLocal, int> Declarations { get; } = [];

    /// <summary>The variables something other than their declaration writes.</summary>
    public HashSet<IrLocal> Written { get; } = [];

    /// <summary>The variables that live in an array of one element, since their address goes where Go could not follow it, and the array.</summary>
    public Dictionary<IrLocal, IrLocal> Cells { get; } = [];

    /// <summary>What goes into each pointer: the values it is declared with and assigned.</summary>
    public List<(IrLocal Target, IrExpr Value)> Flows { get; } = [];

    /// <summary>Every expression of the function, those of its lambdas and block values among them.</summary>
    public List<IrExpr> Nodes { get; } = [];

  }

  private readonly IrModule _module;
  private readonly List<Scope> _scopes = [];
  private readonly Dictionary<string, Scope> _byName = new(StringComparer.Ordinal);
  private readonly List<(string Function, string Problem)> _problems = [];

  /// <summary>Whether the module asks for a class only one of the null pointer and an index outside is of.</summary>
  private readonly bool _tells;

  private GoPointers(IrModule module) {
    this._module = module;
    foreach (var function in module.Functions)
      this._byName[function.Name] = this.Read(function.Parameters.Any(parameter => parameter.Type.IsPointer) || IrTree.Nodes(function.Body).Any(node => node.Type.IsPointer) ? Names.Run(function) : function);

    this._scopes.AddRange(module.Functions.Select(function => this._byName[function.Name]));
    this._tells = module.Functions.Any(function => IrBodies.Statements(function.Body).OfType<IrTry>().SelectMany(attempt => attempt.Catches).Any(clause => Tells(clause.Class)))
      || this._scopes.SelectMany(scope => scope.Nodes).Any(node => node is IrTypeTest or IrCast or IrAsCast && ((node as IrTypeTest)?.Target ?? node.Type).ClassType is { } type && Tells(type));
    this.Signatures();
    this.Settle();
    foreach (var scope in this._scopes)
      this.Place(scope);
  }

  internal static bool Tells(IrClassType type) => IrExceptionClass.IndexOutOfRangeException.DerivesFrom(type) != IrExceptionClass.NullReferenceException.DerivesFrom(type);

  /// <summary>The module with its pointers written as slices and positions; as it is without pointers, and where one of them has no such form.</summary>
  /// <param name="module">The module.</param>
  public static IrModule Run(IrModule module) {
    if (!HasPointers(module))
      return module;

    var pointers = new GoPointers(module);
    return pointers._problems.Count > 0 ? module : pointers.Rewritten();
  }

  /// <summary>Why the pointers of a module have no form in Go, each with the function it is in; empty for a module without any.</summary>
  /// <param name="module">The module.</param>
  public static IReadOnlyList<(string Function, string Problem)> Refusals(IrModule module) => HasPointers(module) ? [.. new GoPointers(module)._problems.Distinct()] : [];

  private static bool HasPointers(IrModule module)
    => module.Functions.Any(function => function.Parameters.Concat(function.Locals).Any(local => local.Type.IsPointer) || IrTree.Nodes(function.Body).Any(node => node.Type.IsPointer));

  private void Refuse(Scope scope, string problem) => this._problems.Add((scope.Function.Name, problem));

  /// <summary>Reads a function: its pointers, what goes into them, and what is written.</summary>
  private Scope Read(IrFunction function) {
    var scope = new Scope(function);
    foreach (var parameter in function.Parameters.Where(parameter => parameter.Type.IsPointer)) {
      var pointer = new Pointer(parameter, true) { Moves = function.IsPublic };
      pointer.Regions.Add(new(Origin.Parameter, parameter));
      scope.Pointers[parameter] = pointer;
    }

    foreach (var local in function.Locals.Where(local => local.Type.IsPointer))
      scope.Pointers[local] = new(local, false);

    this.Read(scope, function.Body, []);
    return scope;
  }

  private void Read(Scope scope, IrBlock block, IReadOnlyList<IrBlock> around) {
    IReadOnlyList<IrBlock> blocks = [.. around, block];
    foreach (var statement in block.Statements) {
      foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
        scope.Nodes.Add(node);
        switch (node) {
          case IrBind bind:
            scope.Written.Add(bind.Local);
            break;
          case IrRef { Place: var place } when IrReferences.Root(place) is { } passed:
            scope.Written.Add(passed);
            break;
          case IrLambda lambda:
            this.Read(scope, lambda.Body, blocks);
            break;
          case IrBlockValue value:
            this.Read(scope, value.Body, blocks);
            break;
        }
      }

      switch (statement) {
        case IrDeclare declare:
          scope.Blocks[declare.Local] = blocks;
          scope.Declarations[declare.Local] = scope.Declarations.GetValueOrDefault(declare.Local) + 1;
          if (declare.Local.Type.IsPointer && declare.Initializer is { } initial)
            this.Flow(scope, declare.Local, initial);

          break;
        case IrAssign assign:
          scope.Written.Add(assign.Local);
          if (assign.Local.Type.IsPointer)
            this.Flow(scope, assign.Local, assign.Value);

          break;
      }

      foreach (var inner in IrTree.Blocks(statement))
        this.Read(scope, inner, blocks);
    }
  }

  private void Flow(Scope scope, IrLocal target, IrExpr value) {
    if (value is IrIntrinsic { Op: IrIntrinsicOp.Pin or IrIntrinsicOp.StackAlloc } made) {
      var pointer = scope.Pointers[target];
      var source = made.Arguments[0].Type;
      pointer.Made = made;
      pointer.Regions.Add(new(Origin.Declared, target));
      pointer.Element = made.Type.Element!;
      pointer.Form = made.Op == IrIntrinsicOp.StackAlloc || source.IsArray ? Form.Array : source.Kind == IrTypeKind.ReadOnlySpan ? Form.ReadOnlySpan : Form.Span;
      pointer.Moves = made is { Op: IrIntrinsicOp.Pin, Arguments: [_, not IrConst { Value: 0 }] };
      if (source.IsVolatile)
        this.Refuse(scope, "a pointer into volatile memory");

      return;
    }

    scope.Flows.Add((target, value));
  }

  /// <summary>The variable, the address or the null pointer a pointer is made of by steps and casts.</summary>
  private static IrExpr Root(IrExpr pointer) => pointer is IrIntrinsic { Op: IrIntrinsicOp.PointerAdd or IrIntrinsicOp.PointerCast, Arguments: [var inner, ..] } ? Root(inner) : pointer;

  /// <summary>The regions a pointer may point into.</summary>
  private static IEnumerable<Region> RegionsOf(Scope scope, IrExpr pointer) => Root(pointer) switch {
    IrLocalRef { Local: var local } => scope.Pointers[local].Regions,
    IrIntrinsic { Arguments: [IrLocalRef { Local: var owner }] } => [new(Origin.Address, owner)],
    _ => [new(Origin.Null, null)]
  };

  /// <summary>Whether a pointer stands at the start of its region.</summary>
  private static bool IsStart(Scope scope, IrExpr pointer) => pointer switch {
    IrLocalRef { Local: var local } => !scope.Pointers[local].Moves,
    IrIntrinsic { Op: IrIntrinsicOp.PointerAdd, Arguments: [var inner, IrConst { Value: 0 }] } => IsStart(scope, inner),
    IrIntrinsic { Op: IrIntrinsicOp.PointerAdd } => false,
    IrIntrinsic { Op: IrIntrinsicOp.PointerCast, Arguments: [var inner] } => IsStart(scope, inner),
    _ => true
  };

  /// <summary>The functions whose calls pass a pointer, by name; refuses those whose calls are not all plain to see.</summary>
  private void Signatures() {
    foreach (var scope in this._scopes)
      foreach (var node in scope.Nodes)
        if (node is IrBoundMethod { Method.Function: var bound } && this.TakesPointer(bound) || node is IrFunctionRef { Function: var named } && this.TakesPointer(named))
          this.Refuse(scope, "a function value that takes a pointer");
        else if (node is IrForeignCall foreign && foreign.Arguments.Any(argument => argument.Type.IsPointer))
          this.Refuse(scope, "a pointer passed to a foreign function");

    foreach (var method in this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods))
      if ((method.IsVirtual || method.Implements.Count > 0) && this.TakesPointer(method.Function))
        this.Refuse(this._byName[method.Function], "a pointer parameter of a virtual method");
  }

  private bool TakesPointer(string function) => this._byName.TryGetValue(function, out var scope) && scope.Function.Parameters.Any(parameter => parameter.Type.IsPointer);

  /// <summary>The pointers a call passes and the parameters that take them.</summary>
  private IEnumerable<(IrExpr Argument, Pointer Parameter)> Passed(IrExpr node) {
    if (Called(node) is not { } called || !this._byName.TryGetValue(called.Function, out var callee))
      yield break;

    // The receiver, and the new object, is the first parameter and no argument.
    var parameters = callee.Function.Parameters.Skip(callee.Function.Parameters.Count - called.Arguments.Count).ToList();
    for (var index = 0; index < parameters.Count; ++index)
      if (parameters[index].Type.IsPointer)
        yield return (called.Arguments[index], callee.Pointers[parameters[index]]);
  }

  private static (string Function, IReadOnlyList<IrExpr> Arguments)? Called(IrExpr node) => node switch {
    IrCall call => (call.Function, call.Arguments),
    IrMethodCall call => (call.Method.Function, call.Arguments),
    IrNew creation => (creation.Constructor.Function, creation.Arguments),
    _ => null
  };

  /// <summary>Follows what goes into the pointers through the module until nothing new is found.</summary>
  private void Settle() {
    var changed = true;
    while (changed) {
      changed = false;
      foreach (var scope in this._scopes) {
        foreach (var (target, value) in scope.Flows) {
          var pointer = scope.Pointers[target];
          foreach (var region in RegionsOf(scope, value).ToList())
            changed |= pointer.Regions.Add(region);

          changed |= this.Join(scope, pointer, value);
        }

        foreach (var node in scope.Nodes)
          foreach (var (argument, parameter) in this.Passed(node))
            changed |= this.Join(scope, parameter, argument);
      }
    }
  }

  /// <summary>Gives a pointer what the one that goes into it brings: the elements, their form, and whether it is moved.</summary>
  private bool Join(Scope scope, Pointer pointer, IrExpr value) {
    var changed = false;
    var (element, form) = Root(value) switch {
      IrLocalRef { Local: var local } => (scope.Pointers[local].Element, scope.Pointers[local].Form),
      IrIntrinsic { Arguments: [IrLocalRef { Local: var owner }] } => (owner.Type.Representation, Form.Array),
      _ => (null, Form.Array)
    };
    if (element is not null && pointer.Element is null) {
      pointer.Element = element;
      changed = true;
    } else if (element is not null && pointer.Element != element) {
      this.Refuse(scope, $"a pointer into an array of {pointer.Element} and one of {element}");
    }

    if (form > pointer.Form) {
      pointer.Form = form;
      changed = true;
    }

    if (!pointer.Moves && !IsStart(scope, value)) {
      pointer.Moves = true;
      changed = true;
    }

    return changed;
  }

  /// <summary>Decides where each pointer of a function finds its region, and which variables have to live in an array.</summary>
  private void Place(Scope scope) {
    foreach (var pointer in scope.Pointers.Values) {
      // No region at all: nothing goes into it, so nothing reads it either.
      pointer.Element ??= pointer.Local.Type.Element is { IsNumeric: true } own ? own : IrType.U8;
      pointer.Carries = pointer.IsParameter || pointer.Regions.Count != 1 || pointer.Regions.Single() is var region && (region.Origin == Origin.Null || !IsInScope(scope, region.Owner!, pointer.Local));
    }

    foreach (var node in scope.Nodes)
      switch (node) {
        case IrIntrinsic { Op: IrIntrinsicOp.PointerLoad, Arguments: [var pointer] }:
          this.Access(scope, pointer, node.Type);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.PointerStore, Arguments: [var pointer, var value] }:
          this.Access(scope, pointer, value.Type);
          if (FormOf(scope, pointer) == Form.ReadOnlySpan)
            this.Refuse(scope, "a store through a pointer into a read-only view");

          break;
        case IrIntrinsic { Op: IrIntrinsicOp.PointerAdd, Arguments: [var pointer, _] }:
          this.Fits(scope, pointer, pointer.Type.Element!);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.PointerDifference, Arguments: [var left, _] }:
          this.Fits(scope, left, left.Type.Element!);
          this.Compared(scope, node);
          break;
        case IrIntrinsic intrinsic when IrPointers.IsComparison(intrinsic.Op):
          this.Compared(scope, node);
          break;
        case IrBind { Type.IsPointer: true }:
          this.Refuse(scope, "a pointer assigned inside an expression");
          break;
        default:
          foreach (var (argument, parameter) in this.Passed(node)) {
            this.Hold(scope, argument);
            this.Converted(scope, argument, parameter);
          }

          break;
      }

    foreach (var (target, value) in scope.Flows)
      if (scope.Pointers[target] is { Carries: true } pointer) {
        this.Hold(scope, value);
        this.Converted(scope, value, pointer);
      }
  }

  /// <summary>Whether a variable can be named wherever a pointer can: it is declared in the block of the pointer or in one around it.</summary>
  private static bool IsInScope(Scope scope, IrLocal owner, IrLocal pointer)
    => !scope.Blocks.TryGetValue(owner, out var blocks) || scope.Blocks[pointer].Any(block => ReferenceEquals(block, blocks[^1]));

  private static Form FormOf(Scope scope, IrExpr pointer) => Root(pointer) is IrLocalRef { Local: var local } ? scope.Pointers[local].Form : Form.Array;

  /// <summary>The type of the elements of the region of a pointer; <see langword="null"/> for the null pointer.</summary>
  private static IrType? ElementOf(Scope scope, IrExpr pointer) => Root(pointer) switch {
    IrLocalRef { Local: var local } => scope.Pointers[local].Element,
    IrIntrinsic { Arguments: [IrLocalRef { Local: var owner }] } => owner.Type.Representation,
    _ => null
  };

  /// <summary>The one variable whose address a pointer is; <see langword="null"/> for any other pointer.</summary>
  private static IrLocal? AddressOf(Scope scope, IrExpr pointer) => Root(pointer) switch {
    IrLocalRef { Local: var local } when scope.Pointers[local] is { Carries: false } held && held.Regions.Single() is { Origin: Origin.Address, Owner: var owner } => owner,
    IrIntrinsic { Arguments: [IrLocalRef { Local: var owner }] } => owner,
    _ => null
  };

  /// <summary>A load or a store: of the type of the region, of another of its width, or of a wider one in bytes.</summary>
  private void Access(Scope scope, IrExpr pointer, IrType type) {
    this.Fits(scope, pointer, type);
    if (AddressOf(scope, pointer) is { } owner && (!IsStart(scope, pointer) || type.Size != owner.Type.Size))
      this.Cell(scope, owner);
  }

  /// <summary>Whether elements of a type can be counted and read in the region of a pointer.</summary>
  private void Fits(Scope scope, IrExpr pointer, IrType type) {
    if (ElementOf(scope, pointer) is { } element && type.Size != element.Size && element != IrType.U8)
      this.Refuse(scope, $"a pointer of {type} into an array of {element}");
  }

  /// <summary>A pointer that goes on without its region being known where it is read: a variable it is the address of has to live in an array.</summary>
  private void Hold(Scope scope, IrExpr pointer) {
    if (AddressOf(scope, pointer) is { } owner)
      this.Cell(scope, owner);
  }

  private void Cell(Scope scope, IrLocal owner) {
    if (scope.Cells.ContainsKey(owner))
      return;

    if (!scope.Blocks.ContainsKey(owner) && !scope.Function.Parameters.Contains(owner) || owner.IsReference || scope.Nodes.OfType<IrBind>().Any(bind => bind.Local == owner))
      this.Refuse(scope, "the address of a variable of a loop");

    scope.Cells[owner] = owner;
  }

  /// <summary>A region goes where one of another form is held: an array that may be null is no view, the null pointer itself is the empty one.</summary>
  private void Converted(Scope scope, IrExpr value, Pointer target) {
    if (target.Form != Form.Array && Root(value) is not IrNull && FormOf(scope, value) == Form.Array && MayBeNull(scope, value))
      this.Refuse(scope, "a pointer into a view and into an array that may be null");
  }

  /// <summary>Whether the region of a pointer may be the array that is absent, or one without elements a pin made the null pointer of.</summary>
  private static bool MayBeNull(Scope scope, IrExpr pointer)
    => RegionsOf(scope, pointer).Any(region => region.Origin switch {
      Origin.Address => false,
      Origin.Declared => scope.Pointers[region.Owner!].Made is { Op: IrIntrinsicOp.Pin, Arguments.Count: 1 },
      _ => true
    });

  /// <summary>A comparison or difference: of positions in one region, else of two arrays, which have an identity.</summary>
  private void Compared(Scope scope, IrExpr comparison) {
    var (left, right) = (IrTree.Operands(comparison)[0], IrTree.Operands(comparison)[1]);
    if (Root(left) is IrNull || Root(right) is IrNull || IsOneRegion(scope, left, right) || AreApart(scope, left, right))
      return;

    if (FormOf(scope, left) != Form.Array || FormOf(scope, right) != Form.Array)
      this.Refuse(scope, "a comparison of pointers into two views");
    else if (ElementOf(scope, left) != ElementOf(scope, right))
      this.Refuse(scope, $"a pointer into an array of {ElementOf(scope, left)} and one of {ElementOf(scope, right)}");
  }

  /// <summary>Whether two pointers are read in one region: they start from one variable, or from two that stand in one.</summary>
  private static bool IsOneRegion(Scope scope, IrExpr left, IrExpr right) {
    if (Root(left) is IrLocalRef first && Root(right) is IrLocalRef second && first.Local == second.Local)
      return true;

    return RegionOf(scope, left) is { } one && RegionOf(scope, right) is { } other && one == other;
  }

  /// <summary>The region a pointer is known to stand in; <see langword="null"/> where it carries its own.</summary>
  private static Region? RegionOf(Scope scope, IrExpr pointer) => Root(pointer) switch {
    // A parameter nothing else goes into stands in what it was given.
    IrLocalRef { Local: var local } when scope.Pointers[local] is var held && (!held.Carries || held is { IsParameter: true, Regions.Count: 1 }) => held.Regions.Single(),
    IrIntrinsic { Arguments: [IrLocalRef { Local: var owner }] } => new(Origin.Address, owner),
    _ => null
  };

  /// <summary>Whether two pointers are known to stand in two regions: one in memory of the function's own, that of a <c>stackalloc</c> or of a variable, which the other is never given.</summary>
  private static bool AreApart(Scope scope, IrExpr left, IrExpr right) => IsApartFrom(scope, left, right) || IsApartFrom(scope, right, left);

  private static bool IsApartFrom(Scope scope, IrExpr pointer, IrExpr other)
    => RegionOf(scope, pointer) is { } region && (region.Origin == Origin.Address || region.Origin == Origin.Declared && scope.Pointers[region.Owner!].Made!.Op == IrIntrinsicOp.StackAlloc)
      && !RegionsOf(scope, other).Contains(region);

}
