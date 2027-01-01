using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The objects C++ keeps in the frames of their functions: a variable given a new object once, of which nothing but the
/// members are used, holds the object itself, <c>BitReader reader(data, 4)</c>, and asks for no memory. A parameter of a
/// function only the module calls is a reference to such an object, <c>BitReader&amp; reader</c>, where every call passes
/// one or the object of the method that calls. What would need a pointer that owns the object keeps it in a
/// <c>std::shared_ptr</c>: a copy of the reference, a test, a cast, a closure that captures it, and a method of its class
/// that hands its object on. A function that may call itself keeps its objects on the heap, as do objects that take more
/// than <see cref="MaxFrameBytes"/> in one function.
/// </summary>
internal sealed class CppFrameObjects {

  /// <summary>The most bytes the objects of one function take, as its arrays do.</summary>
  public const int MaxFrameBytes = CppFrameArrays.MaxFrameBytes;

  /// <summary>The bytes of an object without fields: its table of methods and the reference <c>std::enable_shared_from_this</c> has to it.</summary>
  public const int ObjectBytes = 24;

  /// <summary>The most bytes a field takes: a <c>std::optional</c> of a <c>std::string</c> or of a function value.</summary>
  public const int FieldBytes = 40;

  /// <summary>A variable or a parameter, by its function.</summary>
  private readonly record struct Place(string Function, IrLocal Local);

  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>The parameters that are the objects of the methods and constructors.</summary>
  private readonly HashSet<Place> _selves = [];

  /// <summary>The places that hold an object, or a reference to one, as long as none of them is found to need a pointer.</summary>
  private readonly HashSet<Place> _held = [];

  /// <summary>The places something else than a member is read of.</summary>
  private readonly HashSet<Place> _left = [];

  /// <summary>The places passed to a parameter; <see langword="null"/> stands for any other argument.</summary>
  private readonly Dictionary<Place, List<Place?>> _passed = [];

  /// <summary>The parameters a place is passed to.</summary>
  private readonly Dictionary<Place, List<Place>> _takers = [];

  /// <summary>The constructors of the classes made in two steps.</summary>
  private readonly IReadOnlySet<string> _steps;

  /// <summary>Finds the objects of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="steps">The constructors of the classes made in two steps, which a pointer has to own.</param>
  public CppFrameObjects(IrModule module, IReadOnlySet<string> steps) {
    this._steps = steps;
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    foreach (var member in module.Types.OfType<IrClassType>().SelectMany(Members))
      this._selves.Add(this.SelfOf(member));
    foreach (var (name, function) in CppWordFacts.Internal(module, withLibrary: true))
      if (!IsResumed(function))
        foreach (var parameter in function.Parameters.Where(parameter => !parameter.IsReference && IsObject(parameter.Type)).Select(parameter => new Place(name, parameter)).Where(place => !this._selves.Contains(place)))
          this._passed[parameter] = [];

    foreach (var function in module.Functions)
      this.Collect(function);

    var calls = new CppCalledWrites(module);
    foreach (var function in module.Functions)
      this.Hold(function, calls);
    this._held.UnionWith(this._passed.Where(pair => pair.Value.Count > 0).Select(pair => pair.Key));
    this._held.ExceptWith(this._left);
    while (this.Settle()) { }
  }

  /// <summary>Whether a variable is an object itself, or a parameter a reference to one.</summary>
  /// <param name="function">The function.</param>
  /// <param name="local">The variable or parameter.</param>
  public bool Holds(string function, IrLocal local) => this._held.Contains(new(function, local));

  private static bool IsObject(IrType type) => type.ClassType is { } own && !IrExceptionClass.IsException(own);

  private static bool IsResumed(IrFunction function) => function.IsAsync || IrSequences.IsIterator(function);

  /// <summary>The constructors and the methods of a class that have an object.</summary>
  private static IEnumerable<string> Members(IrClassType type) => type.Constructors.Select(constructor => constructor.Function)
    .Concat(type.Methods.Where(method => !method.IsStatic && method.Dispatch != IrDispatch.Abstract).Select(method => method.Function));

  private Place SelfOf(string member) => new(member, this._functions[member].Parameters[0]);

  /// <summary>Whether a statement declares a variable with a new object of its own class, which no pointer has to own yet.</summary>
  private bool IsNew(IrDeclare declare) => declare is { Local: { IsReference: false, Type: var type }, Initializer: IrNew made } && IsObject(type) && ReferenceEquals(type.ClassType, made.Type.ClassType)
    && !this._steps.Contains(made.Constructor.Function);

  private static IEnumerable<IrStmt> Statements(IrBlock block) => block.Statements.SelectMany(statement => IrTree.Blocks(statement).SelectMany(Statements).Prepend(statement));

  /// <summary>Looks at every use of the places of a function.</summary>
  private void Collect(IrFunction function) {
    foreach (var captured in CppInPlace.Captured(function.Body).Where(local => !this._selves.Contains(new(function.Name, local))))
      this.Leave(function.Name, captured);
    this.Block(function.Name, function.Body, false);
  }

  private void Leave(string function, IrLocal? local) {
    if (local is not null)
      this._left.Add(new(function, local));
  }

