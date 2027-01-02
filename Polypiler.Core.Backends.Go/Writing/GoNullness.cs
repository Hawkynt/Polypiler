using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// Which strings and arrays of a module may be <c>null</c> (#2965), elements of arrays among them (#3123). A Go <c>string</c> has no <c>nil</c>, so
/// a place of one that may be is a <c>*string</c>; a slice has, but its length is 0 then, where the IR
/// traps. A place may hold <c>null</c> where it is given <c>null</c> or a value that may be, where the module
/// tests it, or where a constructor leaves the field of an object unset; the facts are the smallest set
/// closed under what the module gives where. The methods of a slot (<see cref="GoSlots"/>) share their parameters and their result.
/// Like the Rust backend's analysis, an exported parameter nothing tests is taken to be given a value.
/// </summary>
internal sealed partial class GoNullness {

  /// <summary>A place of the module: a variable of a function, a parameter of a slot by its number, a result, a field or a global.</summary>
  private readonly record struct Fact(string? Function, IrLocal? Local, int Parameter, object? Member);

  private readonly HashSet<Fact> _facts = [];

  /// <summary>
  /// The places of strings that are pointers for their type alone (#4921): a parameter or a result of a function used as
  /// a value, where another function value of the type takes or gives <c>null</c>. None of them holds it.
  /// </summary>
  private readonly HashSet<Fact> _pointers = [];

  /// <summary>The places of strings that are of one type in Go: of a function type, and of what is used as a value of it.</summary>
  private readonly HashSet<(Fact, Fact)> _typed = [];

  private readonly GoProvenNull _proven = new();
  private readonly HashSet<Reference> _madeLists = [];
  private readonly Dictionary<string, IrFunction> _byName = new(StringComparer.Ordinal);

  /// <summary>The function that stands for the slot of a method, by the function of the method.</summary>
  private readonly Dictionary<string, string> _slots = new(StringComparer.Ordinal);

  /// <summary>The numbers of the parameters of every function.</summary>
  private readonly Dictionary<(string Function, IrLocal Local), int> _parameters = [];

  private static bool IsTracked(IrType type) => type.IsString || type.IsArray;

  private Fact Of(string function, IrLocal local) => this._parameters.TryGetValue((function, local), out var number)
    ? new(this.Slot(function), null, number, null)
    : new(function, local, -1, null);

  /// <summary>The number of a result, which is no parameter.</summary>
  private const int Result = -1;

  private Fact ResultOf(string function) => new(this.Slot(function), null, Result, null);

  /// <summary>A field as itself, a global by its name: a field of a class is one object wherever the module names it.</summary>
  private static Fact Of(object member) => new(null, null, -1, member is IrField field ? new Reference(field) : ((IrGlobal)member).Name);

  /// <summary>A parameter by its number, or the result, of every function value of a type: which function a call runs is not known.</summary>
  private static Fact Of(IrType signature, int parameter) => new(null, null, parameter, new Signature(signature.ToString()));

  private sealed record Signature(string Text);

  /// <summary>The text of every value of the dynamic type that holds one (#4392): which value it is read from is not known.</summary>
  private static readonly Fact _texts = new(null, null, -1, typeof(IrVariantOf));

  /// <summary>Whether a value of the dynamic type may hold <c>null</c> as its text.</summary>
  public bool HoldsNullTexts => this._facts.Contains(_texts);

  private sealed class Reference(object value) {

    private readonly object _value = value;

