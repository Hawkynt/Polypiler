using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Gives a function that others than the module can call a copy for the calls inside the module (#3400): of the copy
/// every argument is known, so its signature can change, while the function itself keeps the one Java code knows. A method
/// has one too (#3558): a function of the module whose first parameter is the object, for the calls that select the
/// method itself, no override of it, on an object that is there for sure - the one the caller was called on, or one it
/// has made itself (#4225) - and for those of a static method.
/// </summary>
internal abstract class JvmCopies : JvmWords.Mapper {

  /// <summary>The copies by the functions they are of.</summary>
  protected readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);

  /// <summary>The methods by their functions, without the constructors.</summary>
  protected readonly Dictionary<string, IrMethod> Methods;

  /// <summary>The function whose body is rebuilt, where that is no copy.</summary>
  protected string? Original { get; private set; }

  /// <summary>The constructors and the methods that are called on an object.</summary>
  private readonly HashSet<string> _instances;

  /// <summary>The names the functions of the module have.</summary>
  private readonly HashSet<string> _taken;

  /// <summary>The methods whose copy is only for the calls a class makes on its own object.</summary>
  private readonly IReadOnlySet<string> _own;

  /// <summary>The object the method whose body is looked at was called on; <see langword="null"/> in any other function.</summary>
  private IrLocal? _receiver;

  /// <summary>The variables of that function that hold an object it has made.</summary>
  private HashSet<IrLocal> _made = [];

  /// <summary>Looks at the classes of a module; no function has a copy yet.</summary>
  /// <param name="module">The module.</param>
  /// <param name="own">The methods whose copy no call on an object the caller has made goes to; <see langword="null"/> for none.</param>
  protected JvmCopies(IrModule module, IReadOnlySet<string>? own = null) {
    this._own = own ?? new HashSet<string>();
    this._taken = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var types = module.Types.OfType<IrClassType>().ToList();
    this.Methods = types.SelectMany(type => type.Methods).ToDictionary(method => method.Function, StringComparer.Ordinal);
    this._instances = types.SelectMany(type => type.Constructors.Select(constructor => constructor.Function)).Concat(this.Methods.Values.Where(method => !method.IsStatic).Select(method => method.Function)).ToHashSet(StringComparer.Ordinal);
  }

  /// <summary>Whether no function has a copy.</summary>
  public bool IsEmpty => this.Names.Count == 0;

  /// <summary>The functions each one calls where a copy could take the place, itself aside.</summary>
  protected IEnumerable<(string Caller, string Called)> Calls(IrModule module) {
    foreach (var function in module.Functions) {
      this.Enter(function);
      foreach (var called in IrTree.Nodes(function.Body).Select(this.Called).OfType<string>().Where(name => name != function.Name).ToHashSet(StringComparer.Ordinal))
        yield return (function.Name, called);
    }
  }

  /// <summary>Gives a function a copy with a name no function has yet.</summary>
  /// <param name="function">The function.</param>
  /// <param name="suffix">What the name of the copy ends with.</param>
  protected void Add(string function, string suffix) {
    var name = (this.Methods.TryGetValue(function, out var method) ? method.Name : function) + suffix;
    while (!this._taken.Add(name))
      name += "$";
    this.Names.Add(function, name);
  }

  /// <summary>Whether a method calls one its class overrides, which only a method of that class can do on the JVM.</summary>
  protected static bool CallsBase(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node is IrMethodCall { Kind: IrMethodCallKind.Base });

  /// <summary>The module with the copies, each behind its function, and the calls that go to them.</summary>
  public IrModule AddTo(IrModule module) => module with { Functions = [.. module.Functions.SelectMany(this.WithCopy)] };

  /// <summary>Whether a call in <see cref="Original"/> stays one of the function, though that has a copy.</summary>
  protected abstract bool IsKept(IrExpr call);

  private void Enter(IrFunction function)
    => (this._receiver, this._made) = (this._instances.Contains(function.Name) ? function.Parameters[0] : null, Made(function));

  /// <summary>
  /// The variables that hold a new object from their declaration on: every one of that name and type has a <c>new</c> as its
  /// first value, and nothing else writes it. No use stands in front of the declaration, so none sees a <c>null</c>.
  /// </summary>
  private static HashSet<IrLocal> Made(IrFunction function) {
    var made = new HashSet<IrLocal>();
    var others = function.Parameters.ToHashSet();
    foreach (var statement in JvmWordWalk.Statements(function.Body))
      if (statement is IrDeclare { Initializer: IrNew } declare)
        made.Add(declare.Local);
      else
        others.UnionWith(Written(statement));
    if (made.Count == 0)
      return made;

    foreach (var node in IrTree.Nodes(function.Body))
      others.UnionWith(node switch {
        IrLambda lambda => lambda.Parameters,
        IrBind bind => [bind.Local],
        IrRef { Place: IrLocalRef place } => [place.Local],
        _ => []
      });
    made.ExceptWith(others);
    return made;
  }

  /// <summary>The variables a statement itself writes, not those of the statements inside it. A step writes numbers only.</summary>
  private static IEnumerable<IrLocal> Written(IrStmt statement) => statement switch {
    IrDeclare declare => [declare.Local],
    IrAssign assign => [assign.Local],
    IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
    IrForEachSequence loop => [loop.Element],
    IrUsing scope => [scope.Resource],
    IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
    _ => []
  };

  /// <summary>The function an expression calls, where a copy could take its place; <see langword="null"/> for none.</summary>
  private string? Called(IrExpr expression) => expression switch {
    IrCall call => call.Function,
    IrMethodCall { Kind: IrMethodCallKind.Direct } call when call.Method.IsStatic || call.Target is IrLocalRef target && target.Local == this._receiver || this.IsMade(call.Target) && !this._own.Contains(call.Method.Function) => call.Method.Function,
    _ => null
  };

  private bool IsMade(IrExpr? target) => target is IrNew || target is IrLocalRef local && this._made.Contains(local.Local);

  private IEnumerable<IrFunction> WithCopy(IrFunction function) {
    // Nobody knows what others give the function itself, so the calls it makes to itself do not go to its copy.
    this.Original = function.Name;
    this.Enter(function);
    yield return function with { Body = this.Block(function.Body) };
    this.Original = null;
    if (this.Names.TryGetValue(function.Name, out var name))
      yield return function with { Name = name, IsPublic = false, Defaults = [], OverloadOf = null, Body = this.Block(function.Body) };
  }

  protected override IrExpr Value(IrExpr expression) {
    var inside = this.Inside(expression);
    if (this.Called(inside) is not { } function || function == this.Original || !this.Names.TryGetValue(function, out var name) || this.IsKept(inside))
      return inside;
    return new IrCall(name, inside.Type, IrTree.Operands(inside)) { Origins = inside.Origins };
  }

}
