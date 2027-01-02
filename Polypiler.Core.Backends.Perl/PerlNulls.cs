using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

/// <summary>
/// The arrays and strings of a module that may be null (#4339, #4391): what holds a <c>null</c> of the module, or a value that may be
/// null, followed through variables, parameters, results, fields and elements to the fixed point. A field no constructor of its class
/// stores starts as null, and so do the rows of a new array of arrays. A parameter of an exported
/// function is null only where the module passes null or tests it, as in the other backends. The facts hold for a whole function: a
/// test in front of a use does not take them back.
/// </summary>
internal sealed class PerlNulls {

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly ILookup<string, IrFunction> _methods;
  private readonly HashSet<(string Function, IrLocal Local)> _locals = [];
  private readonly HashSet<(string Function, IrLocal Local)> _tested = [];
  private readonly HashSet<IrField> _testedFields = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<string> _results = new(StringComparer.Ordinal);
  private readonly HashSet<IrField> _fields = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<string> _globals = new(StringComparer.Ordinal);

  /// <summary>The types of which an array, a collection, a generator, a union or a variant holds a null.</summary>
  private readonly HashSet<IrType> _elements = [];

  /// <summary>Whether a function value gives a null, and whether one is given a null.</summary>
  private bool _valuesGive, _valuesTake;

  private bool _changed;

  /// <summary>Follows the nulls of a module.</summary>
  /// <param name="module">The module as the backend writes it.</param>
  public PerlNulls(IrModule module) {
    this._functions = module.Functions.GroupBy(function => function.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    this._methods = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods)
      .SelectMany(method => method.Implements.Select(implemented => implemented.Name).Append(method.Name).Distinct().Select(name => (name, method.Function)))
      .Where(entry => this._functions.ContainsKey(entry.Function))
      .ToLookup(entry => entry.name, entry => this._functions[entry.Function], StringComparer.Ordinal);

    foreach (var type in module.Types.OfType<IrClassType>().Where(type => !IrExceptionClass.IsException(type)))
      this.StartFields(type);
    foreach (var global in module.Globals.Where(global => Follows(global.Type) && global.Initializer is null or IrNull))
      this._globals.Add(global.Name);

    var bodies = module.Functions.Select(function => (function.Name, Statements: IrClosures.Within(function.Body).ToList(), Nodes: IrTree.Nodes(function.Body).ToList())).ToList();
    foreach (var (name, _, nodes) in bodies)
      foreach (var node in nodes)
        this.Test(name, node);

    do {
      this._changed = false;
      foreach (var (name, statements, nodes) in bodies) {
        foreach (var statement in statements)
          this.Follow(name, statement);
        foreach (var node in nodes)
          this.Follow(name, node);
      }
    } while (this._changed);
  }

  /// <summary>Whether a value of a function may be null where the module runs as it is written.</summary>
  /// <param name="function">The function the value stands in; <see langword="null"/> for the first value of a global.</param>
  /// <param name="value">The value.</param>
  /// <returns><see langword="true"/> for an array or a string a null may reach.</returns>
  public bool MayBeNull(IrFunction? function, IrExpr value) => this.MayBeNull(function?.Name ?? "", value);

  /// <summary>Whether a string is compared as one that may be null: where a null may reach it, or the module asks it for null.</summary>
  /// <param name="function">The function the value stands in.</param>
  /// <param name="value">The string.</param>
  /// <returns><see langword="true"/> where <c>eq</c> alone would take a null for the empty text.</returns>
  public bool IsComparedAsNull(IrFunction? function, IrExpr value) => this.MayBeNull(function, value) || value switch {
    IrLocalRef { Local: var local } => this._tested.Contains((function?.Name ?? "", local)),
    IrFieldLoad load => this._testedFields.Contains(load.Field),
    _ => false
  };

  private static bool Follows(IrType type) => type.IsArray || type.IsString;

