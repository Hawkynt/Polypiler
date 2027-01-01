using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The parts of a text that are only parsed (#4675), and what their bounds say (#4676). <c>s.substr(i, 2)</c> of ECMA-262 clamps
/// the start to the length and the length to what is left behind the start; <c>std::string_view::substr</c> clamps the second one
/// itself. The start needs no clamp in a loop that runs while it is below the length. A part counts by its identity: one that
/// stands in several places is known by what holds in all of them.
/// </summary>
internal sealed class CppTextParts {

  private readonly Dictionary<IrExpr, bool> _begun = new(ReferenceEqualityComparer.Instance);

  /// <summary>Finds the parts of the texts of a module that start below the length.</summary>
  /// <param name="module">The module as it is written: the nodes asked about are the ones in it.</param>
  public CppTextParts(IrModule module) {
    foreach (var function in module.Functions)
      if (IrTree.Nodes(function.Body).Any(node => CounterOf(node) is not null))
        this.Statement(function.Body, [], [.. IrTree.Nodes(function.Body).Where(node => node is IrLambda or IrRef)]);
  }

  /// <summary>The part of a text a parser reads at once, where the text has a name and nothing beside it writes; <see langword="null"/> for any other operand.</summary>
  /// <param name="parser">The operation.</param>
  public static IrIntrinsic? ReadBy(IrIntrinsic parser)
    => parser is { Op: IrIntrinsicOp.ParseIntEcma or IrIntrinsicOp.ParseNumberEcma or IrIntrinsicOp.ParseFloatEcma or IrIntrinsicOp.ParseDotNet, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.StrSubstring, Arguments: [IrLocalRef or IrGlobalRef or IrConstRef or IrFieldLoad, _, _] } part, ..] }
      && parser.Arguments.All(OnlyReads) ? part : null;

  /// <summary>The variable a part starts at where that is known to be from 0 on and below the length, so that it needs no clamp; <see langword="null"/> where it does.</summary>
  /// <param name="part">The part of a text.</param>
  /// <param name="ranges">What the ranges of the variables tell.</param>
  public IrLocalRef? StartOf(IrIntrinsic part, CppProvenRanges ranges)
    => this._begun.GetValueOrDefault(part) && CounterOf(part) is { } counter && ranges.IsInside(counter, 1L << 31) ? counter : null;

  /// <summary>The most characters of a part whose length is the smaller of a constant and what is left behind its start; <see langword="null"/> for any other length.</summary>
  /// <param name="part">The part of a text.</param>
  public static Int128? MostOf(IrIntrinsic part) {
    if (part.Arguments is not [var text, var start, IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var first, var second] }])
      return null;

    var most = IsRest(second) ? CppNamedNumbers.Of(first) : IsRest(first) ? CppNamedNumbers.Of(second) : null;
    return most >= 0 ? most : null;

    bool IsRest(IrExpr length) => length is IrBinary { Op: IrBinaryOp.Subtract, Left: IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [var measured] }, Right: var begin } && CppClamps.IsSame(measured, text) && CppClamps.IsSame(begin, start);
  }

  /// <summary>The variable <c>i</c> of a part that starts at <c>min(i, length)</c>, which the ranges are asked about; <see langword="null"/> for any other expression.</summary>
  /// <param name="node">The expression.</param>
  public static IrLocalRef? CounterOf(IrExpr node)
    => node is IrIntrinsic { Op: IrIntrinsicOp.StrSubstring, Arguments: [IrLocalRef { Local: var text }, IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var first, var second] }, _] }
      ? Measured(second) == text ? Bare(first) as IrLocalRef : Measured(first) == text ? Bare(second) as IrLocalRef : null
      : null;

  /// <summary>Goes through the statements with what the loops around them hold: a variable that is below the length of a text.</summary>
  private void Statement(IrStmt statement, IReadOnlyList<(IrLocal Counter, IrLocal Text)> below, IReadOnlyList<IrExpr> hidden) {
    foreach (var part in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Where(node => node is IrIntrinsic { Op: IrIntrinsicOp.StrSubstring }))
      this._begun[part] = this._begun.GetValueOrDefault(part, true) && part is IrIntrinsic { Arguments: [IrLocalRef text, ..] } && CounterOf(part) is { } counter && below.Contains((counter.Local, text.Local));

    if (statement is IrBlock block) {
      foreach (var inner in block.Statements)
        this.Statement(inner, below, hidden);
      return;
    }

    if (CppCounters.CounterOf(statement) is { } stepped && CppCounters.LoopOf(statement, stepped) is { Condition: IrBinary { Op: IrBinaryOp.Less } test } loop && Bare(test.Left) is IrLocalRef { Local: var index } && index == stepped && Measured(test.Right) is { } longer) {
      // Nothing but the step may write either: not the pass, nor a closure or a reference made anywhere.
      var isKept = !hidden.Any(node => Reaches(node, index) || Reaches(node, longer)) && !CppCounters.Writes(loop.Body, index) && !CppCounters.Writes(loop.Body, longer);
      this.Statement(loop.Body, isKept ? [.. below, (index, longer)] : below, hidden);
      return;
    }

    foreach (var inner in IrTree.Blocks(statement))
      this.Statement(inner, below, hidden);
  }

  private static bool Reaches(IrExpr node, IrLocal local) => CppCounters.Writes(new IrExprStmt(node), local);

  /// <summary>The variable whose length an integer is.</summary>
  private static IrLocal? Measured(IrExpr length) => Bare(length) is IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [IrLocalRef { Local: var text }] } ? text : null;

  /// <summary>An integer without conversions to 32 bits and more, which keep every number from 0 on and below a length.</summary>
  private static IrExpr Bare(IrExpr number) {
    while (number is IrConvert { Type: { IsInteger: true, IsEnum: false, Bits: >= 32 }, Operand: { Type: { IsInteger: true, IsEnum: false } } operand })
      number = operand;
    return number;
  }

  /// <summary>Whether an expression writes nothing, so that the text is the same until it is read.</summary>
  private static bool OnlyReads(IrExpr expression) => IrTree.Nodes(expression).All(node => node is IrFieldLoad or IrGlobalRef || IrPurity.IsSideEffectFreeNode(node));

}
