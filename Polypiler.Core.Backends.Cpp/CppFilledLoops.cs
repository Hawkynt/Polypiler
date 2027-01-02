using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The loops that write one value to every element of an array or a list the statement in front of them makes:
/// <c>const a = new Array(n); for (let i = 0; i &lt; n; i++) a[i] = 0</c>. Each is the fill of the whole array, which
/// <see cref="CppFills"/> joins with the statement that makes it.
/// </summary>
internal sealed class CppFilledLoops {

  /// <summary>How often a function names each variable: reads it, writes it, or declares it.</summary>
  private readonly Dictionary<IrLocal, int> _named;

  /// <summary>The functions that give back the float they are given, behind the test that it has no fraction.</summary>
  private readonly HashSet<string> _tests;

  /// <summary>The parameters every call of the function gives zero, which nothing writes.</summary>
  private readonly HashSet<IrLocal> _zeros;

  private CppFilledLoops(IrFunction function, HashSet<string> tests, HashSet<IrLocal> zeros) => (this._named, this._tests, this._zeros) = (Named([function.Body]), tests, zeros);

  /// <summary>The loops of a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="tests">The functions <see cref="IsTestOfWhole"/> finds in its module.</param>
  /// <param name="calls">All calls of the function, or <see langword="null"/> where something else may run it.</param>
  public static CppFilledLoops Of(IrFunction function, HashSet<string> tests, IReadOnlyList<IrCall>? calls) => new(function, tests, calls is null ? [] : [
    .. function.Parameters.Where((_, index) => calls.All(call => IsZero(call.Arguments[index]))).Except(IrBodies.Writes(function.Body).Keys)
  ]);

  private static bool IsZero(IrExpr value) => value is IrConst { Type.IsNumeric: true, Value: 0 };

