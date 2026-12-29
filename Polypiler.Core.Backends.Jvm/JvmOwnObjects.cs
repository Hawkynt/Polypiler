using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The classes of which the module only ever sees objects it has made itself (#4244): <c>findMatch</c> gives a new
/// <c>Match</c>, and the caller reads its <c>length</c>. The fields are public, but Java code gets hold of such an object
/// only when the module is done with it: none is kept in a field, a global or an array, and no function others call takes one.
/// So every value the module reads there is one it has stored.
/// </summary>
internal sealed class JvmOwnObjects {

  private readonly IrModule _module;
  private readonly HashSet<IrTypeDeclaration> _classes = new(ReferenceEqualityComparer.Instance);

  /// <summary>Looks at the classes of a module with a <c>double</c> in a field.</summary>
  /// <param name="module">The module, with the copies of its functions.</param>
  public JvmOwnObjects(IrModule module) {
    this._module = module;
    var classes = module.Types.OfType<IrClassType>().ToList();
    var bases = classes.Select(type => type.Base).OfType<IrClassType>().ToHashSet<IrTypeDeclaration>(ReferenceEqualityComparer.Instance);
    this._classes.UnionWith(classes.Where(type => type is { IsRecord: false, IsShape: false, IsLibrary: false, IsAbstract: false, Builtin: null, Origin: null, Base: null, Interfaces.Count: 0, Properties.Count: 0 }
      && !bases.Contains(type) && type.Fields.Any(field => field.Type == IrType.F64)));
    if (this._classes.Count > 0)
      this.Declared();
    if (this._classes.Count > 0)
      this.Used();
  }

  /// <summary>Whether a type is such a class.</summary>
  public bool Contains(IrTypeDeclaration type) => this._classes.Contains(type);

  /// <summary>What <see cref="FloatCounters"/> has to know of these objects.</summary>
  public FloatCounters.OwnObjects Facts() => this._classes.Count == 0 ? FloatCounters.OwnObjects.None
    : new(this._classes.Cast<IrClassType>().SelectMany(type => type.Constructors).ToDictionary(constructor => constructor.Function, constructor => HandedOn(this._module.Functions.Single(function => function.Name == constructor.Function)), StringComparer.Ordinal), this.Outside());

  // Where an object can be.

  /// <summary>Takes out the classes a declaration names where the object outlives a call, or comes from others.</summary>
  private void Declared() {
    var constructors = this._module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    var methods = this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Select(method => method.Function).ToHashSet(StringComparer.Ordinal);
    var types = this._module.Types.SelectMany(type => type.Fields).Select(field => field.Type)
      .Concat(this._module.Types.OfType<IrClassType>().SelectMany(type => type.Properties.Select(property => property.Type).Concat(type.StaticFields.Select(field => field.Type))))
      .Concat(this._module.Types.OfType<IrInterfaceType>().SelectMany(type => type.Properties).Select(property => property.Type))
      .Concat(this._module.Globals.Select(global => global.Type))
      .Concat(this._module.Functions.SelectMany(function => constructors.Contains(function.Name) ? function.Parameters.Skip(1) : function.IsPublic || methods.Contains(function.Name) ? function.Parameters : []).Select(parameter => parameter.Type));
    foreach (var type in types)
      this.Leaves(type);
  }

  /// <summary>Takes out the classes of which an expression or a statement does something else with an object than to make, name, read, write or return it.</summary>
  private void Used() {
    foreach (var node in this._module.Globals.Select(global => global.Initializer).OfType<IrExpr>().Concat(this._module.Functions.SelectMany(function => function.Defaults)).SelectMany(IrTree.Nodes))
      this.Leaves(node.Type);
    foreach (var function in this._module.Functions) {
      foreach (var node in IrTree.Nodes(function.Body)) {
        if (function.IsAsync || function.ReturnType.IsLazySequence || node is not (IrNew or IrLocalRef or IrNull or IrConditional or IrBind or IrCall or IrMethodCall { Method.IsStatic: true }) || node.Type.ClassType is null)
          this.Leaves(node.Type);
        if (node is not (IrFieldLoad or IrIsNull or IrReferenceEquals or IrConditional or IrBind or IrCall))
          this.Leave(IrTree.Operands(node));
        if (node is IrLambda lambda)
          this.Leave(IrTree.Nodes(lambda.Body));
      }

      foreach (var statement in JvmWordWalk.Statements(function.Body))
        if (statement is not (IrDeclare or IrAssign or IrReturn or IrExprStmt))
          this.Leave(statement is IrFieldStore store ? [store.Value] : IrTree.Expressions(statement));
    }

    // Others make objects too: a constructor that reads what they gave it, or hands the object on, would read their numbers.
    foreach (var type in this._classes.Cast<IrClassType>().ToList())
      if (type.Constructors.Any(constructor => !OnlyWrites(this._module.Functions.Single(function => function.Name == constructor.Function))))
        this._classes.Remove(type);
  }

  private static bool OnlyWrites(IrFunction constructor) {
    var made = constructor.Parameters[0];
    return IrTree.Nodes(constructor.Body).OfType<IrLocalRef>().Count(reference => reference.Local == made)
      == JvmWordWalk.Statements(constructor.Body).OfType<IrFieldStore>().Count(store => store.Target is IrLocalRef target && target.Local == made);
  }

  private void Leave(IEnumerable<IrExpr> expressions) {
    foreach (var expression in expressions)
      this.Leaves(expression.Type);
  }

  /// <summary>Takes out every class a type names.</summary>
  private void Leaves(IrType type) {
    if (type.Declaration is { } declaration)
      this._classes.Remove(declaration);
    foreach (var part in new[] { type.Element, type.Key, type.Underlying, type.Signature?.Result }.OfType<IrType>().Concat(type.Signature?.Parameters ?? []).Concat(type.UnionType?.Members ?? []))
      this.Leaves(part);
  }

  // What the fields hold.

  /// <summary>The fields a constructor gives an argument nothing in it changes.</summary>
  private static IReadOnlyList<(string Field, int Argument)> HandedOn(IrFunction constructor) {
    var written = JvmWordWalk.Written([constructor.Body]);
    var references = IrTree.Nodes(constructor.Body).OfType<IrRef>().Select(reference => reference.Place).OfType<IrLocalRef>().Select(place => place.Local);
    var arguments = constructor.Parameters.Skip(1).Select((parameter, index) => (parameter, index)).Where(pair => !pair.parameter.IsReference && !written.Contains(pair.parameter)).ToList();
    arguments.RemoveAll(pair => references.Contains(pair.parameter));
    return [.. JvmWordWalk.Statements(constructor.Body).OfType<IrFieldStore>()
      .SelectMany(store => arguments.Where(pair => store.Value is IrLocalRef value && value.Local == pair.parameter).Select(pair => (store.Field.Name, pair.index)))];
  }

  /// <summary>
  /// The functions the module never calls that make such objects only to return them: Java code may call <c>findMatch</c>
  /// with a fraction, but the match is then its own. The module calls the copy (#4225).
  /// </summary>
  private HashSet<string> Outside() {
    var methods = this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).ToDictionary(method => method.Function, StringComparer.Ordinal);
    var nodes = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(this._module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).ToList();
    var called = nodes.Select(node => node switch { IrCall call => call.Function, IrFunctionRef reference => reference.Function, _ => null }).OfType<string>()
      .Concat(this._module.Implementations.Select(implementation => implementation.Function)).ToHashSet(StringComparer.Ordinal);
    // A call may select an override: the name says enough.
    var selected = nodes.Select(node => node switch { IrMethodCall call => call.Method.Name, IrBoundMethod bound => bound.Method.Name, _ => null }).OfType<string>().ToHashSet(StringComparer.Ordinal);
    return this._module.Functions.Where(function => !called.Contains(function.Name) && function.Name != this._module.Initializer
      && (methods.TryGetValue(function.Name, out var method) ? method.Kind == IrMethodKind.Method && !selected.Contains(method.Name) : function.IsPublic)
      && this.OnlyReturns(function)).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
  }

  private bool OnlyReturns(IrFunction function) {
    var returned = JvmWordWalk.Statements(function.Body).OfType<IrReturn>().Select(statement => statement.Value).OfType<IrExpr>().Where(this.IsOwn).Sum(Chosen);
    return returned > 0 && returned == IrTree.Nodes(function.Body).Count(this.IsOwn);
  }

  /// <summary>The nodes that make an object or choose one of several made, from the one that is returned on.</summary>
  private static int Chosen(IrExpr value) => value switch {
    IrNew => 1,
    IrConditional choice => 1 + Chosen(choice.WhenTrue) + Chosen(choice.WhenFalse),
    _ => 0
  };

  private bool IsOwn(IrExpr node) => node.Type.Declaration is { } type && this._classes.Contains(type);

}
