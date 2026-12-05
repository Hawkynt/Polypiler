using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Specialize;

/// <summary>
/// The elements of lists and maps of variants (#1977, ADR 0300 decision 2): a list or a map of the
/// dynamic type, held by a local or a global, whose every element the module stores is a variant of
/// one tag made of a value - as the de-dynamicization writes a value it proved exact - holds those
/// values instead. The container must be used only through the operations that read, write, count,
/// remove or enumerate its elements, and be built where it is assigned, so that no other code sees it:
/// passed to a call, returned, copied to another place, bound, or an element of another value, it stays
/// as it is. A read of an element boxes it with its tag again, a store takes the value inside the box,
/// a loop over it assigns its variable the boxed element; the pass after it types what reads them.
/// </summary>
public static class ContainerElements {

  /// <summary>The operations that take the container as their first argument and that a typed container keeps.</summary>
  private static readonly HashSet<IrCollectionOp> _uses = [
    IrCollectionOp.ListCount, IrCollectionOp.ListGet, IrCollectionOp.ListSet, IrCollectionOp.ListAdd, IrCollectionOp.ListInsert,
    IrCollectionOp.ListRemoveAt, IrCollectionOp.ListClear, IrCollectionOp.MapCount, IrCollectionOp.MapGet, IrCollectionOp.MapContainsKey,
    IrCollectionOp.MapPut, IrCollectionOp.MapAdd, IrCollectionOp.MapTryAdd, IrCollectionOp.MapRemove, IrCollectionOp.MapClear
  ];

  /// <summary>The operations that make a new container.</summary>
  private static readonly HashSet<IrCollectionOp> _constructions = [IrCollectionOp.ListNew, IrCollectionOp.ListOf, IrCollectionOp.MapNew];

  /// <summary>The index of the element an operation stores, or <see langword="null"/> for one that stores none.</summary>
  private static int? Stored(IrCollectionOp operation) => operation switch {
    IrCollectionOp.ListAdd => 1,
    IrCollectionOp.ListSet or IrCollectionOp.ListInsert or IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd => 2,
    _ => null
  };

  /// <summary>A place that holds a container: a local, or a global by its name.</summary>
  private readonly record struct Place(IrLocal? Local, string? Global);

  /// <summary>What the module does with one container: whether it stays, and the tag and type of every element it stores.</summary>
  private sealed class Holder {

    public bool Stays { get; set; }

    public HashSet<(IrVariantTag Tag, IrType Type)> Elements { get; } = [];

  }

