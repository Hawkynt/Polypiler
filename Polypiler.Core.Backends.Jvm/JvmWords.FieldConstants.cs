using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

internal static partial class JvmWords {

  /// <summary>
  /// Writes a constant where a method reads the field of its object that holds it (#3645): a field of BigInt whose name is
  /// in capitals, as JavaScript marks a constant, and to which only the constructors of its class give a number, all the
  /// same one. The field stays for Java code, as a global with a constant does.
  /// </summary>
  /// <param name="values">The numbers by the names of the fields.</param>
  /// <param name="instances">The constructors and the methods that are called on an object.</param>
  internal sealed class FieldConstants(IReadOnlyDictionary<string, IrBigConst> values, IReadOnlySet<string> instances) : Mapper {

    /// <summary>The object of the function at hand; <see langword="null"/> where it has none.</summary>
    private IrLocal? _receiver;

    /// <summary>The module with the constants.</summary>
    /// <param name="module">The module, its small functions written where they are called.</param>
    public static IrModule Run(IrModule module) {
      var types = module.Types.OfType<IrClassType>().ToList();
      var fields = module.Types.SelectMany(type => type.Fields.Select(field => (Type: type, Field: field))).Where(pair => IsNamedAsConstant(pair.Field.Name)).GroupBy(pair => pair.Field.Name, StringComparer.Ordinal).ToList();
      if (fields.Count == 0)
        return module;

      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var stores = module.Functions.SelectMany(function => JvmWordWalk.Statements(function.Body)).OfType<IrFieldStore>().ToLookup(store => store.Field.Name, StringComparer.Ordinal);
      var referenced = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrRef>().Select(reference => reference.Place).OfType<IrFieldLoad>().Select(place => place.Field.Name).ToHashSet(StringComparer.Ordinal);
      var constructors = types.SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
      // An object some of whose constructors do not run has a field without its number.
      var skipped = types.Where(type => type.Constructors.Any(constructor => constructor.SkipsBase)).SelectMany(BasesOf).SelectMany(type => type.Fields).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
      var values = new Dictionary<string, IrBigConst>(StringComparer.Ordinal);
      foreach (var field in fields)
        if (!referenced.Contains(field.Key) && !skipped.Contains(field.Key) && ValueOf(field.Key, [.. field], stores[field.Key].Count(), functions, constructors) is { } value)
          values.Add(field.Key, value);
      if (values.Count == 0)
        return module;

      var mapper = new FieldConstants(values, types.SelectMany(type => type.Methods.Where(method => !method.IsStatic).Select(method => method.Function)).Concat(constructors).ToHashSet(StringComparer.Ordinal));
      return module with { Functions = [.. module.Functions.Select(mapper.Function)] };
    }

    private static IEnumerable<IrClassType> BasesOf(IrClassType type) {
      for (var parent = type.Base; parent is not null; parent = parent.Base)
        yield return parent;
    }

    /// <summary>Whether a name has a capital letter and no small one.</summary>
    internal static bool IsNamedAsConstant(string name) => name.Any(char.IsAsciiLetterUpper) && name.All(letter => char.IsAsciiLetterUpper(letter) || char.IsAsciiDigit(letter) || letter == '_');

    /// <summary>The number every constructor gives a field before anything can read it; <see langword="null"/> where that is not sure.</summary>
    private static IrBigConst? ValueOf(string name, IReadOnlyList<(IrTypeDeclaration Type, IrField Field)> fields, int stores, Dictionary<string, IrFunction> functions, HashSet<string> constructors) {
      IrBigConst? value = null;
      var found = 0;
      foreach (var (type, field) in fields) {
        if (!field.Type.IsBigInt || type is not IrClassType { IsRecord: false, Constructors: { Count: > 0 } own } owner || owner.PropertyOf(field) is not null)
          return null;
        foreach (var constructor in own) {
          var function = functions[constructor.Function];
          var receiver = function.Parameters[0];
          // The first store may be the default of the field; what counts is the last one.
          var statements = function.Body.Statements.ToList();
          var last = statements.FindLastIndex(Stores);
          if (last < 0 || statements[last] is not IrFieldStore { Value: IrBigConst constant } || value is not null && value.Value != constant.Value || !statements.Take(last).All(statement => IsQuiet(statement, receiver, functions, constructors, name)))
            return null;
          value = constant;
          found += statements.Count(Stores);

          bool Stores(IrStmt statement) => statement is IrFieldStore { Field.Name: var stored, Target: IrLocalRef { Local: var target } } && stored == name && target == receiver;
        }
      }

      return found == stores ? value : null;
    }

    /// <summary>Whether a statement of a constructor neither reads a field nor hands the object to code that could, the constructors of its base classes aside, of which the same holds.</summary>
    private static bool IsQuiet(IrStmt statement, IrLocal receiver, Dictionary<string, IrFunction> functions, HashSet<string> constructors, string name) {
      var nodes = IrTree.Nodes(new IrBlock([statement])).ToList();
      if (nodes.Any(node => node is IrFieldLoad load && load.Field.Name == name))
        return false;

      // Every other place that names the object could give it to somebody.
      var named = nodes.Count(node => node is IrLocalRef { Local: var local } && local == receiver);
      var known = nodes.Count(node => node is IrFieldLoad { Target: IrLocalRef { Local: var local } } && local == receiver) + JvmWordWalk.Statements(new IrBlock([statement])).Count(inside => inside is IrFieldStore { Target: IrLocalRef { Local: var local } } && local == receiver);
      foreach (var call in nodes.OfType<IrCall>().Where(call => constructors.Contains(call.Function) && call.Arguments is [IrLocalRef { Local: var local }, ..] && local == receiver)) {
        var called = functions[call.Function];
        if (called.Body.Statements.All(inner => IsQuiet(inner, called.Parameters[0], functions, constructors, name)))
          ++known;
      }

      return named == known;
    }

    private IrFunction Function(IrFunction function) {
      this._receiver = instances.Contains(function.Name) ? function.Parameters[0] : null;
      return function with { Body = this.Block(function.Body) };
    }

    protected override IrExpr Value(IrExpr expression)
      => expression is IrFieldLoad { Field: var field, Target: IrLocalRef { Local: var target } } && target == this._receiver && values.TryGetValue(field.Name, out var value) ? value with { Origins = expression.Origins } : Constants.Folded(this.Inside(expression));

  }

}
