using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The forms on both sides of a call (#4585). A function that returns a container nothing else names returns it by
/// value, whatever holds it in the caller, and a parameter that only names the container of the caller is a reference
/// to it, whatever holds it there. So the value of a call and its result, and an argument and its parameter, are two
/// forms with a link between them, which makes them one again where that does not hold.
/// </summary>
internal sealed partial class CppForms {

  /// <summary>The value of a call and the result of the function called.</summary>
  private readonly record struct Gift(CppForm Value, CppForm Result);

  /// <summary>An argument and the parameter it is passed to.</summary>
  /// <param name="Argument">The form of the argument.</param>
  /// <param name="Parameter">The form of the parameter.</param>
  /// <param name="TakesNull">Whether passing <c>null</c> may throw at once, as the function would.</param>
  private readonly record struct Loan(CppForm Argument, CppForm Parameter, bool TakesNull);

  private readonly Dictionary<(string Function, object Call), Gift> _gifts = new(ByFunctionAndNode.Instance);
  private readonly Dictionary<(string Function, Reference Argument, string Called, int Parameter), Loan> _loans = [];

  /// <summary>The forms of containers that are values on both sides of a call and still are not one: no side has another type than the other.</summary>
  public IEnumerable<CppForm> Linked => this.Links.SelectMany(link => new[] { link.First.Whole, link.Second.Whole });

  /// <summary>Whether a call gives a container by value that its place holds by a shared pointer.</summary>
  /// <param name="function">The function the call stands in.</param>
  /// <param name="call">The call.</param>
  public bool IsGiven(string function, IrExpr call) => this._gifts.TryGetValue((function, call), out var gift) && gift.Value.IsShared && !gift.Result.IsShared;

  /// <summary>Whether a parameter is a reference to the container a shared pointer of the caller holds.</summary>
  /// <param name="function">The function that calls.</param>
  /// <param name="argument">The argument.</param>
  /// <param name="called">The function called.</param>
  /// <param name="parameter">The number of the parameter.</param>
  public bool IsLoan(string function, IrExpr argument, string called, int parameter)
    => this.LoanOf(function, argument, called, parameter) is { Argument.IsShared: true, Parameter.IsShared: false };

  private Loan? LoanOf(string function, IrExpr argument, string called, int parameter)
    => this._loans.TryGetValue((function, new Reference(argument), called, parameter), out var loan) ? loan : null;

  /// <summary>How many functions a parameter is followed through that is only handed on.</summary>
  private const int MaxDepth = 4;

  /// <summary>The objects of the methods and the constructors.</summary>
  private readonly HashSet<IrLocal> _selves = [];

  /// <summary>A node as itself, not by its value.</summary>
  private readonly record struct Reference(object Node) {

    public bool Equals(Reference other) => ReferenceEquals(this.Node, other.Node);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this.Node);

  }

  private IEnumerable<(CppForm First, CppForm Second)> Links
    => this._gifts.Values.Select(gift => (First: gift.Value, Second: gift.Result)).Concat(this._loans.Values.Select(loan => (First: loan.Argument, Second: loan.Parameter)))
      .Where(link => !ReferenceEquals(link.First.Whole, link.Second.Whole));

  /// <summary>The form of the value of a call.</summary>
  private CppForm? Receive(IrExpr call, IrFunction called) {
    var result = this.ResultOf(called);
    if (result is null || !CppForm.IsContainer(call.Type) || !CppForm.IsContainer(called.ReturnType) || IsDeferred(called))
      return result;

    var value = CppForm.Of(call.Type)!;
    value.UniteParts(result);
    this._gifts[(this._function, call)] = new(value, result);
    return value;
  }

  /// <summary>An argument is passed to a parameter.</summary>
  private void Lend(CppForm form, IReadOnlyList<IrExpr> arguments, int index, IrFunction called, int parameter) {
    var place = called.Parameters[parameter];
    var target = this.Of(called.Name, place)!;
    if (!CppForm.IsContainer(arguments[index].Type) || !CppForm.IsContainer(place.Type) || IsDeferred(called) || this.IsReassigned(called, place)) {
      form.FlowInto(target);
      return;
    }

    form.UniteParts(target);
    var takesNull = arguments[index] is not IrNull && arguments.Index().All(other => other.Index == index || this.IsQuiet(other.Item)) && this.IsMeasuredFirst(called, place)
      // Any method of the slot may run.
      && this.Slot(called.Name).Where(this._functions.ContainsKey).Select(name => this._functions[name]).All(method => this.IsMeasuredFirst(method, method.Parameters[parameter]));
    this._loans[(this._function, new Reference(arguments[index]), called.Name, parameter)] = new(form, target, takesNull);
  }

  /// <summary>Whether the body of a function runs after the call returned.</summary>
  private static bool IsDeferred(IrFunction function) => function.IsAsync || IrSequences.IsIterator(function);

  /// <summary>Whether the first thing a function does that could be seen is to read the length of a parameter, itself or in a function it hands the parameter on to.</summary>
  private bool IsMeasuredFirst(IrFunction function, IrLocal parameter, int depth = 0) {
    foreach (var statement in InOrder(function.Body)) {
      if (statement is IrForEachCollection { Collection: IrLocalRef { Local: var walked } })
        return walked == parameter;
      if (statement is not (IrDeclare or IrIf or IrReturn or IrFor or IrWhile))
        return false;
      if (this.IsMeasuredFirst(IrTree.Expressions(statement), parameter, depth))
        return true;
      if (statement is not IrDeclare || !IrTree.Expressions(statement).All(this.IsQuiet))
        return false;
    }

    return false;
  }

  /// <summary>The statements of a block and of those that stand in it, as they run.</summary>
  private static IEnumerable<IrStmt> InOrder(IrBlock block) => block.Statements.SelectMany(statement => statement is IrBlock inner ? InOrder(inner) : [statement]);

  /// <summary>Whether evaluating expressions in their order reads the length of a parameter before it does anything else that could be seen.</summary>
  private bool IsMeasuredFirst(IReadOnlyList<IrExpr> values, IrLocal parameter, int depth) {
    foreach (var value in values)
      if (this.IsMeasuredFirst(value, parameter, depth))
        return true;
      else if (!this.IsQuiet(value))
        return false;

    return false;
  }

  private bool IsMeasuredFirst(IrExpr value, IrLocal parameter, int depth) => value switch {
    _ when LengthOf(value) is IrLocalRef { Local: var measured } => measured == parameter,
    IrLambda or IrBlockValue => false,
    IrConditional or IrCoalesce or IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } => this.IsMeasuredFirst(IrTree.Operands(value)[0], parameter, depth),
    IrCall call => this.IsMeasuredBy(call.Function, call.Arguments, 0, parameter, depth),
    IrMethodCall { Kind: IrMethodCallKind.Direct } call when call.Target is null || this.IsQuiet(call.Target)
      => this.IsMeasuredBy(call.Method.Function, call.Arguments, call.Target is null ? 0 : 1, parameter, depth),
    _ => this.IsMeasuredFirst(IrTree.Operands(value), parameter, depth)
  };

  private bool IsMeasuredBy(string called, IReadOnlyList<IrExpr> arguments, int first, IrLocal parameter, int depth)
    => this.IsMeasuredFirst(arguments, parameter, depth)
      || (depth < MaxDepth && arguments.All(this.IsQuiet) && this._functions.TryGetValue(called, out var function) && !IsDeferred(function)
        && arguments.Index().Any(argument => argument.Item is IrLocalRef { Local: var passed } && passed == parameter && this.IsMeasuredFirst(function, function.Parameters[argument.Index + first], depth + 1)));

  /// <summary>What the length of is read; a view of the whole reads it as well.</summary>
  private static IrExpr? LengthOf(IrExpr value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var viewed] } when CppForm.IsContainer(viewed.Type) => viewed,
    IrArrayLength length => length.Array,
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => list,
    _ => null
  };

  /// <summary>Whether evaluating an expression has no effect and throws nothing but the null reference a length does.</summary>
  private bool IsQuiet(IrExpr value) => IrTree.Nodes(value).All(node => node switch {
    _ when LengthOf(node) is { } measured => measured is IrLocalRef,
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [IrLocalRef] } => true,
    IrFieldLoad { Target: IrLocalRef { Local: var target } } => this._selves.Contains(target),
    IrGlobalRef or IrStrConst or IrNull or IrCollection { Op: IrCollectionOp.ListNew, Arguments: [] } => true,
    _ => IrPurity.IsTrapFreeNode(node)
  });

  /// <summary>Makes the two sides of a call one form where they cannot be told apart, and carries what is written through a parameter to the argument.</summary>
  /// <returns>Whether anything changed.</returns>
  private bool SettleCalls() {
    var changed = false;
    foreach (var (value, result) in this._gifts.Values)
      if (!ReferenceEquals(value.Whole, result.Whole) && (result.IsShared || result.IsCopied)) {
        value.Unite(result);
        changed = true;
      }

    foreach (var (argument, parameter, takesNull) in this._loans.Values) {
      if (ReferenceEquals(argument.Whole, parameter.Whole))
        continue;

      if (parameter.IsShared || parameter.IsCopied || (argument.MayBeNull && !takesNull)) {
        argument.Unite(parameter);
        changed = true;
        continue;
      }

      if (parameter.IsWritten)
        changed |= argument.Mark(CppUse.Written);
      if (argument.IsWritten || argument.IsChanged)
        changed |= parameter.Mark(CppUse.Changed);
    }

    return changed;
  }

  /// <summary>Makes the forms one that calls link and that are values, all of them or none: one array of a known length is a <c>std::array</c> in all its places.</summary>
  /// <returns>Whether any were.</returns>
  private bool JoinValues() {
    var links = this.Links.Where(link => !link.First.IsShared && !link.Second.IsShared).ToList();
    Dictionary<CppForm, CppForm> above = [];
    CppForm Top(CppForm form) {
      while (above.TryGetValue(form, out var next))
        form = next;
      return form;
    }

    foreach (var (first, second) in links)
      if (Top(first.Whole) is var left && Top(second.Whole) is var right && !ReferenceEquals(left, right))
        above[left] = right;

    var changed = false;
    foreach (var group in links.GroupBy(link => Top(link.First.Whole)).ToList())
      if (!CppForm.AreShared(group.SelectMany(link => new[] { link.First, link.Second })))
        foreach (var (first, second) in group) {
          first.Unite(second);
          changed = true;
        }

    return changed;
  }

}
