using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The type of an expression whose value goes on: a variable or a property of a nullable type keeps its <c>null</c> where
/// the flow of control does not prove that it holds a value (#4639, <see cref="KotlinPresence"/>).
/// </summary>
internal sealed partial class KotlinLowerer {

  private KotlinPresence? _presence;

  /// <summary>The program being lowered, whose flow <see cref="_presence"/> follows.</summary>
  private KFile? _program;

  /// <summary>The type of what an expression gives to a place that has none of its own: that of the value it holds where it surely holds one.</summary>
  private IrType GivenType(KExpression expression) {
    var value = this.Expression(expression, null);
    return value.Type.IsOptional && this.SurelyHolds(expression, value) ? this.Value(value).Type : value.Type;
  }

  /// <summary>
  /// Whether a read of a nullable variable or property surely gives a value: one a safe call bound, or one the flow proves. A
  /// property proves nothing where something else may assign it or compute it. With <paramref name="cast"/>, whether kotlinc casts the read to the type without <c>null</c>.
  /// </summary>
  private bool SurelyHolds(KExpression expression, IrExpr value, bool cast = false) {
    if (expression is KName { Name: var name } && name.StartsWith(SafeName, StringComparison.Ordinal))
      return true;

    if (!IsStable(value))
      return false;

    this._presence ??= new(this._program!, this.DeclaresFunction, this.GivesValue);
    var root = expression;
    while (root is KMember member)
      root = member.Receiver;

    return this._presence.Holds(expression, root is KName { Name: not "this" } local && this.Scope.Find(local.Name) is not null, cast);

    static bool IsStable(IrExpr read) => read switch {
      IrLocalRef => true,
      IrGlobalRef { Global.Mutability: not IrGlobalMutability.Mutable } => true,
      IrUnwrap unwrap => IsStable(unwrap.Value),
      IrFieldLoad { Field.IsReadOnly: true } load => IsStable(load.Target),
      _ => false
    };
  }

  /// <summary>Whether a call by a simple name gives a value that is never <c>null</c>: every function it may mean has such a result.</summary>
  private bool GivesValue(KCall call) {
    if (call.Callee is not KName { Name: var name } || this.Scope.FindFunction(name) is not null)
      return false;

    try {
      var functions = this.Containers.SelectMany(container => (this.MethodsOf(container, name) ?? []).Concat(container.Functions.GetValueOrDefault(name) ?? [])).ToList();
      return functions.Count > 0 && functions.TrueForAll(function => !function.Result.IsOptional);
    } catch (KotlinRefusal) {
      // A result that is being inferred: that of an overload of the function asked for.
      return false;
    }
  }

  /// <summary>Whether a value returned to a lambda whose type is being found out may be <c>null</c>; one whose type waits for that of the lambda tells nothing.</summary>
  private bool MayGiveNull(KExpression value) {
    try {
      return this.Probe(() => this.Branching(value) ? this.BranchType(value) : this.GivenType(value)) is { IsOptional: true };
    } catch (KotlinRefusal) {
      return value is KNull;
    }
  }

  /// <summary>The values of safe calls that give nothing: what stands for them is read by a statement alone, or is <c>Unit</c> or <c>null</c>.</summary>
  private readonly HashSet<IrExpr> _units = new(ReferenceEqualityComparer.Instance);

  /// <summary>The value of a safe call whose function gives nothing, for a statement to drop.</summary>
  private IrConst Dropped() {
    var value = new IrConst(IrType.Bool, 0);
    this._units.Add(value);
    return value;
  }

  /// <summary>The call a call becomes, in whose place nothing reads its value where nothing read that of the first.</summary>
  private KCall Moved(KCall call, KCall made) {
    if (ReferenceEquals(call, this._discarded))
      this._discarded = made;

    return made;
  }

  /// <summary>Whether a value stands for <c>Unit</c>, which the IR does not have.</summary>
  private bool IsUnit(IrExpr value) => ReferenceEquals(value, Unit) || this._units.Contains(value);

  /// <summary>Whether an expression gives nothing but <c>Unit</c>.</summary>
  private bool GivesUnit(KExpression expression) {
    try {
      return this.Probe(() => this.Expression(expression, null)) is var value && (value.Type == IrType.Void || ReferenceEquals(value, Unit));
    } catch (KotlinRefusal) {
      return false;
    }
  }

  /// <summary>The text of <c>Unit</c> (#4023), and of what a safe call made of it.</summary>
  private IrExpr UnitText(IrExpr value, KNode at) {
    var text = new IrStrConst("kotlin.Unit");
    return ReferenceEquals(value, Unit) ? text
      : value.Type.IsOptional ? new IrConditional(new IrIsNone(value), new IrStrConst("null"), text)
      : throw Refuse(KotlinFrontend.Function, at, "the text of a safe call that gives nothing is outside the imported subset");
  }

}