  private void Block(string function, IrBlock block, bool isInLambda) {
    foreach (var statement in block.Statements) {
      // Variables of one name and type in scopes side by side are one place.
      foreach (var local in Given(statement).Where(_ => statement is not IrDeclare declare || isInLambda || !this.IsNew(declare)))
        this.Leave(function, local);
      if (statement is IrFieldStore store) {
        this.Object(function, store.Target);
        this.Value(function, store.Value);
      } else
        foreach (var expression in IrTree.Expressions(statement))
          this.Value(function, expression);
      foreach (var inner in IrTree.Blocks(statement))
        this.Block(function, inner, isInLambda);
    }
  }

  /// <summary>The variables a statement gives a value.</summary>
  private static IEnumerable<IrLocal?> Given(IrStmt statement) => statement switch {
    IrDeclare declare => [declare.Local],
    IrAssign assign => [assign.Local],
    IrForEachCollection loop => [loop.Element, loop.Value],
    IrForEachSequence loop => [loop.Element],
    IrUsing scope => [scope.Resource],
    _ => []
  };

  /// <summary>Looks at an object in front of its member, which a place may be.</summary>
  private void Object(string function, IrExpr target) {
    if (target is not IrLocalRef)
      this.Value(function, target);
  }

  private void Value(string function, IrExpr expression) {
    switch (expression) {
      case IrLocalRef { Local: var local }:
        this.Leave(function, local);
        return;
      case IrFieldLoad { Target: var target }:
        this.Object(function, target);
        return;
      case IrMethodCall call:
        if (call.Target is { } called)
          this.Object(function, called);
        this.Arguments(function, CppWordFacts.Callee(call), call.Target is null ? 0 : 1, call.Arguments);
        return;
      case IrCall call:
        this.Arguments(function, call.Function, 0, call.Arguments);
        return;
      case IrLambda lambda:
        foreach (var parameter in lambda.Parameters)
          this.Leave(function, parameter);
        this.Block(function, lambda.Body, true);
        return;
      case IrBind bind:
        this.Leave(function, bind.Local);
        break;
    }

    foreach (var operand in IrTree.Operands(expression))
      this.Value(function, operand);
  }

  /// <summary>Looks at the arguments of a call: a place a parameter may refer to is one as long as the parameter does.</summary>
  private void Arguments(string function, string? called, int first, IReadOnlyList<IrExpr> arguments) {
    var parameters = called is not null && this._functions.TryGetValue(called, out var target) ? target.Parameters : [];
    for (var index = 0; index < arguments.Count; ++index) {
      var place = arguments[index] is IrLocalRef { Local: var local } ? new Place(function, local) : (Place?)null;
      var taker = index + first < parameters.Count ? new Place(called!, parameters[index + first]) : (Place?)null;
      if (taker is { } parameter && this._passed.TryGetValue(parameter, out var passed)) {
        passed.Add(place);
        if (place is { } from)
          (this._takers.TryGetValue(from, out var takers) ? takers : this._takers[from] = []).Add(parameter);
      } else if (place is { } left && !(this.IsSelf(place) && this.IsSelf(taker)))
        this._left.Add(left);
      if (place is null)
        this.Value(function, arguments[index]);
    }
  }

  /// <summary>Whether a place is the object of a method or constructor; one that is passed to another one, as to the constructor of the base class, stays what it is.</summary>
  private bool IsSelf(Place? place) => place is { } self && this._selves.Contains(self);

  /// <summary>Takes the new objects of a function that fit into its frame.</summary>
  private void Hold(IrFunction function, CppCalledWrites calls) {
    var news = Statements(function.Body).OfType<IrDeclare>().Select(declare => declare.Local).Where(local => IsObject(local.Type) && !this._left.Contains(new(function.Name, local))).ToList();
    if (news.Count == 0 || IsResumed(function) || calls.MayRunAgain(function))
      return;

    var free = MaxFrameBytes;
    foreach (var local in news) {
      var size = ObjectBytes + local.Type.ClassType!.AllFields.Count * FieldBytes;
      if (size > free)
        continue;

      free -= size;
      this._held.Add(new(function.Name, local));
    }
  }

  /// <summary>Gives up the places that do not hold together with the others; whether there was one.</summary>
  private bool Settle() {
    var left = this._held.Where(place => this.NeedsPointer(place)).ToList();
    this._held.ExceptWith(left);
    return left.Count > 0;
  }

  /// <summary>Whether a place is passed to a parameter that is a pointer, is a parameter given one, or holds an object whose methods hand it on.</summary>
  private bool NeedsPointer(Place place) => this.IsPassedAsPointer(place)
    || (this._passed.TryGetValue(place, out var given)
      ? given.Any(argument => argument is not { } from || !(this._selves.Contains(from) || this._held.Contains(from)))
      : place.Local.Type.ClassType!.Lineage.SelectMany(Members).Select(this.SelfOf).Any(self => this._left.Contains(self) || this.IsPassedAsPointer(self)));

  private bool IsPassedAsPointer(Place place) => this._takers.TryGetValue(place, out var takers) && !takers.All(this._held.Contains);

}
