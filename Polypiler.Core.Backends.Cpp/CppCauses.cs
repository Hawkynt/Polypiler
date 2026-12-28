using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Leaves out the inner exceptions of a module that never reads one (#4095): an exception of <c>std</c> has none, and a
/// constructor of the module that only hands one on needs no parameter for it.
/// </summary>
internal sealed class CppCauses : CppMapper {

  /// <summary>The parameters that are left out, by the functions of the constructors and their positions.</summary>
  private readonly HashSet<(string Constructor, int Position)> _dropped = [];

  private CppCauses() {
  }

  /// <summary>The module without the parameters that only hand an inner exception on.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module; the same one where it has no such parameter, or where a value given for one has an effect.</returns>
  public static IrModule Drop(IrModule module) {
    var names = module.Types.OfType<IrClassType>().Where(type => !type.IsLibrary && IrExceptionClass.IsException(type))
      .SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    var constructors = module.Functions.Where(function => names.Contains(function.Name)).ToList();
    var causes = new CppCauses();
    foreach (var constructor in constructors)
      causes._dropped.UnionWith(Enumerable.Range(1, constructor.Parameters.Count - 1)
        .Where(position => constructor.Parameters[position] is { IsReference: false } parameter && CppExceptions.IsException(parameter.Type)).Select(position => (constructor.Name, position)));
    if (causes._dropped.Count == 0)
      return module;

    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.SelectMany(global => global.Initializer is { } value ? IrTree.Nodes(value) : [])).ToList();
    if (nodes.Any(node => node is IrFieldLoad load && load.Field == IrExceptionClass.InnerException || node is IrFunctionRef reference && names.Contains(reference.Function)))
      return module;

    for (var count = -1; count != causes._dropped.Count;) {
      count = causes._dropped.Count;
      foreach (var constructor in constructors)
        causes._dropped.RemoveWhere(dropped => dropped.Constructor == constructor.Name && !causes.IsHandedOn(constructor, constructor.Parameters[dropped.Position]));
    }

    if (causes._dropped.Count == 0 || nodes.Any(node => causes.Given(node).Any(value => !IsWithoutEffect(value))))
      return module;

    return module with {
      Functions = [.. module.Functions.Select(function => function with {
        Parameters = [.. function.Parameters.Where((_, position) => !causes._dropped.Contains((function.Name, position)))],
        // They are those of the last parameters.
        Defaults = [.. function.Defaults.Where((_, position) => !causes._dropped.Contains((function.Name, function.Parameters.Count - function.Defaults.Count + position)))],
        Body = causes.Block(function.Body)
      })]
    };
  }

  /// <summary>Whether an inner exception can be left out: it is a variable, <c>null</c> or a new exception of such values.</summary>
  /// <param name="value">The value.</param>
  public static bool IsWithoutEffect(IrExpr value) => value switch {
    IrNull or IrLocalRef => true,
    IrNew creation => IrExceptionClass.IsLibrary(creation.Constructor) && creation.Arguments.All(IsWithoutEffect),
    _ => IrPurity.IsPure(value)
  };

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression switch {
    IrNew creation when this.Given(creation).Any() => creation with { Arguments = [.. creation.Arguments.Where((_, index) => !this._dropped.Contains((creation.Constructor.Function, index + 1)))] },
    IrCall call when this.Given(call).Any() => call with { Arguments = [.. call.Arguments.Where((_, index) => !this._dropped.Contains((call.Function, index)))] },
    // The variable of a constructor that lost its parameter must not be named any more.
    IrCall { Arguments: [var made, var message, { Type.IsObject: true }] } call when IrExceptionClass.ConstructorOf(call.Function) is { } library
      => call with { Function = IrExceptionClass.Constructor(Owner(library), 1).Function, Arguments = [made, message] },
    _ => expression
  });

  private static IrClassType Owner(IrConstructor constructor) => IrExceptionClass.All.First(type => type.Constructors.Contains(constructor));

  /// <summary>What a node gives for the parameters that are left out.</summary>
  private IEnumerable<IrExpr> Given(IrExpr node) => node switch {
    IrNew creation => creation.Arguments.Where((_, index) => this._dropped.Contains((creation.Constructor.Function, index + 1))),
    IrCall { Arguments: [_, _, { Type.IsObject: true }] } call when IrExceptionClass.ConstructorOf(call.Function) is not null => [call.Arguments[2]],
    IrCall call => call.Arguments.Where((_, index) => this._dropped.Contains((call.Function, index))),
    _ => []
  };

  /// <summary>Whether a constructor names a parameter only where it hands it on for a parameter that is left out, or to the library.</summary>
  private bool IsHandedOn(IrFunction constructor, IrLocal parameter) {
    var nodes = IrTree.Nodes(constructor.Body).ToList();
    bool IsNamed(IrExpr node) => node is IrLocalRef read && read.Local == parameter;
    return nodes.Count(IsNamed) == nodes.OfType<IrCall>().Sum(call => this.Given(call).Count(IsNamed)) && !IrTree.Nodes(constructor.Body).OfType<IrLambda>().Any(lambda => lambda.Captures.Contains(parameter));
  }

}
