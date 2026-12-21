using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The module with the variables that name a field's array (<c>var s = this._s;</c>) read as the field itself
    /// wherever the function touches the field otherwise while they live - reads it, calls what reads or writes its
    /// elements: the cell is borrowed where each use stands, as a read of the field is, rather than for the variable's
    /// whole life, which such a touch would find held. Only where nothing replaces the field's array while the variable
    /// lives - no store of the field in the function or in what it calls - so the variable and the field name one array,
    /// as .NET has it; the variable never given another array, its object never another object, and no plain struct,
    /// whose borrow ends at the variable's last use.
    /// </summary>
    private IrModule ReborrowedFieldAliases(IrModule module) {
      var stored = FieldsStored(module, this._classes);
      var functions = module.Functions.Select(function => this.Reborrowed(function, stored)).ToList();
      return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
    }

    /// <summary>A function with the variables of fields it touches otherwise read as the fields (<see cref="ReborrowedFieldAliases"/>).</summary>
    private IrFunction Reborrowed(IrFunction function, IReadOnlyDictionary<string, HashSet<IrField>?> stored) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      var captured = IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures).ToHashSet(ReferenceEqualityComparer.Instance);
      var assigned = statements.OfType<IrAssign>().Select(assign => (object)assign.Local).ToHashSet(ReferenceEqualityComparer.Instance);
      var aliases = new Dictionary<IrLocal, IrFieldLoad>(ReferenceEqualityComparer.Instance);
      var binds = statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).OfType<IrBind>().ToList();
      IrFieldLoad? Named(IrLocal local, IrExpr? value)
        => local.Type.IsArray && value is IrFieldLoad { Target: IrLocalRef { Local: var owner, Type.IsObject: true } } load && !this.IsPlain(owner.Type)
          && !assigned.Contains(local) && !assigned.Contains(owner) && !captured.Contains(local) && !function.Parameters.Contains(local) ? load : null;

      // A variable declared with the field, or bound to it once inside an expression - an operand read twice -
      // and declared with no value: what follows its declaration, or the whole function, may touch the field.
      var candidates = new List<(IrLocal Local, IrFieldLoad Load, IrBlock Scope)>();
      foreach (var declare in statements.OfType<IrDeclare>())
        if (Named(declare.Local, declare.Initializer) is { } load && statements.OfType<IrDeclare>().Count(other => ReferenceEquals(other.Local, declare.Local)) == 1
            && !binds.Any(bind => ReferenceEquals(bind.Local, declare.Local)))
          candidates.Add((declare.Local, load, new IrBlock(Following(function.Body, declare.Local) ?? [])));
      foreach (var bind in binds)
        if (Named(bind.Local, bind.Value) is { } load && binds.Count(other => ReferenceEquals(other.Local, bind.Local)) == 1
            && statements.OfType<IrDeclare>().All(declare => !ReferenceEquals(declare.Local, bind.Local) || declare.Initializer is null))
          candidates.Add((bind.Local, load, function.Body));

      foreach (var (local, load, scope) in candidates) {
        var nodes = IrTree.Nodes(scope).ToList();
        var touches = nodes.Any(node => node is IrFieldLoad other && other.Field == load.Field || node is IrMethodCall or IrInvoke
          || node is IrCall call && (this.FieldsTouched(call.Function) is not { } fields || fields.Contains(load.Field)));
        var replaced = ArrayOwnership.Statements(scope).Any(statement => statement is IrFieldStore store && store.Field == load.Field)
          || nodes.Any(node => node is IrInvoke
            || node is IrCall call && stored.TryGetValue(call.Function, out var fields) && (fields is null || fields.Contains(load.Field))
            || node is IrMethodCall method && Implementations(method, this._classes).Any(name => !stored.TryGetValue(name, out var fields) || fields is null || fields.Contains(load.Field)));
        if (touches && !replaced)
          aliases[local] = load;
      }

      if (aliases.Count == 0)
        return function;

      var body = AliasSpecialization.Rewrite(Without(function.Body, aliases), expression => expression switch {
        IrLocalRef reference when aliases.TryGetValue(reference.Local, out var field) => field,
        IrBind bind when aliases.ContainsKey(bind.Local) => bind.Value,
        _ => expression
      });
      return function with { Body = body, Locals = [.. function.Locals.Where(local => !aliases.ContainsKey(local))] };
    }

    /// <summary>A block without the declarations of the variables.</summary>
    private static IrBlock Without(IrBlock block, IReadOnlyDictionary<IrLocal, IrFieldLoad> aliases) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        if (statement is IrDeclare declare && aliases.ContainsKey(declare.Local))
          continue;

        statements.Add(statement switch {
          IrBlock nested => Without(nested, aliases),
          _ when IrTree.Blocks(statement) is { Count: > 0 } blocks => IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(inner => Without(inner, aliases))]),
          _ => statement
        });
      }

      return new IrBlock(statements);
    }

    /// <summary>The functions a call that selects its method by its object may run: those of every method of its slot.</summary>
    private static IEnumerable<string> Implementations(IrMethodCall call, IEnumerable<IrClassType> classes)
      => classes.SelectMany(type => type.Methods).Where(method => ReferenceEquals(method.Root, call.Method.Root)).Select(method => method.Function).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The fields every function stores, itself or through the functions it calls, a fixed point; <see langword="null"/>
    /// where it calls a function value, which may store any. A call that selects its method by its object stores what
    /// any method of its slot does.
    /// </summary>
    private static Dictionary<string, HashSet<IrField>?> FieldsStored(IrModule module, IEnumerable<IrClassType> classes) {
      var stored = module.Functions.ToDictionary(function => function.Name,
        function => IrTree.Nodes(function.Body).Any(node => node is IrInvoke) ? null
          : (HashSet<IrField>?)ArrayOwnership.Statements(function.Body).OfType<IrFieldStore>().Select(store => store.Field).ToHashSet(),
        StringComparer.Ordinal);
      for (var changed = true; changed;) {
        changed = false;
        foreach (var function in module.Functions) {
          if (stored[function.Name] is not { } own)
            continue;

          var callees = IrTree.Nodes(function.Body).SelectMany(node => node switch {
            IrCall call => [call.Function],
            IrMethodCall method => Implementations(method, classes),
            _ => Enumerable.Empty<string>()
          }).Where(stored.ContainsKey);
          foreach (var callee in callees) {
            if (stored[callee] is not { } theirs) {
              stored[function.Name] = null;
              changed = true;
              break;
            }

            var before = own.Count;
            own.UnionWith(theirs);
            changed |= own.Count != before;
          }
        }
      }

      return stored;
    }

  }

}
