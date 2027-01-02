using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The parameters that may be a table of rows (#4799): <c>lookup8(T, a, b)</c>. Each belongs to a function nothing but calls of
/// the module reaches, and keeps the array it is given. Where every call gives it a table of one shape and the function only
/// reads it, which <see cref="CppTables"/> decides, it is a reference to the constant, whose lengths the compiler knows.
/// A table of numbers is a view instead (<see cref="CppTableViews"/>).
/// </summary>
internal sealed class CppTableParameters {

  /// <summary>What each parameter is given, with the function that gives it.</summary>
  public Dictionary<(string Function, IrLocal Local), List<(string Function, IrExpr Value)>> Given { get; } = [];

  /// <summary>Finds the parameters of a module.</summary>
  /// <param name="module">The module.</param>
  public CppTableParameters(IrModule module) {
    if (!module.Functions.Any(function => function.Parameters.Any(HasRows)))
      return;

    var known = CppTableViews.Called(module);
    var functions = module.Functions.Where(function => known.Contains(function.Name) && !function.IsAsync && !IrSequences.IsIterator(function) && function.Parameters.Any(HasRows)).ToDictionary(function => function.Name);
    foreach (var function in functions.Values) {
      var hidden = CppWordFacts.Hidden(function);
      hidden.UnionWith(CppTables.Statements(function.Body).OfType<IrAssign>().Select(assign => assign.Local));
      foreach (var parameter in function.Parameters.Where(parameter => HasRows(parameter) && !hidden.Contains(parameter)))
        this.Given[(function.Name, parameter)] = [];
    }

    foreach (var caller in module.Functions)
      foreach (var call in IrTree.Nodes(caller.Body))
        if (CppWordFacts.Callee(call) is { } name && functions.TryGetValue(name, out var called))
          foreach (var (parameter, argument) in called.Parameters.Skip(CppTableViews.First(call)).Zip(CppTableViews.Arguments(call)))
            if (this.Given.TryGetValue((name, parameter), out var given))
              given.Add((caller.Name, argument));
  }

  /// <summary>Whether a variable holds an array or a list of rows itself.</summary>
  public static bool HasRows(IrLocal local) => local is { IsReference: false, Type: { IsArray: true } or { IsList: true } } && local.Type.Element is { IsArray: true } or { IsList: true };

}