  private bool MayBeNull(string function, IrExpr value) => Follows(value.Type) && value switch {
    IrNull => true,
    IrLocalRef reference => this._locals.Contains((function, reference.Local)),
    IrBind bind => this._locals.Contains((function, bind.Local)),
    // What another function stored in a reference or in a task is not followed.
    IrRefLoad or IrAwait => true,
    IrGlobalRef read => this._globals.Contains(read.Global.Name),
    IrFieldLoad load => this._fields.Contains(load.Field),
    IrArrayLoad { Array: not IrConstRef } load => this._elements.Contains(load.Type),
    // x == null ? t : x gives an x that is there.
    IrConditional { Condition: IrIsNull test } choice when Named(test.Value) is { } asked && Equals(asked, Named(choice.WhenFalse)) => this.MayBeNull(function, choice.WhenTrue),
    IrConditional choice => this.MayBeNull(function, choice.WhenTrue) || this.MayBeNull(function, choice.WhenFalse),
    IrCoalesce choice => this.MayBeNull(function, choice.Fallback),
    IrCall call => this._results.Contains(call.Function),
    IrMethodCall call => this.Called(call).Any(target => this._results.Contains(target.Name)),
    IrInvoke => this._valuesGive,
    IrCollection or IrUnionValue or IrVariantValue => this._elements.Contains(value.Type),
    _ => false
  };

  private static IrLocal? Named(IrExpr value) => value switch {
    IrBind bind => bind.Local,
    IrLocalRef reference => reference.Local,
    _ => null
  };

  /// <summary>The functions a method call may run: every method of its name where the object chooses.</summary>
  private IEnumerable<IrFunction> Called(IrMethodCall call)
    => call.Kind is IrMethodCallKind.Virtual or IrMethodCallKind.Interface ? this._methods[call.Method.Name]
      : this._functions.TryGetValue(call.Method.Function, out var target) ? [target] : [];

  /// <summary>The fields of a class that no constructor of it stores.</summary>
  private void StartFields(IrClassType type) {
    var stored = type.Constructors.Select(constructor => this._functions.GetValueOrDefault(constructor.Function)).OfType<IrFunction>()
      .SelectMany(constructor => IrClosures.Within(constructor.Body)).OfType<IrFieldStore>().Select(store => store.Field).ToHashSet<IrField>(ReferenceEqualityComparer.Instance);
    this._fields.UnionWith(type.Fields.Where(field => Follows(field.Type) && !stored.Contains(field)));
  }

  /// <summary>Notes what a test for null names.</summary>
  private void Test(string function, IrExpr node) {
    var tested = node switch {
      IrIsNull test => test.Value,
      IrReferenceEquals { Left: IrNull } equality => equality.Right,
      IrReferenceEquals { Right: IrNull } equality => equality.Left,
      _ => null
    };
    if (tested is IrLocalRef { Local: var local })
      this._tested.Add((function, local));
    else if (tested is IrBind { Local: var bound })
      this._tested.Add((function, bound));
    else if (tested is IrFieldLoad load)
      this._testedFields.Add(load.Field);
  }

  private void Follow(string function, IrStmt statement) {
    switch (statement) {
      case IrDeclare { Initializer: { } value } declare:
        this.Give(function, declare.Local, function, value);
        break;
      case IrAssign assign:
        this.Give(function, assign.Local, function, assign.Value);
        break;
      case IrGlobalAssign assign when this.MayBeNull(function, assign.Value):
        this.Note(this._globals.Add(assign.Global.Name));
        break;
      case IrFieldStore store when this.MayBeNull(function, store.Value):
        this.Note(this._fields.Add(store.Field));
        break;
      case IrStore store when this.MayBeNull(function, store.Value):
        this.Note(this._elements.Add(store.Value.Type));
        break;
      case IrReturn { Value: { } value } when this.MayBeNull(function, value):
        // A lambda's return stands among the statements of the function that holds it: both are taken to give the null.
        this.Note(this._results.Add(function));
        break;
      case IrForEachCollection each:
        foreach (var held in new[] { each.Element, each.Value })
          if (held is not null && this._elements.Contains(held.Type))
            this.Note(this._locals.Add((function, held)));
        break;
      case IrForEachSequence { Element: var element } when this._elements.Contains(element.Type):
        this.Note(this._locals.Add((function, element)));
        break;
      case IrYield { Value: var value } when this.MayBeNull(function, value):
        this.Note(this._elements.Add(value.Type));
        break;
    }
  }

