using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// What a class shows of its state though nothing may replace it (#4361): a <c>public static readonly</c> array that is
/// more than a table of constants read by element, and a public automatic property. The state of a module is its own, so
/// the global has a name of its own and a function under the name of the field gives it: the same array at every call, with
/// elements a caller may write, as the field shows them.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The names of the globals a function of the module gives, by the fields and properties they are.</summary>
  private readonly Dictionary<ISymbol, string> _shown = new(SymbolEqualityComparer.Default);

  /// <summary>Names the global of a field that is shown by a function: as the field with a small first letter.</summary>
  private void Show(ISymbol symbol) {
    var name = this.BaseName(symbol);
    this._shown[symbol] = this.Unused(char.ToLowerInvariant(name[0]) + name[1..]);
  }

  /// <summary>The functions that give what a class shows of its state.</summary>
  private IEnumerable<IrFunction> ShownState()
    => this._shown.Keys.Where(this._globals.ContainsKey)
      .Select(symbol => new IrFunction(this.BaseName(symbol), true, this._globals[symbol].Type, [], [], new IrBlock([new IrReturn(new IrGlobalRef(this._globals[symbol]))])));

  /// <summary><c>Array.Empty&lt;T&gt;()</c>, an array of no elements, or <see langword="null"/> for any other expression.</summary>
  private IrIntrinsic? NoElements(ExpressionSyntax expression, IrType type)
    => expression is InvocationExpressionSyntax && model.GetSymbolInfo(expression).Symbol is IMethodSymbol { Name: "Empty", ContainingType.SpecialType: SpecialType.System_Array }
      ? new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, [])
      : null;

}