  /// <summary>Whether a function gives back a float behind the test that it has no fraction, such as <c>PlyJsInteger(n)</c>.</summary>
  /// <param name="function">The function.</param>
  public static bool IsTestOfWhole(IrFunction function) => function is {
    Parameters: [{ IsReference: false, Type.Kind: IrTypeKind.F64 } number],
    Body.Statements: [IrIf {
      Condition: IrBinary { Op: IrBinaryOp.NotEqual, Left: IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [IrLocalRef { Local: var cut }] }, Right: IrLocalRef { Local: var whole } },
      Then.Statements: [IrThrow],
      Else: null
    }, IrReturn { Value: IrLocalRef { Local: var given } }]
  } && cut == number && whole == number && given == number;

  /// <summary>The value statements behind the one that makes an array or a list give every element of it; <see langword="null"/> where they do something else.</summary>
  /// <param name="statements">The statements up to the loop.</param>
  /// <param name="place">The variable or the field the array or the list is given to.</param>
  /// <param name="zeros">The new array, itself or as the elements of the list.</param>
  /// <returns>The value and the counter that goes with the loop.</returns>
  public (IrExpr Value, IrLocal Counter)? FillOf(IReadOnlyList<IrStmt> statements, IrExpr place, IrNewArray zeros) {
    // A loop with its counter is a block of its own in some sources, where nothing else has the counter, and two statements in others.
    var own = statements is [IrBlock block] ? block.Statements : statements;
    if (own is not [IrDeclare { Local: var counter, Initializer: IrConst { Value: 0 } }, var last] || counter.Type is not { IsInteger: true, IsEnum: false, Bits: >= 32 }
      || CppCounters.LoopOf(last, counter) is not { Condition: IrBinary { Op: IrBinaryOp.Less } condition, Body.Statements: [var only] } loop
      || Stored(only) is not var (container, index, given) || CppCounters.StepOf(loop.Step.Statements[0]) is not { IsUp: true, IsByOne: true }
      || !IsCounter(condition.Left, counter) || !IsCounter(index, counter) || !CppCompound.IsSame(container, place)
      || !this.IsLength(condition.Right, place, zeros.Length) || !IsValue(given, counter)
      || (ReferenceEquals(own, statements) && this._named[counter] != Named(own)[counter]))
      return null;

    // The IR fills arrays of numbers alone; one of bool is made with the value a fill would be left out for.
    var value = this.ValueOf(given);
    return value.Type.IsNumeric || (value.Type == IrType.Bool && value is IrConst { Value: 0 }) ? (value, counter) : null;
  }

  /// <summary>The array or the list a statement writes an element of, the index and the value.</summary>
  private static (IrExpr Container, IrExpr Index, IrExpr Value)? Stored(IrStmt statement) => statement switch {
    IrStore store => (store.Array, store.Index, store.Value),
    IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListSet, Arguments: [var list, var index, var value] } } => (list, index, value),
    _ => null
  };

  /// <summary>How often statements name each variable.</summary>
  /// <param name="statements">The statements.</param>
  public static Dictionary<IrLocal, int> Named(IReadOnlyList<IrStmt> statements)
    => statements.SelectMany(IrTree.Nodes).OfType<IrLocalRef>().Select(read => read.Local).Concat(CppTables.Statements(new(statements)).Select(statement => statement switch {
      IrDeclare declaration => declaration.Local,
      IrAssign assignment => assignment.Local,
      _ => null
    }).OfType<IrLocal>()).CountBy(local => local).ToDictionary();

  /// <summary>Whether a value is the counter in every pass: it is from 0 on and below the length of an array.</summary>
  private static bool IsCounter(IrExpr value, IrLocal counter) => value switch {
    IrLocalRef { Local: var local } => local == counter,
    IrConvert { Operand: var operand } => HoldsLengths(value.Type) && IsCounter(operand, counter),
    _ => false
  };

  /// <summary>Whether the value of every pass is the same one: computed from constants and other variables, without a trap.</summary>
  private static bool IsValue(IrExpr value, IrLocal counter) => IrPurity.IsPure(value) && IrTree.Nodes(value).All(node => node switch {
    IrConst or IrConstRef or IrConvert or IrBinary => true,
    IrLocalRef { Local: var local } => local != counter,
    _ => false
  });

  /// <summary>A value as it is, or the zero a parameter is in every call: the passes behind this one would find it where the array is filled already.</summary>
  private IrExpr ValueOf(IrExpr value) {
    var origin = value;
    while (origin is IrConvert { Operand: var operand })
      origin = operand;
    return origin is IrLocalRef { Local: var local } && this._zeros.Contains(local) ? new IrConst(value.Type, 0) : value;
  }

  /// <summary>Whether the end of a loop is the number of elements of the array wherever the array could be made.</summary>
  private bool IsLength(IrExpr end, IrExpr place, IrExpr length) {
    end = Origin(end);
    if ((end is IrArrayLength { Array: var measured } && CppCompound.IsSame(measured, place)) || (end is IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var counted] } && CppCompound.IsSame(counted, place)))
      return true;

    return CppNamedNumbers.Of(length) is { } number ? CppNamedNumbers.Of(end) == number
      : this.NumberOf(length) is { } made && CppCompound.IsSame(made, end) && IsKept(end, place);
  }

  /// <summary>A number without the conversions that keep every length of an array.</summary>
  private static IrExpr Origin(IrExpr value) => value is IrConvert { Operand: var operand } && HoldsLengths(value.Type) && HoldsLengths(operand.Type) ? Origin(operand) : value;

  /// <summary>
  /// What the length of a new array is computed from, which is the same number wherever the array can be made: a conversion of 32 bits
  /// that changes the number gives none an array may have, one of more bits or of a float has to trap instead, and a float has to be
  /// known to have no fraction, which is lost without a trap.
  /// </summary>
  private IrExpr? NumberOf(IrExpr length) => length switch {
    IrCall { Arguments: [var tested] } call when this._tests.Contains(call.Function) => this.NumberOf(tested),
    IrConvert { Operand: var operand } convert when HoldsLengths(convert.Type) && HoldsLengths(operand.Type) => this.Keeps(convert, operand) ? this.NumberOf(operand) : null,
    _ => length
  };

  private bool Keeps(IrConvert convert, IrExpr operand) => convert.Type.IsFloat || convert.Contract switch {
    IrConversion.Trap => !operand.Type.IsFloat || operand is IrConvert { Operand.Type.IsInteger: true } || (operand is IrCall call && this._tests.Contains(call.Function)),
    IrConversion.Wrap => operand.Type is { IsInteger: true, Bits: 32 },
    _ => false
  };

  /// <summary>Whether a type has every length of an array.</summary>
  private static bool HoldsLengths(IrType type) => type.Kind == IrTypeKind.F64 || type is { IsInteger: true, IsEnum: false, Bits: >= 32 };

  /// <summary>Whether neither the array a place is given nor the writes to its elements change a number: it reads variables, other fields and the lengths of other arrays and lists.</summary>
  private static bool IsKept(IrExpr number, IrExpr place) => IrTree.Nodes(number).All(node => node switch {
    IrConst or IrConstRef or IrBinary or IrConvert or IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount } => true,
    IrLocalRef { Local: var local } => place is not IrLocalRef { Local: var given } || local != given,
    IrFieldLoad { Field: var field } => place is not IrFieldLoad { Field: var given } || !ReferenceEquals(field, given),
    _ => false
  });

}