    public override bool Equals(object? obj) => obj is Reference other && ReferenceEquals(this._value, other._value);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this._value);

  }

  private string Slot(string function) => this._slots.GetValueOrDefault(function, function);

  /// <summary>Whether a place is one that may hold <c>null</c>, or a string that is a pointer as one that may.</summary>
  private bool IsHeld(Fact place) => this._facts.Contains(place) || this._pointers.Contains(place);

  /// <summary>Whether a variable or parameter of a function may hold <c>null</c>, or is a string that is a pointer for its type.</summary>
  public bool MayBeNull(string function, IrLocal local) => this.IsHeld(this.Of(function, local));

  /// <summary>Whether a field of a class may hold <c>null</c>.</summary>
  public bool MayBeNull(IrField field) => this._facts.Contains(Of(field));

  /// <summary>Whether a global may hold <c>null</c>.</summary>
  public bool MayBeNull(IrGlobal global) => this._facts.Contains(Of(global));

  /// <summary>Whether a function may give <c>null</c>, or a string that is a pointer for its type.</summary>
  public bool GivesNull(string function) => this.IsHeld(this.ResultOf(function));

  /// <summary>Whether function values of a type may give <c>null</c>: one of them does.</summary>
  /// <param name="signature">The type of the function values.</param>
  public bool GivesNull(IrType signature) => this.IsHeld(Of(signature, Result));

  /// <summary>Whether function values of a type may be given <c>null</c> for a parameter.</summary>
  /// <param name="signature">The type of the function values.</param>
  /// <param name="parameter">The number of the parameter.</param>
  public bool TakesNull(IrType signature, int parameter) => this.IsHeld(Of(signature, parameter));

  /// <summary>Whether a field holds a list made for it from the end of every constructor on: nothing else is ever stored there.</summary>
  /// <param name="field">The field of a class.</param>
  public bool HoldsMadeLists(IrField field) => this._madeLists.Contains(new(field));

  /// <summary>The variables of a function that only ever hold lists made for them.</summary>
  /// <param name="function">The function.</param>
  public static IEnumerable<IrLocal> MadeLists(IrFunction function) {
    var (declared, others) = (new HashSet<IrLocal>(), new HashSet<IrLocal>(function.Parameters));
    foreach (var statement in GoProvenNull.Statements(function.Body))
      switch (statement) {
        case IrDeclare { Local.Type.IsList: true } declaration:
          (IsMadeList(declaration.Initializer) ? declared : others).Add(declaration.Local);
          break;
        case IrAssign { Local.Type.IsList: true } assignment when !IsMadeList(assignment.Value):
          others.Add(assignment.Local);
          break;
        case IrForEachCollection loop:
          others.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrForEachSequence loop:
          others.Add(loop.Element);
          break;
      }

    if (declared.Count == 0)
      return declared;

    // What a closure or an expression gives a variable is not among the statements.
    foreach (var node in IrTree.Nodes(function.Body))
      if (node is IrLambda lambda)
        others.UnionWith(lambda.Captures);
      else if (node is IrBind bind)
        others.Add(bind.Local);

    // Nor what a call writes through a reference.
    others.UnionWith(IrReferences.Bound(function));
    declared.ExceptWith(others);
    return declared;
  }

  /// <summary>Whether an expression makes a list.</summary>
  internal static bool IsMadeList(IrExpr? value) => value is IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray };

  /// <summary>Whether the value of an expression is read from a place that may hold <c>null</c> or is a pointer as one that may, or is <c>null</c>.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="value">The expression.</param>
  public bool IsNullable(string function, IrExpr value) => this.Is(function, value, this.IsHeld);

  private bool Is(string function, IrExpr value, Func<Fact, bool> asked) => IsTracked(value.Type) && value switch {
    IrNull or IrHost { Op: IrHostOp.Environment } => true,
    IrFieldLoad { Field: var field } when ReferenceEquals(field, IrExceptionClass.Path) => true,
    IrConditional choice => this.Is(function, choice.WhenTrue, asked) || this.Is(function, choice.WhenFalse, asked),
    IrBlockValue block => this.Is(function, block.Value, asked),
    _ => this.PlaceOf(function, value) is { } fact && asked(fact)
  };

  /// <summary>Whether the value of an expression may be <c>null</c> where it is evaluated: of a place that may hold it, unless a test or a read before it has shown otherwise.</summary>
  public bool MayBeNull(string function, IrExpr value) => IsTracked(value.Type) && value switch {
    IrConditional choice => this.MayBeNull(function, choice.WhenTrue) || this.MayBeNull(function, choice.WhenFalse),
    IrBind bind => this.MayBeNull(function, bind.Value),
    IrBlockValue block => this.MayBeNull(function, block.Value),
    _ => this.Is(function, value, this._facts.Contains) && !this._proven.Contains(value)
  };

  /// <summary>Whether a reference to an object (#3855) or an optional value is known not to be <c>null</c> where it is read.</summary>
  public bool IsProven(IrExpr value) => this._proven.Contains(value);

  private Fact? PlaceOf(string function, IrExpr value) => value switch {
    IrLocalRef reference => this.Of(function, reference.Local),
    IrBind bind => this.Of(function, bind.Local),
    IrBlockValue block => this.PlaceOf(function, block.Value),
    IrFieldLoad load when IsPlace(load.Field, load.Target.Type) => Of(load.Field),
    IrGlobalRef global => Of(global.Global),
    IrCall call => this.ResultOf(call.Function),
    IrMethodCall call => this.ResultOf(call.Method.Function),
    IrInvoke invoke when IsTracked(invoke.Type) => Of(invoke.Callee.Type, Result),
    IrArrayLoad load => this.StoredIn(function, load.Array),
    IrCollection { Type.IsArray: true, Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } read => this.HeldIn(function, read.Arguments[0]),
    IrRefLoad load => this.Of(function, load.Reference),
    IrVariantValue { Tag: IrVariantTag.String } => _texts,
    _ => null
  };

  /// <summary>Whether a field is a place of its own: of an object, or an array; a string in a struct is part of a value Go compares with <c>==</c>, the message of an exception never <c>null</c>.</summary>
  private static bool IsPlace(IrField field, IrType target) => (field.Type.IsArray || target.IsObject) && !(target.ClassType is { } type && IrExceptionClass.IsLibrary(type));

  /// <summary>The facts of a module.</summary>
  /// <param name="module">The module to write.</param>
  public static GoNullness Of(IrModule module) {
    var facts = new GoNullness();
    facts.Find(module);
    return facts;
  }

  private void Find(IrModule module) {
    foreach (var function in module.Functions) {
      this._byName[function.Name] = function;
      for (var index = 0; index < function.Parameters.Count; ++index)
        this._parameters.TryAdd((function.Name, function.Parameters[index]), index);
    }

    foreach (var (function, slot) in GoSlots.Of(module))
      this._slots[function] = slot;

    this.JoinArrays(module);

    // Every value that enters a place, with the function it stands in.
    var given = new List<(string Function, IrExpr Value, Fact Place)>();
    var values = new HashSet<(Fact From, Fact To)>();
    foreach (var function in module.Functions) {
      this._proven.Add(function);
      this.Collect(function, function.Body, null, given, values);
    }

    foreach (var global in module.Globals)
      if (global.Initializer is { } initializer) {
        if (IsTracked(global.Type))
          given.Add(("", initializer, Of(global)));

        foreach (var made in IrTree.Nodes(initializer).OfType<IrIntrinsic>())
          this.GiveElements(Package, made, given);

        foreach (var made in IrTree.Nodes(initializer).OfType<IrCollection>())
          this.GiveHeld(Package, made, given, values);

        given.AddRange(IrTree.Nodes(initializer).OfType<IrVariantOf>().Where(made => made.Tag == IrVariantTag.String).Select(made => (Package, made.Value!, _texts)));
      }

    foreach (var type in module.Types.OfType<IrClassType>())
      foreach (var field in type.Fields.Where(field => IsTracked(field.Type)))
        if (type.Constructors.Any(constructor => this._byName.TryGetValue(constructor.Function, out var body) && !this.Sets(type, body, field)))
          this._facts.Add(Of(field));

    var stores = module.Functions.SelectMany(function => AllStatements(function.Body)).OfType<IrFieldStore>().Where(store => !IsMadeList(store.Value)).Select(store => new Reference(store.Field)).ToHashSet();
    stores.UnionWith(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrRef>().Select(reference => reference.Place).OfType<IrFieldLoad>().Select(load => new Reference(load.Field)));
    foreach (var type in module.Types.OfType<IrClassType>())
      foreach (var field in type.Fields.Where(field => field.Type.IsList && !stores.Contains(new(field))))
        if (type.Constructors.Count > 0 && type.Constructors.All(constructor => this._byName.TryGetValue(constructor.Function, out var body) && this.Sets(type, body, field)))
          this._madeLists.Add(new(field));

    for (var changed = true; changed;) {
      changed = false;
      foreach (var (function, value, place) in given)
        if (!this._facts.Contains(place) && this.MayBeNull(function, value))
          changed |= this._facts.Add(place);

      foreach (var (from, to) in values)
        if (this._facts.Contains(from))
          changed |= this._facts.Add(to);
    }

    for (var changed = true; changed;) {
      changed = false;
      foreach (var (one, other) in this._typed)
        if (this.IsHeld(one) != this.IsHeld(other))
          changed |= this._pointers.Add(this.IsHeld(one) ? other : one);
    }
  }

  /// <summary>Every statement of a block, those of the closures in it as well.</summary>
  private static IEnumerable<IrStmt> AllStatements(IrBlock body) => GoProvenNull.Statements(body)
    .SelectMany(statement => IrTree.Expressions(statement).SelectMany(Shallow).OfType<IrLambda>().SelectMany(lambda => AllStatements(lambda.Body)).Prepend(statement));

  /// <summary>Whether a constructor stores a field of its object in every run: itself, or through the constructor of the class it begins with.</summary>
  private bool Sets(IrClassType type, IrFunction constructor, IrField field) => constructor.Body.Statements.Any(statement => statement switch {
    IrFieldStore { Target: IrLocalRef { Local: var target } } store => ReferenceEquals(store.Field, field) && target == constructor.Parameters[0],
    IrExprStmt { Expression: IrCall { Arguments: [IrLocalRef { Local: var self }, ..] } call } => self == constructor.Parameters[0] && call.Function != constructor.Name
      && type.Constructors.Any(other => other.Function == call.Function) && this._byName.TryGetValue(call.Function, out var chained) && this.Sets(type, chained, field),
    _ => false
  });

  /// <summary>
  /// Collects what the statements of a body give to which place, and the places they test; and for every function value
  /// made in it that its parameters are given what calls of its type pass, and those its result (#3717). A string is a pointer
  /// or none in the type of the function, so a parameter or a result that is one in any function value of a type is in all of them (#4921).
  /// </summary>
  private void Collect(IrFunction function, IrBlock body, IrLambda? closure, List<(string, IrExpr, Fact)> given, HashSet<(Fact, Fact)> values) {
    void Give(IrExpr? value, Fact place) {
      if (value is not null && IsTracked(value.Type))
        given.Add((function.Name, value, place));
    }

    void Arguments(string called, IReadOnlyList<IrExpr> arguments, int first) {
      if (!this._byName.TryGetValue(called, out var target))
        return;

      for (var index = 0; index < arguments.Count && index + first < target.Parameters.Count; ++index)
        if (arguments[index] is IrRef { Place: var place } && this.PlaceOf(function.Name, place) is { } named) {
          // Both are one place, whatever is known of its value where the reference is bound: a node of its own is proven nowhere.
          Give(place with { }, this.Of(called, target.Parameters[index + first]));
          given.Add((called, new IrRefLoad(target.Parameters[index + first]), named));
        } else {
          Give(arguments[index], this.Of(called, target.Parameters[index + first]));
        }
    }

    void Value(IrType signature, IEnumerable<IrLocal> parameters, Func<IrLocal, Fact> place) {
      foreach (var (parameter, index) in parameters.Select((parameter, index) => (parameter, index)))
        if (IsTracked(parameter.Type)) {
          values.Add((Of(signature, index), place(parameter)));
          if (parameter.Type.IsString)
            this._typed.Add((place(parameter), Of(signature, index)));
        }
    }

    void Named(IrType signature, string named, int first) {
      if (!this._byName.TryGetValue(named, out var target))
        return;

      Value(signature, target.Parameters.Skip(first), parameter => this.Of(named, parameter));
      if (IsTracked(target.ReturnType))
        values.Add((this.ResultOf(named), Of(signature, Result)));
      if (target.ReturnType.IsString)
        this._typed.Add((this.ResultOf(named), Of(signature, Result)));
    }

    var statements = GoProvenNull.Statements(body).ToList();
    // The element of a list or a sequence of strings, a key and a value of a map is never null, so a test of it says nothing about the variable.
    var elements = statements.OfType<IrForEachCollection>().SelectMany(loop => new[] { loop.Element, loop.Value }).Concat(statements.OfType<IrForEachSequence>().Select(loop => loop.Element)).OfType<IrLocal>().Where(element => element.Type.IsString).ToHashSet();
    var holes = Holes(function.Name, statements);
    foreach (var statement in statements) {
      switch (statement) {
        case IrDeclare declaration:
          Give(declaration.Initializer, this.Of(function.Name, declaration.Local));
          break;
        case IrAssign assignment:
          Give(assignment.Value, this.Of(function.Name, assignment.Local));
          break;
        case IrGlobalAssign assignment:
          Give(assignment.Value, Of(assignment.Global));
          break;
        case IrRefStore store:
          Give(store.Value, this.Of(function.Name, store.Reference));
          break;
        case IrFieldStore store when IsPlace(store.Field, store.Target.Type):
          Give(store.Value, Of(store.Field));
          break;
        case IrStore store when this.StoredIn(function.Name, store.Array) is { } stored:
          Give(store.Value, stored);
          break;
        // The sequence may go through the rows of an array, or through what a generator gives.
        case IrForEachSequence { Element: { Type.IsArray: true } element }:
          values.Add((RowsOf(element.Type), this.Of(function.Name, element)));
          values.Add((YieldedOf(element.Type), this.Of(function.Name, element)));
          break;
        case IrYield { Value: { Type.IsArray: true } yielded }:
          Give(yielded, YieldedOf(yielded.Type));
          break;
        case IrForEachCollection { Collection: var held } loop when this.HeldIn(function.Name, held) is { } arrays:
          if ((held.Type.IsList ? loop.Element : loop.Value) is { } holds)
            values.Add((arrays, this.Of(function.Name, holds)));

          break;
        case IrReturn result when closure is null:
          Give(result.Value, this.ResultOf(function.Name));
          break;
        case IrReturn result:
          Give(result.Value, Of(closure!.Type, Result));
          break;
      }

      foreach (var node in IrTree.Expressions(statement).SelectMany(Shallow))
        switch (node) {
          case IrIsNull { Value: var tested } when IsTracked(tested.Type):
            this.Test(function.Name, tested, elements);
            break;
          case IrReferenceEquals { Left: var left, Right: var right } when IsTracked(left.Type) && (left is IrNull || right is IrNull):
            this.Test(function.Name, left is IrNull ? right : left, elements);
            break;
          case IrBind bind:
            Give(bind.Value, this.Of(function.Name, bind.Local));
            break;
          case IrCall call:
            Arguments(call.Function, call.Arguments, 0);
            break;
          case IrNew creation:
            Arguments(creation.Constructor.Function, creation.Arguments, 1);
            break;
          case IrMethodCall call:
            Arguments(call.Method.Function, call.Arguments, call.Target is null ? 0 : 1);
            break;
          case IrIntrinsic made:
            this.GiveElements(function.Name, made, given);
            break;
          case IrCollection operation when !holes.Contains(operation):
            this.GiveHeld(function.Name, operation, given, values);
            break;
          case IrVariantOf { Tag: IrVariantTag.String, Value: var text }:
            Give(text, _texts);
            break;
          case IrLambda lambda:
            Value(lambda.Type, lambda.Parameters, parameter => this.Of(function.Name, parameter));
            this.Collect(function, lambda.Body, lambda, given, values);
            break;
          case IrFunctionRef reference:
            Named(reference.Type, reference.Function, 0);
            break;
          case IrBoundMethod bound:
            Named(bound.Type, bound.Method.Function, bound.Receiver is null ? 0 : 1);
            break;
          case IrInvoke invoke:
            foreach (var (argument, index) in invoke.Arguments.Select((argument, index) => (argument, index)))
              Give(argument, Of(invoke.Callee.Type, index));

            break;
        }
    }
  }

  /// <summary>Gives the elements of an array of strings or of arrays written out to the elements of its class.</summary>
  private void GiveElements(string function, IrIntrinsic made, List<(string, IrExpr, Fact)> given) {
    if (made.Op == IrIntrinsicOp.ArrayOf && this.StoredIn(function, made) is { } elements)
      given.AddRange(made.Arguments.Select(argument => (function, argument, elements)));
  }

  /// <summary>
  /// The additions of <c>null</c> that only make a list longer by places the module has yet to store into (#4528), as a new
  /// array has them: those of the function the JavaScript frontend writes for <c>new Array(n)</c>, whose loop may be
  /// unrolled, and that of the loop in front of a store behind the end of a list.
  /// </summary>
  private static HashSet<IrExpr> Holes(string function, IEnumerable<IrStmt> statements) {
    var added = function.StartsWith("$nulls", StringComparison.Ordinal) ? statements : statements.OfType<IrWhile>().Where(IsPadding).Select(loop => loop.Body.Statements[0]);
    return new(added.OfType<IrExprStmt>().Select(statement => statement.Expression).Where(IsNullAdded), ReferenceEqualityComparer.Instance);
  }

  private static bool IsNullAdded(IrExpr expression) => expression is IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [_, IrNull] };

  /// <summary>Whether a loop does nothing but add to the list whose length it asks for.</summary>
  private static bool IsPadding(IrWhile loop) => loop is {
    Condition: IrBinary { Op: IrBinaryOp.Less, Left: IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var counted] } },
    Body.Statements: [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var list, _] } }]
  } && counted == list;

  /// <summary>Gives what an operation puts into a list or a map of arrays to the arrays it holds, and what a copy takes out of it to the rows of the copy (#4528).</summary>
  private void GiveHeld(string function, IrCollection operation, List<(string, IrExpr, Fact)> given, HashSet<(Fact, Fact)> values) {
    var makes = IrCollections.Constructs(operation.Op);
    if ((makes ? operation : operation.Arguments[0]) is var collection && this.HeldIn(function, collection) is not { } held)
      return;

    var arrays = collection.Type.Element!;
    if (operation.Op == IrCollectionOp.ListFromArray)
      values.Add((RowsOf(arrays), held));
    else if (operation.Op == IrCollectionOp.ListCopyToArray)
      values.Add((held, RowsOf(arrays)));
    else if (operation.Op is IrCollectionOp.ListOf or IrCollectionOp.ListSet or IrCollectionOp.ListAdd or IrCollectionOp.ListInsert or IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd)
      given.AddRange(operation.Arguments.Skip(makes ? 0 : 1).Where(argument => argument.Type.IsArray).Select(argument => (function, argument, held)));
  }

  private void Test(string function, IrExpr tested, HashSet<IrLocal> elements) {
    if (!(tested is IrLocalRef { Local: var local } && elements.Contains(local)) && this.PlaceOf(function, tested) is { } place && place != _texts)
      this._facts.Add(place);

    if (tested is IrBind bind)
      this.Test(function, bind.Value, elements);
  }

  /// <summary>The nodes of an expression without those of the bodies of its lambdas.</summary>
  private static IEnumerable<IrExpr> Shallow(IrExpr expression) => IrTree.Operands(expression).SelectMany(Shallow).Prepend(expression);

}