  /// <summary>Types the elements of the containers of a module where the module proves them.</summary>
  /// <param name="module">The module.</param>
  /// <param name="semantics">The semantics table of the module's language, whose helpers are left as they are.</param>
  /// <returns>The module, the same object where no container is typed.</returns>
  public static IrModule Run(IrModule module, IDynamicSemantics semantics) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(semantics);
    var holders = new Dictionary<Place, Holder>();
    foreach (var global in module.Globals.Where(global => Dynamic(global.Type)))
      holders[new(null, global.Name)] = new() { Stays = global.Initializer is not null && !Built(global.Initializer) };
    foreach (var function in module.Functions) {
      var parameters = function.Parameters.Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Parameters)).ToHashSet();
      foreach (var local in function.Locals.Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Locals)).Where(local => Dynamic(local.Type) && !parameters.Contains(local)))
        holders[new(local, null)] = new();
    }

    if (holders.Count == 0)
      return module;
    foreach (var global in module.Globals)
      if (global.Initializer is { } initializer)
        new Survey(holders, false).Initial(holders.GetValueOrDefault(new Place(null, global.Name)), initializer);
    foreach (var function in module.Functions)
      new Survey(holders, semantics.IsHelper(function.Name)).Statement(function.Body);

    var typed = holders.Where(pair => !pair.Value.Stays && pair.Value.Elements.Count == 1).ToDictionary(pair => pair.Key, pair => pair.Value.Elements.Single());
    if (typed.Count == 0)
      return module;
    var rewrite = new Rewrite(typed);
    return module with {
      Globals = [.. module.Globals.Select(rewrite.Global)],
      Functions = [.. module.Functions.Select(rewrite.Function)]
    };
  }

  /// <summary>Whether a type is a list of variants or a map whose values are variants.</summary>
  private static bool Dynamic(IrType type) => type.Kind is IrTypeKind.List or IrTypeKind.Map && type.Element!.IsVariant;

  /// <summary>Whether an expression makes a new container.</summary>
  private static bool Built(IrExpr value) => value is IrCollection collection && _constructions.Contains(collection.Op);

  /// <summary>The type of a container of the element type given in place of its variants.</summary>
  private static IrType Of(IrType container, IrType element) => container.Kind == IrTypeKind.List ? IrType.List(element) : IrType.Map(container.Key!, element, container.Order);

  /// <summary>The walk over the code that finds how every container is used and what it stores.</summary>
  private sealed class Survey(Dictionary<Place, Holder> holders, bool helper) {

    private Holder? Holder(IrExpr expression) => expression switch {
      IrLocalRef reference => holders.GetValueOrDefault(new Place(reference.Local, null)),
      IrGlobalRef reference => holders.GetValueOrDefault(new Place(null, reference.Global.Name)),
      _ => null
    };

    /// <summary>A value stored in a container: a variant of a tag made of a value, else the container stays.</summary>
    private static void Store(Holder holder, IrExpr value) {
      if (value is IrVariantOf { Value: { } payload } made)
        holder.Elements.Add((made.Tag, payload.Type));
      else
        holder.Stays = true;
    }

    /// <summary>A value assigned a place: a new container, whose items it stores; any other value, after which the place stays.</summary>
    private void Assigned(Holder? holder, IrExpr? value) {
      if (holder is null || value is null)
        return;
      if (!Built(value)) {
        holder.Stays = true;
        return;
      }

      foreach (var item in ((IrCollection)value).Arguments)
        Store(holder, item);
    }

    /// <summary>The initial value of a global.</summary>
    public void Initial(Holder? holder, IrExpr initializer) {
      if (holder is not null && Built(initializer)) {
        this.Assigned(holder, initializer);
        foreach (var item in ((IrCollection)initializer).Arguments)
          this.Expression(item, null, 0);
        return;
      }

      this.Expression(initializer, null, 0);
    }

    public void Statement(IrStmt statement) {
      switch (statement) {
        case IrDeclare declare:
          this.Assigned(holders.GetValueOrDefault(new Place(declare.Local, null)), declare.Initializer);
          break;
        case IrAssign assign:
          this.Assigned(holders.GetValueOrDefault(new Place(assign.Local, null)), assign.Value);
          break;
        case IrGlobalAssign assign:
          this.Assigned(holders.GetValueOrDefault(new Place(null, assign.Global.Name)), assign.Value);
          break;
      }

      foreach (var written in Written(statement))
        if (holders.TryGetValue(new Place(written, null), out var holder))
          holder.Stays = true;
      var expressions = IrTree.Expressions(statement);
      for (var index = 0; index < expressions.Count; ++index)
        // The collection of a loop over it is a use; any other expression is a value of the statement.
        if (statement is IrForEachCollection && index == 0 && this.Holder(expressions[index]) is not null)
          this.Used(this.Holder(expressions[index])!);
        else if (statement is IrDeclare or IrAssign or IrGlobalAssign && Built(expressions[index]))
          // What a new container is built of is read; the container itself is no use of a place.
          foreach (var item in ((IrCollection)expressions[index]).Arguments)
            this.Expression(item, null, 0);
        else
          this.Expression(expressions[index], null, 0);
      foreach (var block in IrTree.Blocks(statement))
        foreach (var inner in block.Statements)
          this.Statement(inner);
    }

    /// <summary>A use of a container through an operation it keeps: a helper of the language may rely on its type, so there it stays.</summary>
    private void Used(Holder holder) => holder.Stays |= helper;

    public void Expression(IrExpr expression, IrExpr? parent, int index) {
      if (this.Holder(expression) is { } holder) {
        if (parent is IrCollection collection && index == 0 && _uses.Contains(collection.Op))
          this.Used(holder);
        else
          holder.Stays = true;
      }

      if (expression is IrBind bind && holders.TryGetValue(new Place(bind.Local, null), out var bound))
        bound.Stays = true;
      if (expression is IrCollection { Arguments: [var target, ..] } operation && this.Holder(target) is { } stored && Stored(operation.Op) is { } at)
        Store(stored, operation.Arguments[at]);
      if (expression is IrLambda lambda) {
        this.Statement(lambda.Body);
        return;
      }

      var operands = IrTree.Operands(expression);
      for (var position = 0; position < operands.Count; ++position)
        this.Expression(operands[position], expression, position);
    }

    /// <summary>The locals a statement writes other than by an assignment: a loop's variables, a resource, a caught exception.</summary>
    private static IEnumerable<IrLocal> Written(IrStmt statement) => statement switch {
      IrDeclare => [],
      IrFor loop => loop.PerIteration,
      _ => DeDynamicize.Declared(statement)
    };

  }

  /// <summary>The module with the typed containers: their places retyped, their elements stored unboxed and read boxed again.</summary>
  private sealed class Rewrite(Dictionary<Place, (IrVariantTag Tag, IrType Type)> typed) {

    private readonly Dictionary<IrLocal, IrLocal> _locals = typed.Keys.Where(place => place.Local is not null).ToDictionary(place => place.Local!, place => place.Local! with { Type = Of(place.Local!.Type, typed[place].Type) });

    private readonly Dictionary<string, IrGlobal> _globals = [];

    /// <summary>The locals of loops over a typed container that the rewrite adds, of the function it is rewriting.</summary>
    private readonly List<IrLocal> _added = [];

    private HashSet<string> _taken = [];

    private (IrVariantTag Tag, IrType Type)? Element(IrExpr expression) => expression switch {
      IrLocalRef reference when typed.TryGetValue(new Place(reference.Local, null), out var element) => element,
      IrGlobalRef reference when typed.TryGetValue(new Place(null, reference.Global.Name), out var element) => element,
      _ => null
    };

    private IrLocal Local(IrLocal local) => this._locals.GetValueOrDefault(local, local);

    public IrGlobal Global(IrGlobal global) {
      if (!typed.TryGetValue(new Place(null, global.Name), out var element))
        return global;
      var retyped = global with { Type = Of(global.Type, element.Type), Initializer = global.Initializer is { } initializer ? this.Built(initializer, element) : null };
      this._globals[global.Name] = retyped;
      return retyped;
    }

    public IrFunction Function(IrFunction function) {
      this._added.Clear();
      this._taken = function.Parameters.Concat(function.Locals).Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals))).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
      var body = (IrBlock)this.Statement(function.Body);
      return function with { Locals = [.. function.Locals.Select(this.Local), .. this._added], Body = body };
    }

    /// <summary>A new container of typed elements: its items taken out of their boxes.</summary>
    private IrExpr Built(IrExpr value, (IrVariantTag Tag, IrType Type) element) {
      var made = (IrCollection)value;
      return made with { Type = Of(made.Type, element.Type), Arguments = [.. made.Arguments.Select(item => ((IrVariantOf)this.Expression(item)).Value!)] };
    }

    private IrStmt Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          return block with { Statements = [.. block.Statements.Select(this.Statement)] };
        case IrDeclare declare when this._locals.TryGetValue(declare.Local, out var local):
          return declare with { Local = local, Initializer = declare.Initializer is { } initializer ? this.Built(initializer, typed[new Place(declare.Local, null)]) : null };
        case IrAssign assign when this._locals.TryGetValue(assign.Local, out var local):
          return assign with { Local = local, Value = this.Built(assign.Value, typed[new Place(assign.Local, null)]) };
        case IrGlobalAssign assign when typed.TryGetValue(new Place(null, assign.Global.Name), out var element):
          return assign with { Global = this._globals[assign.Global.Name], Value = this.Built(assign.Value, element) };
        case IrForEachCollection loop when this.Element(loop.Collection) is { } element:
          return this.Loop(loop, element);
      }

      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(block => (IrBlock)this.Statement(block))]);
    }

    /// <summary>A loop over a typed container: a new local takes each element, and the loop's own variable, declared in its body, its box.</summary>
    private IrForEachCollection Loop(IrForEachCollection loop, (IrVariantTag Tag, IrType Type) element) {
      var body = (IrBlock)this.Statement(loop.Body);
      var variable = loop.Collection.Type.Kind == IrTypeKind.List ? loop.Element : loop.Value;
      if (variable is null)
        return loop with { Collection = this.Expression(loop.Collection), Body = body };
      var name = variable.Name + "Element";
      for (var number = 2; !this._taken.Add(name); ++number)
        name = variable.Name + "Element" + number;
      var held = new IrLocal(name, element.Type);
      this._added.Add(held);
      body = body with { Statements = [new IrDeclare(variable, new IrVariantOf(element.Tag, new IrLocalRef(held))), .. body.Statements] };
      return loop.Collection.Type.Kind == IrTypeKind.List
        ? loop with { Collection = this.Expression(loop.Collection), Element = held, Body = body }
        : loop with { Collection = this.Expression(loop.Collection), Value = held, Body = body };
    }

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference when this._locals.TryGetValue(reference.Local, out var local):
          return new IrLocalRef(local) { Origins = reference.Origins };
        case IrGlobalRef reference when this._globals.TryGetValue(reference.Global.Name, out var global):
          return new IrGlobalRef(global) { Origins = reference.Origins };
        case IrLambda lambda:
          return lambda with {
            Captures = [.. lambda.Captures.Select(this.Local)],
            Locals = [.. lambda.Locals.Select(this.Local)],
            Body = (IrBlock)this.Statement(lambda.Body)
          };
        case IrCollection { Arguments: [var target, ..] } operation when this.Element(target) is { } element:
          var arguments = operation.Arguments.Select(this.Expression).ToList();
          if (Stored(operation.Op) is { } at)
            arguments[at] = ((IrVariantOf)arguments[at]).Value!;
          if (operation.Op is IrCollectionOp.ListGet or IrCollectionOp.MapGet)
            return new IrVariantOf(element.Tag, operation with { Type = element.Type, Arguments = arguments }) { Origins = operation.Origins };
          return operation with { Arguments = arguments };
      }

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
    }

  }

}
