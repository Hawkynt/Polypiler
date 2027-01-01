using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Whether a string of a module can hold a UTF-16 code unit above U+00FF (#4078). The strings of a module that
/// cannot are <c>std::string</c> with a unit in each byte, those of any other are <c>std::u16string</c>.
/// </summary>
/// <remarks>
/// The proof is by induction over the units a program makes: as long as every string holds bytes alone, so does
/// what is read out of one, and only a constant or an integer that becomes a unit can bring a wider one in. The
/// arrays of units count as one: each of their elements is a byte where every value stored into any is.
/// </remarks>
internal sealed class CppTextUnits : CppRangeWalk {

  /// <summary>The largest unit a <c>char</c> of a <c>std::string</c> holds.</summary>
  public const char Largest = '\u00FF';

  private readonly HashSet<IrExpr> _unseen;
  private readonly HashSet<IrExpr> _units;
  private bool _isWide;

  private CppTextUnits(IrModule module, List<IrExpr> units) {
    this._units = new(units, ReferenceEqualityComparer.Instance);
    this._unseen = new(units, ReferenceEqualityComparer.Instance);
    this.Walk(module, DefaultBudget);
    // The initial value of a global stands in no function.
    foreach (var unit in this._unseen.ToList())
      this.Note(unit, null);
  }

  /// <summary>Whether the strings of a module need units of 16 bits.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="carried">Its constants that are UTF-8 whatever the other strings are.</param>
  public static bool IsWide(IrModule module, CppCarriedTexts carried) {
    if (Constants(module, carried).Any(text => text.Any(unit => unit > Largest)))
      return true;

    // Without the arrays a table of other numbers of 16 bits says nothing, where no string is made of an array.
    return !AreBytes(module, withArrays: true) && !AreBytes(module, withArrays: false);
  }

  /// <summary>Whether every unit that gets into a string is a byte, if those read from one are - and, with the arrays, those read from an array.</summary>
  private static bool AreBytes(IrModule module, bool withArrays) {
    var assumed = new Reads(withArrays).Of(module);
    var units = new List<IrExpr>();
    foreach (var node in Nodes(assumed with { Functions = [.. assumed.Functions.Where(function => !WritesDigits(function))] })) {
      if (node is IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnits } && !withArrays)
        return false;
      if (node is IrIntrinsic text && StringOperations.IsString(text.Op))
        units.AddRange(text.Arguments.Where(argument => argument.Type.Representation == IrType.U16));
    }

    if (withArrays && !CollectStores(assumed, units))
      return false;

    return !new CppTextUnits(assumed, units)._isWide;
  }

  /// <summary>
  /// Whether a function is the one the JavaScript frontend adds for <c>toString(radix)</c> of a <c>BigInt</c>. Its calls name a
  /// radix from 2 to 36, so its units are digits and letters; the ranges do not tell, as the radix is a parameter.
  /// </summary>
  private static bool WritesDigits(IrFunction function) => function is { Name: "$bigIntRadix", IsPublic: false } && function.Parameters[0].Type.IsBigInt;

  protected override void Note(IrExpr node, FactState<ValueRange>? state) {
    if (!this._units.Contains(node))
      return;

    this._unseen.Remove(node);
    this._isWide |= RangeOf(node, state) is { IsEmpty: false, Max: var most } && most > Largest;
  }

  /// <summary>Every text the program has from the start.</summary>
  private static IEnumerable<string> Constants(IrModule module, CppCarriedTexts carried) => Nodes(module)
    .SelectMany(node => node switch {
      IrStrConst text when !carried.Contains(text) => [text.Value],
      IrIntrinsic { Op: IrIntrinsicOp.EnumNames or IrIntrinsicOp.EnumToString or IrIntrinsicOp.EnumParse } => module.Types.OfType<IrEnumType>().SelectMany(type => type.Members).Select(member => member.Name),
      _ => (IEnumerable<string>)[]
    })
    .Concat(module.Constants.Where(constant => !carried.Contains(constant)).SelectMany(constant => CppForm.IsText(constant.Type) || constant.Type.Element is { } element && CppForm.IsText(element) ? constant.Strings : []))
    .Concat(module.Types.OfType<IrClassType>().Where(IrExceptionClass.IsException).Select(IrExceptionClass.DefaultMessage))
    .Concat(module.Functions.SelectMany(function => function.Defaults).OfType<IrStrConst>().Select(text => text.Value));

  private static IEnumerable<IrExpr> Nodes(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body))
    .Concat(module.Globals.SelectMany(global => global.Initializer is { } value ? IrTree.Nodes(value) : []));

  /// <summary>Adds the values stored into the arrays of units.</summary>
  /// <returns><see langword="false"/> where something else may write one: a caller of the module, a pointer, a view of other elements.</returns>
  private static bool CollectStores(IrModule module, List<IrExpr> values) {
    if (module.Functions.Any(function => function.IsPublic && function.Parameters.Any(parameter => HoldsUnits(parameter.Type)))
        || module.Constants.Any(constant => HoldsUnits(constant.Type) && constant.Values.Any(value => value is < 0 or > Largest)))
      return false;

    foreach (var node in Nodes(module)) {
      var operands = IrTree.Operands(node);
      if (!HoldsUnits(node.Type) && !operands.Any(operand => HoldsUnits(operand.Type)))
        continue;
      if (!Moves(node))
        return false;
      if (node is IrIntrinsic or IrCollection)
        values.AddRange(operands.Where(operand => operand.Type.Representation == IrType.U16));
    }

    foreach (var statement in module.Functions.SelectMany(function => Statements(function.Body))) {
      if (statement is IrStore store && HoldsUnits(store.Array.Type) && store.Value.Type.Representation == IrType.U16)
        values.Add(store.Value);
      if (statement is IrYield)
        return false;
    }

    return true;
  }

  /// <summary>Whether an expression with an array of units reads it, hands it on or makes one of units it names.</summary>
  private static bool Moves(IrExpr node) => node switch {
    IrIntrinsic intrinsic => intrinsic.Op is IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ArrayCopy or IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear
      or IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.ViewLength or IrIntrinsicOp.StackAlloc or IrIntrinsicOp.ViewCopy
      or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.ViewFill or IrIntrinsicOp.ViewEqual or IrIntrinsicOp.ViewToArray
      or IrIntrinsicOp.StrFromCodeUnits or IrIntrinsicOp.StrToCodeUnits,
    IrCollection collection => collection.Op is >= IrCollectionOp.ListNew and <= IrCollectionOp.ListFromArray,
    IrArrayLoad or IrArrayLength or IrNewArray or IrLocalRef or IrGlobalRef or IrConstRef or IrFieldLoad or IrCall or IrConditional
      or IrNull or IrIsNull or IrReferenceEquals or IrNew or IrMethodCall or IrStructNew or IrStructDefault => true,
    _ => false
  };

  private static IEnumerable<IrStmt> Statements(IrBlock block) => block.Statements.SelectMany(statement => IrTree.Blocks(statement).SelectMany(Statements)
    .Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).SelectMany(node => node switch {
      IrLambda lambda => Statements(lambda.Body),
      IrBlockValue value => Statements(value.Body),
      _ => []
    })).Prepend(statement));

  /// <summary>Whether a value of a type leads to places that hold units.</summary>
  private static bool HoldsUnits(IrType type) => new[] { type.Element, type.Key, type.Underlying }.Any(part => part is not null && (part.Representation == IrType.U16 || HoldsUnits(part)));

  /// <summary>The module with a mask of a byte on every unit read from a string or from an array of units: what the proof assumes.</summary>
  private sealed class Reads(bool withArrays) : CppMapper {

    public IrModule Of(IrModule module) => module with {
      Functions = [.. module.Functions.Select(function => function with { Body = this.Block(function.Body) })]
    };

    protected override IrExpr Value(IrExpr expression) {
      var value = this.Inside(expression);
      var isRead = value is IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt }
        || withArrays && value is IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet } && value.Type.Representation == IrType.U16;
      return isRead ? new IrBinary(IrBinaryOp.And, value, new IrConst(value.Type, Largest)) : value;
    }

  }

}
