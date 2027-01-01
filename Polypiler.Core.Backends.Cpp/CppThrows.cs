using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Whether the C++ of statements may throw (#4171). A destructor that throws while another exception unwinds the stack ends
/// the program, so a block that runs in one must not; <see cref="IrEffects.MayTrap"/> answers a wider question, for which
/// every field and every method is the worst case. Memory that runs out is no exception of the source.
/// </summary>
internal sealed class CppThrows {

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly CppCalledWrites _calls;
  private readonly Func<IrExpr, bool> _isPresent;

  /// <summary>The objects the methods and the constructors work on.</summary>
  private readonly HashSet<IrLocal> _selves;

  private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);

  /// <summary>Reads what the functions of a module call.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="isPresent">Whether a reference is written without a test for <c>null</c>.</param>
  public CppThrows(IrModule module, Func<IrExpr, bool> isPresent) {
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._calls = new(module);
    this._isPresent = isPresent;
    this._selves = [
      .. module.Types.OfType<IrClassType>()
        .SelectMany(type => type.Methods.Where(method => !method.IsStatic).Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function)))
        .Where(this._functions.ContainsKey).Select(name => this._functions[name].Parameters[0])
    ];
  }

  /// <summary>Whether an exception may leave a block.</summary>
  /// <param name="block">The block.</param>
  public bool MayThrow(IrBlock block) => !this.IsCalm(block) || this.ReachesThrow(block.Statements);

  /// <summary>Whether an exception may leave a method that is called on an object that is there.</summary>
  /// <param name="call">The call.</param>
  public bool MayThrow(IrMethodCall call) => this.ReachesThrow([new IrExprStmt(call)]);

  private bool ReachesThrow(IReadOnlyList<IrStmt> statements)
    => this._calls.Reached(statements) is not { } reached || reached.Where(this._functions.ContainsKey).Any(name => !this.IsCalm(name));

  private bool IsCalm(string name) {
    if (this._known.TryGetValue(name, out var known))
      return known;

    var function = this._functions[name];
    return this._known[name] = !function.IsAsync && this.IsCalm(function.Body);
  }

  /// <summary>Whether statements throw nothing themselves; what they call is asked apart.</summary>
  private bool IsCalm(IrBlock block) => CppInPlace.Statements(block).All(this.IsCalm) && IrTree.Nodes(block).All(this.IsCalmNode);

  private bool IsCalm(IrStmt statement) => statement switch {
    IrFieldStore store => this.IsReached(store.Target),
    IrWriteLine { Value.Type: var type } => type.IsNumeric || type.IsString || type == IrType.Bool,
    IrBlock or IrDeclare or IrAssign or IrGlobalAssign or IrRefStore or IrExprStmt or IrIf or IrWhile or IrDoWhile or IrFor or IrSwitch
      or IrBreak or IrContinue or IrReturn or IrTry or IrUsing => true,
    _ => false
  };

  private bool IsCalmNode(IrExpr node) => node switch {
    IrFieldLoad load => this.IsReached(load.Target),
    IrMethodCall call => call.Target is not { } target || this.IsReached(target),
    IrStep step => !step.Trap,
    IrNewArray creation => creation.Length is IrConst { Value: >= 0 },
    IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.MapNew or IrCollectionOp.SetNew } => true,
    IrCall or IrNew or IrGlobalRef or IrRefLoad or IrStrConst or IrConstRef or IrNull or IrIsNull or IrReferenceEquals or IrTypeTest
      or IrNone or IrSome or IrIsNone or IrCoalesce or IrStructNew or IrStructDefault or IrStructEquals => true,
    _ => IrPurity.IsTrapFreeNode(node)
  };

  /// <summary>Whether what a member belongs to is named without a test: a struct, an exception, the object of a method and one that is known to be there.</summary>
  private bool IsReached(IrExpr target) => !target.Type.IsObject || CppExceptions.IsException(target.Type)
    || target is IrLocalRef { Local: var local } && this._selves.Contains(local) || this._isPresent(target);

}
