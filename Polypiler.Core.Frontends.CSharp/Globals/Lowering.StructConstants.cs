using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The <c>static readonly</c> fields and get-only automatic properties of a struct type (#4362), <c>Ratio Half = new(1, 2)</c>.
/// No global of the IR holds a struct, and none is needed: every read gives a copy and nothing changes the field, so each is
/// a function of the module that gives the value. The value is computed once, when the source is imported, and the function
/// makes it from constants; one that depends on state, or has none because its initializer traps, is refused.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The most steps the initializer of a named constant may take when it is computed.</summary>
  private const long _CONSTANT_STEPS = 1_000_000;

  /// <summary>The named constants of struct types, with where their values are written.</summary>
  private readonly Dictionary<ISymbol, (string Path, BoundModel Model, ExpressionSyntax Value, IrType Type)> _structConstants = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a struct holds numbers, truth values and such structs alone, so that a copy shares nothing with the original.</summary>
  private static bool IsPlain(IrType type) => type.IsStruct
    ? type.StructType!.Fields.All(field => IsPlain(field.Type))
    : (type.Underlying ?? type) is var held && (held.IsNumeric || held.IsEnum || held == IrType.Bool);

  /// <summary>Takes note of a named constant of a struct type; one of a class that holds objects is named after it.</summary>
  private void StructConstant(ISymbol symbol, ExpressionSyntax value, IrType type) {
    if (this._staticOwners.TryGetValue(symbol, out var owner))
      this._qualified[symbol] = this.Unused($"{owner.Name}_{symbol.Name}");

    this._structConstants[symbol] = (path, model, value, type);
  }

  /// <summary>Whether an expression names a constant of a struct type.</summary>
  private bool IsStructConstant(ExpressionSyntax expression)
    => this._structConstants.Count > 0 && model.GetSymbolInfo(expression).Symbol is { } symbol && this._structConstants.ContainsKey(symbol);

  /// <summary>The functions that compute the named constants, as they are written.</summary>
  private List<IrFunction> StructConstants() {
    var functions = new List<IrFunction>();
    foreach (var (symbol, (file, semantics, value, type)) in this._structConstants) {
      (path, model) = (file, semantics);
      try {
        var name = this.BaseName(symbol);
        this.Begin(name, null);
        var statements = new List<IrStmt> { new IrReturn(this.Value(value)) };
        this.RefuseHiding(value, []);
        this.DeclareBound(statements, value);
        functions.Add(new IrFunction(name, this.IsExported(symbol) && this.IsShown(symbol.ContainingType), type, [], this._locals.ToList(), new IrBlock(statements)));
        functions.AddRange(this.LiftedFunctions());
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }

    return functions;
  }

  /// <summary>Replaces the bodies of these functions by the values they compute.</summary>
  private List<IrFunction> WithConstants(string name, List<IrFunction> functions) {
    var computed = new Dictionary<string, IrFunction>();
    foreach (var (symbol, (file, _, value, type)) in this._structConstants) {
      var function = functions.Single(candidate => candidate.Name == this.BaseName(symbol));
      path = file;
      if (this.Touched(name, functions, function.Body).Count > 0) {
        this.Report(new UnsupportedException(value, $"a static field of the type {type} whose value depends on a static field"));
        continue;
      }

      try {
        var module = new IrModule(name, functions, [.. this._constants.Values, .. this.TupleColumns, .. this._literals.Values]) { Types = [.. this._types] };
        computed[function.Name] = Constant(type, IrInterpreter.Call(module, function.Name, [], _CONSTANT_STEPS)!) is { } constant
          ? function with { Locals = [], Body = new IrBlock([new IrReturn(constant)]) }
          : function;
      } catch (Exception exception) when (exception is IrException or IrBudgetException) {
        this.Report(new UnsupportedException(value, $"a static field of the type {type} whose value cannot be computed: {exception.Message}"));
      }
    }

    return [.. functions.Select(function => computed.GetValueOrDefault(function.Name) ?? function)];
  }

  /// <summary>A value the interpreter gave as an expression of constants, or <see langword="null"/> where a part of it may be absent.</summary>
  private static IrExpr? Constant(IrType type, object value) {
    if (type.IsStruct) {
      var parts = type.StructType!.Fields.Zip((object[])value, (field, part) => Constant(field.Type, part)).ToList();
      return parts.Contains(null) ? null : new IrStructNew(type, parts!);
    }

    return type.IsOptional ? null : new IrConst(type, value switch {
      bool truth => truth ? 1 : 0,
      ulong word => unchecked((long)word),
      float or double => IrOperators.Bits(type, System.Convert.ToDouble(value, CultureInfo.InvariantCulture)),
      _ => System.Convert.ToInt64(value, CultureInfo.InvariantCulture)
    });
  }

}
