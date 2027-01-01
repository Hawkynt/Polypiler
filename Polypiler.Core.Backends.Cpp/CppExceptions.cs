using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What C++ makes of the exceptions of a module (#4095). C++ throws, keeps and copies an exception as a value, while the IR
/// refers to one object: a clause and a parameter name the object itself, by a C++ reference; every other place holds a copy,
/// so it may only be given an exception that is known to be of the class of the place, and of two names of one exception
/// neither may change it. What this cannot say is refused by name.
/// </summary>
internal sealed class CppExceptions {

  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>The classes by the functions of their constructors.</summary>
  private readonly Dictionary<string, IrClassType> _constructors = new(StringComparer.Ordinal);

  /// <summary>The classes that have one derived from them.</summary>
  private readonly HashSet<IrClassType> _bases = new(ReferenceEqualityComparer.Instance);

  private readonly HashSet<IrClassType> _plain = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrClassType> _asked = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<object> _rethrown = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrDeclare> _named = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<(string Function, IrLocal Caught)> _changed = [];
  private readonly List<(IrFunction? Function, string Construct)> _refusals = [];

  /// <summary>The functions that throw a copy of an exception which stays in reach.</summary>
  private readonly List<IrFunction> _survived = [];

  private IrFunction? _function;
  private IrLocal? _self;
  private bool _isInLambda;
  private bool _isTried;
  private int _loops;
  private int _at;

  /// <summary>The variables of the function that name an exception itself: its parameters and those of its clauses.</summary>
  private readonly HashSet<IrLocal> _views = [];

  /// <summary>The other names of what a parameter or the variable of a handler names, each with that variable.</summary>
  private readonly Dictionary<IrLocal, IrLocal> _others = [];

  /// <summary>The variables that are given a value behind their declaration, or that a closure keeps.</summary>
  private readonly HashSet<IrLocal> _moved = [];

  /// <summary>The variables that hold an exception of their own, by the loops around their declarations.</summary>
  private readonly Dictionary<IrLocal, int> _held = [];

  /// <summary>The variables that hold a copy of what another place holds.</summary>
  private readonly HashSet<IrLocal> _copies = [];

  /// <summary>Where a variable was first copied.</summary>
  private readonly Dictionary<IrLocal, int> _copied = [];

  /// <summary>Where a variable was last read.</summary>
  private readonly Dictionary<IrLocal, int> _read = [];

  /// <summary>Where a copy of what a variable names was thrown inside its function, and in how many loops.</summary>
  private readonly List<(IrLocal Local, int At, int Loops)> _thrown = [];

  /// <summary>Where a field of what a variable names is written, and in how many loops.</summary>
  private readonly List<(IrLocal Local, int At, int Loops)> _writes = [];

  /// <summary>Looks at the exceptions of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  public CppExceptions(IrModule module) {
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this.Classes = Ordered(module.Types.OfType<IrClassType>().Where(IsOwn).ToList());
    foreach (var type in this.Classes) {
      foreach (var constructor in type.Constructors)
        this._constructors[constructor.Function] = type;
      if (type.Base is { IsLibrary: false } above)
        this._bases.Add(above);
      if (this.PassesOn(type))
        this._plain.Add(type);
    }

    foreach (var type in this.Classes)
      this.Check(type);
    foreach (var type in module.Types.Where(type => type is not IrClassType declared || !IsOwn(declared)))
      if (Fields(type).Any(field => Holds(field.Type)))
        this.Refuse("a field that holds an exception");
    if (module.Globals.Any(global => Holds(global.Type)))
      this.Refuse("a variable of the module that holds an exception");

    foreach (var function in module.Functions)
      this.Check(function);
    if (this._changed.Count > 0)
      foreach (var function in this._survived)
        this._refusals.Add((function, "an exception that is thrown and kept where a handler changes it"));
  }

  /// <summary>The exception classes of the module, each behind its base class.</summary>
  public IReadOnlyList<IrClassType> Classes { get; }

  /// <summary>
  /// The library classes a clause, a test or a cast asks for and <c>std</c> has no class of its own for, in the order of the
  /// library (#4139): several of them are thrown as one class of <c>std</c>, or as one that is above another one's.
  /// </summary>
  public IEnumerable<IrClassType> Asked => IrExceptionClass.All.Where(this._asked.Contains);

  /// <summary>Whether a module names one of the two exceptions that are both <c>std::out_of_range</c>: a word outside of a list or a view is another one than a byte.</summary>
  /// <param name="module">The module.</param>
  public static bool TellsRangesApart(IrModule module) => new CppExceptions(module).Asked.Any(type => type == IrExceptionClass.IndexOutOfRangeException || type == IrExceptionClass.ArgumentOutOfRangeException);

  /// <summary>What C++ cannot say, each with the function it stands in.</summary>
  public IEnumerable<(IrFunction? Function, string Construct)> Refusals => this._refusals.Distinct();

  /// <summary>Whether a class adds nothing to its base class but its name: its constructors hand on their message or have none.</summary>
  public bool IsPlain(IrClassType type) => this._plain.Contains(type);

  /// <summary>Whether a call in a function is the one with which a class that is not <see cref="IsPlain"/> words its message.</summary>
  public bool MakesMessage(string function, IrCall call) => this._constructors.TryGetValue(function, out var type) && !this._plain.Contains(type)
    && (IsLibrary(call.Function) || this._constructors.TryGetValue(call.Function, out var called) && this._plain.Contains(called));

  /// <summary>Whether a throw throws the exception on that its handler has caught.</summary>
  /// <param name="node">An <see cref="IrThrow"/> or an <see cref="IrThrowExpression"/>.</param>
  public bool Rethrows(object node) => this._rethrown.Contains(node);

  /// <summary>Whether a variable is only another name of the exception a parameter or a handler names, a reference as they are.</summary>
  public bool IsName(IrDeclare declare) => this._named.Contains(declare);

  /// <summary>Whether a handler writes a field of the exception it has caught.</summary>
  public bool IsChanged(string function, IrLocal caught) => this._changed.Contains((function, caught));

  /// <summary>Whether the variable of a function is a reference to an exception, and no exception of its own.</summary>
  public static bool IsException(IrType type) => type.IsObject && type.ClassType is { } declared && IrExceptionClass.IsException(declared);

  /// <summary>The call of another constructor every constructor of an exception class begins with.</summary>
  /// <param name="constructor">The function of the constructor.</param>
  public static IrCall FirstCall(IrFunction constructor) => (IrCall)((IrExprStmt)constructor.Body.Statements[0]).Expression;

  /// <summary>The message a class of the module has where its constructor names none, as .NET words it.</summary>
  public static string DefaultMessage(IrClassType type) {
    var above = type.Lineage.First(other => other.IsLibrary);
    return IrExceptionClass.DefaultMessage(above == IrExceptionClass.Exception ? type : above);
  }

  /// <summary>Whether library classes below a class derive from other classes of <c>std</c> than it does.</summary>
  public static bool IsSplit(IrClassType type) => type == IrExceptionClass.ArithmeticException || type == IrExceptionClass.ArgumentException;

  /// <summary>The classes one of which every exception of a class has in C++.</summary>
  public static IReadOnlyList<IrClassType> Parts(IrClassType type) => type == IrExceptionClass.ArithmeticException
    ? [type, IrExceptionClass.DivideByZeroException, IrExceptionClass.OverflowException]
    : type == IrExceptionClass.ArgumentException ? [type, IrExceptionClass.ArgumentOutOfRangeException] : [type];

  /// <summary>Whether <c>std</c> has a class that holds the objects of a library class and no others.</summary>
  private static bool HasOwnClass(IrClassType type) => !type.IsLibrary || type == IrExceptionClass.Exception || type == IrExceptionClass.OverflowException
    || type == IrExceptionClass.DivideByZeroException || type == IrExceptionClass.InvalidCastException;

  /// <summary>Whether the module asks for a library class other than the one above them all, and so may tell one test that fails from another.</summary>
  public bool AsksForLibraryClass { get; private set; }

  /// <summary>The module asks whether an exception is of a class.</summary>
  private void Ask(IrClassType type) {
    this.AsksForLibraryClass |= type.IsLibrary && type != IrExceptionClass.Exception;
    this._asked.UnionWith(Parts(type).Where(part => !HasOwnClass(part)));
  }

  private static bool IsOwn(IrClassType type) => !type.IsLibrary && IrExceptionClass.IsException(type);

  /// <summary>Whether a value is an exception or a container of some.</summary>
  private static bool Holds(IrType type) => IsException(type) || type.Element is { } element && Holds(element) || type.Key is { } key && Holds(key);

  private static IReadOnlyList<IrField> Fields(IrTypeDeclaration type) => type switch {
    IrStructType record => record.Fields,
    IrClassType declared when !declared.IsLibrary => declared.Fields,
    _ => []
  };

  private static List<IrClassType> Ordered(List<IrClassType> classes) => [.. classes.OrderBy(type => type.Lineage.Count())];

  private void Refuse(string construct) => this._refusals.Add((this._function, construct));

  private bool PassesOn(IrClassType type) => type is { Fields.Count: 0, StaticFields.Count: 0, Methods.Count: 0, Interfaces.Count: 0 }
    && (type.Base!.IsLibrary || this._plain.Contains(type.Base))
    && type.Constructors.All(constructor => this._functions[constructor.Function] is { Body.Statements: [IrExprStmt { Expression: IrCall call }] } function
      && call.Arguments.Count == function.Parameters.Count && call.Arguments.Count <= 2
      && !type.Constructors.Any(own => own.Function == call.Function)
      && call.Arguments.Zip(function.Parameters).All(pair => pair.First is IrLocalRef read && read.Local == pair.Second));

  private void Check(IrClassType type) {
    this._function = null;
    if (type.Methods.Count > 0)
      this.Refuse("a method of an exception class");
    if (type.StaticFields.Count > 0)
      this.Refuse("a static field of an exception class");
    if (type.Interfaces.Count > 0)
      this.Refuse("an exception class with an interface");
    if (type.Fields.Any(field => CppForm.IsContainer(field.Type) || Holds(field.Type)))
      this.Refuse("an exception class with a field that is a container or an exception");
    if (type.Base == IrExceptionClass.InvalidCastException)
      this.Refuse("an exception class derived from InvalidCastException");
    foreach (var constructor in type.Constructors)
      this.CheckFirst(type, constructor);
  }

  private void CheckFirst(IrClassType type, IrConstructor constructor) {
    this._function = this._functions[constructor.Function];
    // The object of a class below has a message that names that class.
    if (this._bases.Contains(type) && !this._plain.Contains(type) && FirstCall(this._function) is { Arguments.Count: 1 } first && this.MakesMessage(constructor.Function, first)
        && type.Lineage.First(other => other.IsLibrary) == IrExceptionClass.Exception)
      this.Refuse("a constructor without a message of an exception class with one derived from it");
  }

  private static bool IsLibrary(string constructor) => IrExceptionClass.ConstructorOf(constructor) is not null;

  private void Check(IrFunction function) {
    this._function = function;
    this._views.Clear();
    this._others.Clear();
    this._moved.Clear();
    this._held.Clear();
    this._copies.Clear();
    this._copied.Clear();
    this._writes.Clear();
    this._read.Clear();
    this._thrown.Clear();
    (this._isInLambda, this._isTried, this._loops, this._at) = (false, false, 0, 0);
    this._self = this._constructors.ContainsKey(function.Name) ? function.Parameters[0] : null;
    this._views.UnionWith(function.Parameters.Where(parameter => IsException(parameter.Type)));
    if (function.Parameters.Any(parameter => Holds(parameter.Type) && !IsException(parameter.Type)) || Holds(function.ReturnType) && !IsException(function.ReturnType))
      this.Refuse("a container of exceptions");
    if (this._views.Any(parameter => parameter.IsReference))
      this.Refuse("an exception passed by reference");
    if (this._views.Count > 0 && (function.IsAsync || IrSequences.IsIterator(function)))
      this.Refuse("an exception passed to a function that runs later");

    var captured = CppInPlace.Captured(function.Body);
    this._moved.UnionWith(captured);
    this._moved.UnionWith(Statements(function.Body).OfType<IrAssign>().Select(assign => assign.Local));
    this.Walk(function.Body, null);

    if (captured.Any(local => this._views.Contains(local)))
      this.Refuse("a closure that keeps an exception");
    // The caller may look at what it has passed.
    if (this._thrown.Any(thrown => this._views.Contains(thrown.Local) || this._read[thrown.Local] > thrown.At || thrown.Loops > this._held.GetValueOrDefault(thrown.Local)))
      this._survived.Add(function);
    foreach (var (local, at, loops) in this._writes) {
      if (this._others.ContainsKey(local))
        this.Refuse("a write to an exception with two names");
      else if (function.Parameters.Contains(local))
        this.Refuse("a write to an exception that is a parameter");
      else if (this._copies.Contains(local) || this._copied.TryGetValue(local, out var first) && (first < at || loops > this._held.GetValueOrDefault(local)))
        this.Refuse("a write to an exception with two names");
      else if (this._views.Contains(local))
        this._changed.Add((function.Name, local));
    }
  }

  private void Walk(IrBlock block, IrLocal? caught) {
    foreach (var statement in block.Statements)
      this.Walk(statement, caught);
  }

  private void Walk(IrStmt statement, IrLocal? caught) {
    ++this._at;
    switch (statement) {
      case IrTry attempt: {
        var isTried = this._isTried;
        this._isTried = true;
        this.Walk(attempt.Body, caught);
        this._isTried = isTried || attempt.Finally is not null;
        foreach (var clause in attempt.Catches) {
          this.Ask(clause.Class);
          if (clause.Local is { } local)
            this._views.Add(local);
          if (clause.Filter is { } filter)
            this.Visit(filter, null);
          this.Walk(clause.Body, clause.Local);
        }

        this._isTried = isTried;
        if (attempt.Finally is { } final)
          this.Walk(final, null);
        break;
      }
      case IrDeclare { Initializer: { } first } declare when IsException(declare.Local.Type) && !this._moved.Contains(declare.Local) && Root(first) is { } root && root != this._self && this._views.Contains(root):
        this.Look(first, caught);
        this._named.Add(declare);
        this._views.Add(declare.Local);
        this._others[declare.Local] = this._others.GetValueOrDefault(root, root);
        break;
      case IrDeclare declare when IsException(declare.Local.Type):
        this._held[declare.Local] = this._loops;
        this.Give(declare.Local, declare.Initializer, caught);
        break;
      case IrAssign assign when IsException(assign.Local.Type):
        if (this._views.Contains(assign.Local))
          this.Refuse("another exception for a parameter or the variable of a handler");
        else
          this.Give(assign.Local, assign.Value, caught);
        break;
      case IrReturn { Value: { } returned } when IsException(returned.Type):
        if (this._isInLambda)
          this.Refuse("a closure that returns an exception");
        else
          this.Keep(returned, this._function!.ReturnType, caught);
        break;
      case IrThrow thrown:
        this.Throw(thrown, thrown.Exception, caught);
        break;
      case IrFieldStore store when IsException(store.Target.Type):
        this.Write(store.Target);
        this.Visit(store.Value, caught);
        break;
      default: {
        foreach (var expression in IrTree.Expressions(statement))
          this.Operand(expression, caught, statement is IrExprStmt && expression is IrNew or IrCall or IrMethodCall);
        var loops = this._loops;
        if (statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence)
          ++this._loops;
        foreach (var block in IrTree.Blocks(statement))
          this.Walk(block, caught);
        this._loops = loops;
        break;
      }
    }
  }

  /// <summary>Every statement of a function, those of its closures too.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock block) => CppInPlace.Statements(block)
    .Concat(IrTree.Nodes(block).OfType<IrLambda>().SelectMany(lambda => CppInPlace.Statements(lambda.Body)));

  /// <summary>A variable is given an exception.</summary>
  private void Give(IrLocal local, IrExpr? value, IrLocal? caught) {
    if (value is null) {
      this.Refuse("a variable for an exception without one");
      return;
    }

    if (value is not IrNew)
      this._copies.Add(local);
    this.Keep(value, local.Type, caught);
  }

  /// <summary>An exception is copied to a place of a type.</summary>
  private void Keep(IrExpr value, IrType place, IrLocal? caught) {
    if (value is IrNull)
      this.Refuse("null for an exception");
    else if (!this.IsExact(value) || !ReferenceEquals(value.Type.ClassType, place.ClassType))
      this.Refuse("an exception kept where its class is not known");
    else
      this.Copy(value, caught);
  }

  private void Copy(IrExpr value, IrLocal? caught) {
    if (Root(value) is { } local)
      this._copied.TryAdd(local, this._at);
    this.Look(value, caught);
  }

  private void Throw(object node, IrExpr value, IrLocal? caught) {
    if (caught is not null && Root(value) is { } thrown && this._others.GetValueOrDefault(thrown, thrown) == caught && !IsNarrowed(value)) {
      this._rethrown.Add(node);
      return;
    }

    if (!this.IsExact(value))
      this.Refuse("the throw of an exception whose class is not known");
    else if (Root(value) is { } local && (this._isTried || this._views.Contains(local))) {
      this._thrown.Add((local, this._at, this._loops));
      this.Copy(value, caught);
    } else
      this.Look(value, caught);
  }

  /// <summary>Whether a value has a cast that may fail.</summary>
  private static bool IsNarrowed(IrExpr value) => value is IrCast cast && (!IsBelow(cast.Value.Type, cast.Type.ClassType!) || IsNarrowed(cast.Value));

  private void Write(IrExpr target) {
    if (Root(target) is not { } local) {
      this.Refuse("a write to an exception that is no variable");
      return;
    }

    this.Look(target, null);
    if (local != this._self)
      this._writes.Add((local, this._at, this._loops));
  }

  /// <summary>The variable an exception is read from, also as one of another class.</summary>
  private static IrLocal? Root(IrExpr value) => value switch {
    IrLocalRef read => read.Local,
    IrCast cast => Root(cast.Value),
    _ => null
  };

  /// <summary>Whether an exception is known to be of the class its type names, and of none derived from it.</summary>
  private bool IsExact(IrExpr value) => value switch {
    IrNew or IrCall or IrMethodCall or IrInvoke => true,
    IrLocalRef read when read.Local == this._self => false,
    IrLocalRef read when !this._views.Contains(read.Local) => true,
    IrLocalRef or IrCast => value.Type.ClassType is { IsLibrary: false } type && !this._bases.Contains(type),
    _ => false
  };

  /// <summary>An exception that is only looked into where it is, or by the function it is passed to.</summary>
  private void Look(IrExpr value, IrLocal? caught) {
    switch (value) {
      case IrLocalRef read:
        this._read[read.Local] = this._at;
        break;
      case IrCast cast when IsException(cast.Value.Type) && Root(cast) is not null:
        if (!IsBelow(cast.Value.Type, cast.Type.ClassType!))
          this.Ask(cast.Type.ClassType!);
        this.Look(cast.Value, caught);
        break;
      case IrNew or IrCall or IrMethodCall or IrInvoke:
        this.Visit(value, caught);
        break;
      default:
        this.Refuse(Name(value, "a choice or a computation of an exception"));
        break;
    }
  }

  private static string Name(IrExpr value, string other) => value switch {
    IrNull => "null for an exception",
    IrFieldLoad load when load.Field == IrExceptionClass.InnerException => "the inner exception of an exception",
    _ => other
  };

  private static bool IsBelow(IrType type, IrClassType above) => type.ClassType!.DerivesFrom(above);

  /// <summary>An operand C++ cannot take an exception for.</summary>
  private void Operand(IrExpr value, IrLocal? caught, bool isDropped = false) {
    if (IsException(value.Type) && !isDropped)
      this.Refuse(Name(value, "an exception as a value"));
    else
      this.Visit(value, caught);
  }

  private void Pass(IReadOnlyList<IrExpr> arguments, IrLocal? caught) {
    for (var index = 0; index < arguments.Count; ++index)
      if (IsException(arguments[index].Type)) {
        if (Root(arguments[index]) is { } local && local == this._self)
          this.Refuse("an exception that its constructor hands on");
        else
          this.Look(arguments[index], caught);
      } else
        this.Visit(arguments[index], caught);
  }

  private void Visit(IrExpr value, IrLocal? caught) {
    if (Holds(value.Type) && !IsException(value.Type)) {
      this.Refuse("a container of exceptions");
      return;
    }

    switch (value) {
      case IrFieldLoad load when IsException(load.Target.Type):
        this.Look(load.Target, caught);
        break;
      case IrTypeTest test when IsException(test.Value.Type):
        if (Root(test.Value) is not { } tested || tested == this._self)
          this.Refuse("a test of the class of an exception that is no variable");
        else if (test.Target.ClassType is not { } target || !IrExceptionClass.IsException(target))
          this.Refuse("a test of an exception for an interface");
        else {
          if (!IsBelow(test.Value.Type, target))
            this.Ask(target);
          this.Look(test.Value, caught);
        }

        break;
      case IrRef { Place: IrFieldLoad place } when IsException(place.Target.Type):
        this.Refuse("a reference to a field of an exception");
        break;
      case IrThrowExpression thrown:
        this.Throw(thrown, thrown.Exception, caught);
        break;
      case IrCall call when call.Arguments is [IrLocalRef { Local: var made }, ..] && made == this._self && (IsLibrary(call.Function) || this._constructors.ContainsKey(call.Function)):
        this.PassToConstructor(call.Function, [.. call.Arguments.Skip(1)], caught);
        break;
      case IrCall call:
        this.Pass(call.Arguments, caught);
        break;
      case IrNew creation:
        this.PassToConstructor(creation.Constructor.Function, creation.Arguments, caught);
        break;
      // The optional holds the only one; whatever takes it out again is refused.
      case IrSome { Value: IrNew made } when IsException(made.Type):
        this.Visit(made, caught);
        break;
      case IrMethodCall call:
        if (call.Target is { } receiver)
          this.Operand(receiver, caught);
        this.Pass(call.Arguments, caught);
        break;
      case IrLambda lambda: {
        var (isInLambda, isTried) = (this._isInLambda, this._isTried);
        (this._isInLambda, this._isTried) = (true, true);
        this.Walk(lambda.Body, null);
        (this._isInLambda, this._isTried) = (isInLambda, isTried);
        break;
      }
      default:
        if (value is IrBlockValue block)
          this.Walk(block.Body, caught);
        foreach (var operand in IrTree.Operands(value))
          this.Operand(operand, caught);
        break;
    }
  }

  /// <summary>The arguments of a constructor; the inner exception of a library class is not written, so that it must have no effect.</summary>
  private void PassToConstructor(string constructor, IReadOnlyList<IrExpr> arguments, IrLocal? caught) {
    if (arguments.Count == 2 && IsLibrary(constructor)) {
      if (!CppCauses.IsWithoutEffect(arguments[1]))
        this.Refuse("an inner exception that is computed");
      arguments = [arguments[0]];
    }

    this.Pass(arguments, caught);
  }

}