  private void Follow(string function, IrExpr node) {
    switch (node) {
      case IrBind bind:
        this.Give(function, bind.Local, function, bind.Value);
        break;
      case IrRef { Place: var place } when Follows(place.Type):
        // What the function it is passed to stores there is not followed.
        this.Note(place switch {
          IrLocalRef { Local: var local } => this._locals.Add((function, local)),
          IrGlobalRef { Global: var global } => this._globals.Add(global.Name),
          IrFieldLoad { Field: var field } => this._fields.Add(field),
          _ => this._elements.Add(place.Type)
        });
        break;
      case IrCall call when this._functions.TryGetValue(call.Function, out var target):
        this.Pass(function, call.Arguments, target, 0);
        break;
      case IrNew made when this._functions.TryGetValue(made.Constructor.Function, out var constructor):
        this.Pass(function, made.Arguments, constructor, constructor.Parameters.Count - made.Arguments.Count);
        break;
      case IrMethodCall call:
        foreach (var target in this.Called(call))
          this.Pass(function, call.Arguments, target, target.Parameters.Count - call.Arguments.Count);
        break;
      case IrInvoke invoke when invoke.Arguments.Any(argument => this.MayBeNull(function, argument)):
        this.Note(!this._valuesTake);
        this._valuesTake = true;
        break;
      case IrLambda lambda:
        if (this._valuesTake)
          this.Take(function, lambda.Parameters);
        if (this._results.Contains(function))
          this.GiveByValue();
        break;
      case IrFunctionRef { Function: var name } when this._functions.TryGetValue(name, out var referred):
        this.Refer(referred);
        break;
      case IrBoundMethod { Method: var method }:
        foreach (var bound in this._methods[method.Name])
          this.Refer(bound);
        break;
      case IrStructNew made:
        foreach (var (field, argument) in made.Type.StructType!.Fields.Zip(made.Arguments))
          if (this.MayBeNull(function, argument))
            this.Note(this._fields.Add(field));
        break;
      case IrUnionOf made when this.MayBeNull(function, made.Value):
        this.Note(this._elements.Add(made.Value.Type));
        break;
      case IrVariantOf { Value: { } value } when this.MayBeNull(function, value):
        this.Note(this._elements.Add(value.Type));
        break;
      case IrNewArray { Type.Element: { IsArray: true } row }:
        this.Note(this._elements.Add(row));
        break;
      case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ArrayFill } made:
        this.Hold(function, made.Arguments);
        break;
      case IrCollection { Op: not IrCollectionOp.ListContains and not IrCollectionOp.ListIndexOfEquals } kept:
        this.Hold(function, kept.Arguments);
        break;
    }
  }

  private void Note(bool isNew) => this._changed |= isNew;

  private void Give(string owner, IrLocal local, string function, IrExpr value) {
    if (this.MayBeNull(function, value))
      this.Note(this._locals.Add((owner, local)));
  }

  private void Pass(string function, IReadOnlyList<IrExpr> arguments, IrFunction target, int first) {
    for (var at = 0; at < arguments.Count; ++at)
      this.Give(target.Name, target.Parameters[first + at], function, arguments[at]);
  }

  private void Take(string function, IEnumerable<IrLocal> parameters) {
    foreach (var parameter in parameters.Where(parameter => Follows(parameter.Type)))
      this.Note(this._locals.Add((function, parameter)));
  }

  /// <summary>A function used as a value is given what any function value is given, and gives what it returns.</summary>
  private void Refer(IrFunction function) {
    if (this._valuesTake)
      this.Take(function.Name, function.Parameters);
    if (this._results.Contains(function.Name))
      this.GiveByValue();
  }

  private void GiveByValue() {
    this.Note(!this._valuesGive);
    this._valuesGive = true;
  }

  /// <summary>An array or a collection holds its operands.</summary>
  private void Hold(string function, IReadOnlyList<IrExpr> values) {
    foreach (var value in values.Where(value => this.MayBeNull(function, value)))
      this.Note(this._elements.Add(value.Type));
  }

}
