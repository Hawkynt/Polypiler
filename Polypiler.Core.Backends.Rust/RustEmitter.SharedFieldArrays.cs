using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>A store that puts an array into a field: a statement of the function, or a call in it whose callee stores the argument.</summary>
    /// <param name="Statement">The statement of the function.</param>
    /// <param name="Value">The array, a variable or the load of a field.</param>
    /// <param name="Field">The field that keeps it.</param>
    /// <param name="Target">The object of the field; <see langword="null"/> where a callee picks it.</param>
    private sealed record Keeping(IrStmt Statement, IrExpr Value, IrField Field, IrExpr? Target);

    /// <summary>A field that holds an array: the field, and its object where the function names it.</summary>
    private readonly record struct FieldPlace(IrField Field, IrExpr? Target);

    private readonly Dictionary<IrField, bool> _fieldsRead = [];

    /// <summary>The functions that run only while an object is made, on that object: the constructors, and the methods only they call on it.</summary>
    private HashSet<string> _making = [];

    /// <summary>The fields whose arrays each function writes the elements of, itself; and those, with what it calls writes.</summary>
    private WrittenFields _ownWrites = new([], []);
    private WrittenFields _allWrites = new([], []);

    /// <summary>The fields each function loads, itself or through what it calls.</summary>
    private Dictionary<string, HashSet<IrField>> _allLoads = [];

    /// <summary>The fields whose elements functions write: of an object somebody else may hold, and of the one a constructor is making.</summary>
    private sealed record WrittenFields(Dictionary<string, HashSet<IrField>> Held, Dictionary<string, HashSet<IrField>> Made);

    /// <summary>
    /// Refuses an array two fields keep, <c>p.k2 = p.k1;</c> or <c>p.k1 = a; p.k2 = a;</c>, or a field and a variable (#4730), that is
    /// written through one of them, or through the variable, while both hold it (#4716): .NET and JavaScript have one array there, the crate a vector per field,
    /// so the write would not reach the other. Two fields nobody writes from then on hold copies that stay alike.
    /// </summary>
    private void RefuseWrittenArraysOfTwoFields(IrModule module) {
      this._making = this.Making(module);
      this.FindFieldWrites(module);
      foreach (var function in module.Functions.Where(function => !this._generalized.ContainsKey(function.Name) && !this._unwritten.Contains(function.Name))) {
        var keepings = this.Keepings(function);
        if (!keepings.Any(keeping => this.PartsFromAnother(function, keeping, keepings) || this.PartsFromItsVariable(function, keeping)))
          continue;

        this._construct = $"the function '{function.Name}'";
        this.Refuse("an array two places keep that is written after");
      }
    }

    /// <summary>Whether a field given an array shares it with another place from then on, and one of the two is written while they do.</summary>
    private bool PartsFromAnother(IrFunction function, Keeping keeping, IReadOnlyList<Keeping> keepings) {
      if (!this.IsFieldRead(keeping.Field))
        return false;

      var place = new FieldPlace(keeping.Field, keeping.Target);
      if (keeping.Value is IrFieldLoad load)
        return new FieldPlace(load.Field, load.Target) != place && this.IsFieldRead(load.Field)
          && this.WrittenWhileShared(function, keeping.Statement, place, new(load.Field, load.Target), []);

      var local = ((IrLocalRef)keeping.Value).Local;
      var names = OtherNames(function, local);
      names.Add(local);
      var statements = IrClosures.Within(function.Body).ToList();
      int At(IrStmt statement) => statements.FindIndex(other => ReferenceEquals(other, statement));
      var here = At(keeping.Statement);
      return keepings.Any(other => !ReferenceEquals(other, keeping) && other.Value is IrLocalRef { Local: var given } && names.Contains(given)
        && (new FieldPlace(other.Field, other.Target) != place || other.Target is null) && this.IsFieldRead(other.Field)
        && At(other.Statement) is var before && before <= here
        && !statements.Skip(before + 1).Take(here - before).Any(statement => statement is IrAssign { Local: var assigned } && names.Contains(assigned))
        && this.WrittenWhileShared(function, keeping.Statement, place, new(other.Field, other.Target), names));
    }

    /// <summary>
    /// Whether a field given the array of a variable, <c>p.k1 = a;</c>, parts from the variable: one of the two is written while both
    /// name the array, and the other, whose vector the write does not reach, is read after that (#4730). A variable read as the
    /// field from there on (<see cref="GivenToFields"/>) names no array of its own any more and parts from nothing.
    /// </summary>
    private bool PartsFromItsVariable(IrFunction function, Keeping keeping) {
      if (keeping is not { Statement: IrFieldStore, Target: { } target, Value: IrLocalRef { Local: var local } } || !this.IsFieldRead(keeping.Field))
        return false;

      var place = new FieldPlace(keeping.Field, target);
      var names = OtherNames(function, local);
      names.Add(local);
      // Whether both name one array still, whether the field misses a write, and whether the variable does.
      var (shared, fieldStale, variableStale) = (true, false, false);
      // A way out of a loop or the function taken while the field misses a write leads past a store behind it.
      var leftStale = false;
      foreach (var (statements, repeats) in Continuation(function.Body, keeping.Statement) ?? [])
        foreach (var statement in statements) {
          var compound = statement is IrBlock || IrTree.Blocks(statement).Count > 0;
          var again = statement is IrFieldStore store && new FieldPlace(store.Field, store.Target) == place ? store : null;
          var readsField = this.ReadsPlace(function, statement, place);
          var readsVariable = again is null && IrTree.Nodes(new IrBlock([statement])).Any(node => node is IrLocalRef { Local: var named } && names.Contains(named));
          if (shared) {
            var (writesVariable, writesField) = this.SidesWritten(function, statement, place, names);
            if (fieldStale && readsField || variableStale && readsVariable || compound && (writesVariable && readsField || writesField && readsVariable))
              return true;
            fieldStale |= writesVariable;
            variableStale |= writesField;
          } else if (fieldStale && readsField || variableStale && readsVariable)
            return true;

          leftStale |= fieldStale && ArrayOwnership.Statements(new IrBlock([statement])).Any(inner => inner is IrReturn or IrThrow or IrBreak or IrContinue);
          if (again is not null)
            (shared, fieldStale, variableStale) = Arrays(again.Value).All(value => value is IrLocalRef { Local: var kept } && ReferenceEquals(kept, local)) ? (true, leftStale, false) : (false, leftStale, variableStale);
          else if (statement is IrAssign { Local: var assigned } && ReferenceEquals(assigned, local))
            (shared, variableStale) = (false, false);
          if (statement is IrReturn or IrThrow or IrBreak or IrContinue) {
            if (statement is IrReturn && !repeats)
              return fieldStale && this.Outlives(function, target);
            break;
          }
        }

      return fieldStale && this.Outlives(function, target);
    }

    /// <summary>Whether somebody may read an object of a function after the function ends.</summary>
    private bool Outlives(IrFunction function, IrExpr target) => !(this.IsMadeHere(function, target) && this.StaysInside(function, target));

    /// <summary>Whether a statement writes the array of a variable, and whether it writes that of a field, itself or through what it calls.</summary>
    private (bool Variable, bool Field) SidesWritten(IrFunction function, IrStmt statement, FieldPlace place, HashSet<IrLocal> names) {
      var written = IrClosures.Within(statement).SelectMany(inner => this.Written(function, inner)).ToList();
      return (written.Any(array => array is IrLocalRef { Local: var local } && names.Contains(local)),
        written.Any(array => this.FieldOf(function, array) is { } load && new FieldPlace(load.Field, load.Target) == place)
          || this.Called(function, statement).Any(callee => this.WritesPlace(this._allWrites, callee, function, place)));
    }

    /// <summary>Whether a statement, or a function it calls, loads the field of a place.</summary>
    private bool ReadsPlace(IrFunction function, IrStmt statement, FieldPlace place)
      => IrTree.Nodes(new IrBlock([statement])).Any(node => node is IrFieldLoad load && new FieldPlace(load.Field, load.Target) == place)
        || this.Called(function, statement).Any(callee => this._allLoads.TryGetValue(callee, out var loads) && loads.Contains(place.Field));

    /// <summary>The functions of the module a statement may call.</summary>
    private IEnumerable<string> Called(IrFunction function, IrStmt statement)
      => IrClosures.Within(statement).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).SelectMany(node => this.Callees(function, node)).Select(callee => callee.Name);

    /// <summary>
    /// Whether the array two places share from a statement on is written before one of them is given another: by what follows the
    /// statement in its function, or, where the objects outlive the call, by any function of the module.
    /// </summary>
    private bool WrittenWhileShared(IrFunction function, IrStmt from, FieldPlace first, FieldPlace second, HashSet<IrLocal> names) {
      if (this.WrittenBehind(function, from, first, second, names) is { } written)
        return written;

      var fresh = this.IsMadeHere(function, first.Target) && this.IsMadeHere(function, second.Target);
      if (fresh && this.StaysInside(function, first.Target!) && this.StaysInside(function, second.Target!))
        return false;

      return this._module.Functions.Any(other => (!fresh || other.Name != function.Name) && (this.WritesPlace(this._ownWrites, other.Name, function, first) || this.WritesPlace(this._ownWrites, other.Name, function, second)));
    }

    /// <summary>
    /// Whether what follows a statement in its function writes the array two places share from it on; <see langword="false"/> where one
    /// of the two is given another array before, <see langword="null"/> where they may share it still when the function ends.
    /// </summary>
    private bool? WrittenBehind(IrFunction function, IrStmt from, FieldPlace first, FieldPlace second, HashSet<IrLocal> names) {
      // A store that gives a place another array ends the sharing only where nothing before it may have left for a place behind it.
      var left = false;
      foreach (var (statements, repeats) in Continuation(function.Body, from) ?? []) {
        foreach (var statement in statements) {
          if (statement is IrFieldStore store && !left && Ends(function, from, store, first, second, names)) {
            if (repeats)
              break;
            return false;
          }

          if (this.WritesShared(function, statement, first, second, names))
            return true;
          if (statement is IrReturn && !repeats)
            return null;
          if (statement is IrReturn or IrThrow or IrBreak or IrContinue) {
            left |= !repeats;
            break;
          }

          left |= !repeats && ArrayOwnership.Statements(new IrBlock([statement])).Any(inner => inner is IrReturn or IrThrow or IrBreak or IrContinue);
        }
      }

      return null;
    }

    /// <summary>
    /// Whether a store gives one of two places another array than the one they share since a statement, which the second held before
    /// it: <c>p.k1 = [7, 8];</c>, or the variable of an exchange, <c>const t = p.k1; p.k1 = p.k2; p.k2 = t;</c>.
    /// </summary>
    private static bool Ends(IrFunction function, IrStmt from, IrFieldStore store, FieldPlace first, FieldPlace second, HashSet<IrLocal> names) {
      var given = new FieldPlace(store.Field, store.Target);
      return (given == first || given == second) && Arrays(store.Value).All(value => value switch {
        IrFieldLoad load => load.Field != first.Field && load.Field != second.Field,
        IrLocalRef { Local: var local } => !names.Contains(local) && !MayName(local),
        _ => true
      });

      bool MayName(IrLocal local) {
        var same = OtherNames(function, local);
        same.Add(local);
        var after = false;
        foreach (var statement in IrClosures.Within(function.Body)) {
          after |= ReferenceEquals(statement, from);
          var value = statement switch {
            IrDeclare { Local: var declared, Initializer: { } initial } when same.Contains(declared) => initial,
            IrAssign { Local: var assigned, Value: var next } when same.Contains(assigned) => next,
            _ => null
          };
          if (value is not null && Arrays(value).OfType<IrFieldLoad>().Any(load => load.Field == second.Field || after && load.Field == first.Field))
            return true;
        }

        return false;
      }
    }

    /// <summary>
    /// The statements that may run after one of a block, in order: those behind it in its own block, then those behind each statement
    /// around it, the body of a loop around it run again first - which the loop may also leave without. <see langword="null"/>
    /// where the block does not hold the statement.
    /// </summary>
    private static List<(IReadOnlyList<IrStmt> Statements, bool Repeats)>? Continuation(IrBlock block, IrStmt from) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        if (ReferenceEquals(statement, from))
          return [([.. block.Statements.Skip(index + 1)], false)];

        foreach (var inner in statement is IrBlock nested ? [nested] : IrTree.Blocks(statement))
          if (Continuation(inner, from) is { } found) {
            if (statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence)
              found.AddRange(IrTree.Blocks(statement).Select(body => (body.Statements, true)));
            found.Add(([.. block.Statements.Skip(index + 1)], false));
            return found;
          }
      }

      return null;
    }

    /// <summary>Whether a statement, or a function it calls, writes the elements of an array one of two fields holds or a variable names.</summary>
    private bool WritesShared(IrFunction function, IrStmt statement, FieldPlace first, FieldPlace second, HashSet<IrLocal> names) {
      foreach (var inner in IrClosures.Within(statement)) {
        if (this.Written(function, inner).Any(array => array is IrLocalRef { Local: var local } && names.Contains(local) || this.FieldOf(function, array) is { } load && (load.Field == first.Field || load.Field == second.Field)))
          return true;
        if (IrTree.Expressions(inner).SelectMany(IrTree.Nodes).SelectMany(node => this.Callees(function, node))
            .Any(callee => this.WritesPlace(this._allWrites, callee.Name, function, first) || this.WritesPlace(this._allWrites, callee.Name, function, second)))
          return true;
      }

      return false;
    }

    /// <summary>
    /// Whether a function may write the array of a place of another function: what is written of an object being made, the tables a
    /// constructor computes (block/twofish.js), counts only where that function is making the object of the place itself.
    /// </summary>
    private bool WritesPlace(WrittenFields writes, string writer, IrFunction function, FieldPlace place)
      => writes.Held.TryGetValue(writer, out var held) && held.Contains(place.Field)
        || this._making.Contains(function.Name) && IsSelf(function, place.Target) && this.MakesOne(writer, function) && writes.Made.TryGetValue(writer, out var made) && made.Contains(place.Field);

    /// <summary>Whether two functions that run while an object is made may make the same one: fields of two classes may be equal, <c>SBOX3</c> of stream/tsc-4.js.</summary>
    private bool MakesOne(string writer, IrFunction function)
      => this._module.Functions.FirstOrDefault(other => other.Name == writer)?.Parameters.FirstOrDefault()?.Type.ClassType is not { } other
        || function.Parameters[0].Type.ClassType is not { } own || own.DerivesFrom(other) || other.DerivesFrom(own);

    private static bool IsSelf(IrFunction function, IrExpr? target)
      => target is IrLocalRef { Local: var local } && ReferenceEquals(local, function.Parameters.FirstOrDefault());

    /// <summary>The load of the field whose array an expression names, itself or through a variable declared with it.</summary>
    private IrFieldLoad? FieldOf(IrFunction function, IrExpr array)
      => array as IrFieldLoad ?? (array is IrLocalRef { Local: var local } && this._arrays.TryGetValue(function.Name, out var facts) ? facts.FieldAliases.GetValueOrDefault(local) : null);

    /// <summary>The arrays whose elements a statement writes, itself or by giving them to a function that writes its parameter.</summary>
    private List<IrExpr> Written(IrFunction function, IrStmt statement) {
      var written = new List<IrExpr>();
      this.WritesArray(statement, array => {
        written.AddRange(Arrays(array));
        return false;
      });
      foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes))
        if (node is IrMethodCall or IrNew)
          foreach (var (name, arguments, offset) in this.Callees(function, node))
            if (this._arrays.TryGetValue(name, out var facts))
              written.AddRange(arguments.Where((_, index) => facts.MutableParameters.Contains(index + offset)).SelectMany(Arrays));
      return written;
    }

    /// <summary>The functions of the module a node may call, each with its arguments and the position of the first among the parameters.</summary>
    private IEnumerable<(string Name, IReadOnlyList<IrExpr> Arguments, int Offset)> Callees(IrFunction function, IrExpr node) => node switch {
      IrCall call => [(call.Function, call.Arguments, 0)],
      IrMethodCall method => Implementations(method, this._classes).Where(name => this.MayRun(method, name, function)).Select(name => (name, method.Arguments, method.Target is null ? 0 : 1)),
      IrNew creation => [(creation.Constructor.Function, creation.Arguments, 1)],
      _ => []
    };

    /// <summary>The variables and loads an array expression may give: each branch of a choice, the value of a block.</summary>
    private static IEnumerable<IrExpr> Arrays(IrExpr value) => value switch {
      IrConditional choice => Arrays(choice.WhenTrue).Concat(Arrays(choice.WhenFalse)),
      IrBlockValue { Value: var inner } => Arrays(inner),
      _ => [value]
    };

    /// <summary>The constructors, and the methods every call of which is one on the object a constructor is making.</summary>
    private HashSet<string> Making(IrModule module) {
      var constructors = this._classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
      var calls = new List<(string Callee, IrFunction Caller, bool OnSelf)>();
      foreach (var function in module.Functions)
        foreach (var node in IrClosures.Within(function.Body).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes)) {
          var receiver = node is IrMethodCall { Target: var target } ? target : node is IrCall { Arguments: [var first, ..] } ? first : null;
          calls.AddRange(this.Callees(function, node).Select(callee => (callee.Name, function, IsSelf(function, receiver))));
          if (node is IrFunctionRef reference)
            calls.Add((reference.Function, function, false));
          else if (node is IrBoundMethod bound)
            calls.AddRange(Implementations(bound.Method, this._classes).Append(bound.Method.Function).Select(name => (name, function, false)));
        }

      var making = calls.Select(call => call.Callee).Concat(constructors).ToHashSet(StringComparer.Ordinal);
      while (making.RemoveWhere(name => !constructors.Contains(name) && calls.Any(call => call.Callee == name && !(call.OnSelf && making.Contains(call.Caller.Name)))) > 0) {
      }

      return making;
    }

    /// <summary>Finds the fields whose arrays every function writes the elements of, itself and, a fixed point, through what it calls.</summary>
    private void FindFieldWrites(IrModule module) {
      this._ownWrites = new(new(StringComparer.Ordinal), new(StringComparer.Ordinal));
      var callees = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
      var ownLoads = new Dictionary<string, HashSet<IrField>>(StringComparer.Ordinal);
      foreach (var function in module.Functions) {
        var statements = IrClosures.Within(function.Body).ToList();
        var loads = statements.SelectMany(statement => this.Written(function, statement)).Select(array => this.FieldOf(function, array)).OfType<IrFieldLoad>()
          .ToLookup(load => this._making.Contains(function.Name) && IsSelf(function, load.Target), load => load.Field);
        this._ownWrites.Held[function.Name] = [.. loads[false]];
        this._ownWrites.Made[function.Name] = [.. loads[true]];
        ownLoads[function.Name] = [.. IrTree.Nodes(function.Body).OfType<IrFieldLoad>().Select(load => load.Field)];
        callees[function.Name] = [.. statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).SelectMany(node => this.Callees(function, node)).Select(callee => callee.Name)];
      }

      this._allWrites = new(Closed(this._ownWrites.Held), Closed(this._ownWrites.Made));
      this._allLoads = Closed(ownLoads);

      Dictionary<string, HashSet<IrField>> Closed(Dictionary<string, HashSet<IrField>> own) {
        var all = own.ToDictionary(pair => pair.Key, pair => pair.Value.ToHashSet(), StringComparer.Ordinal);
        for (var changed = true; changed;) {
          changed = false;
          foreach (var (name, called) in callees)
            foreach (var callee in called.Where(all.ContainsKey)) {
              var before = all[name].Count;
              all[name].UnionWith(all[callee]);
              changed |= all[name].Count != before;
            }
        }

        return all;
      }
    }

    /// <summary>Every array a function puts into a field, by a store or by a call whose callee stores it.</summary>
    private List<Keeping> Keepings(IrFunction function) {
      var keepings = new List<Keeping>();
      foreach (var statement in IrClosures.Within(function.Body)) {
        if (statement is IrFieldStore { Field.Type.IsArray: true, Target.Type.IsObject: true } store)
          keepings.AddRange(Arrays(store.Value).Where(Shares).Select(value => new Keeping(statement, value, store.Field, store.Target)));
        foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes))
          foreach (var (name, arguments, offset) in this.Callees(function, node))
            for (var index = 0; index < arguments.Count; ++index)
              if (arguments[index].Type.IsArray && Arrays(arguments[index]).Where(Shares).ToList() is { Count: > 0 } values)
                foreach (var field in this.KeptIn(name, index + offset, []))
                  keepings.AddRange(values.Select(value => new Keeping(statement, value, field, null)));
      }

      return keepings;

      static bool Shares(IrExpr value) => value is IrLocalRef or IrFieldLoad { Target.Type.IsObject: true };
    }

    /// <summary>The fields a function stores the array of one of its parameters in, itself or through a function it gives it to.</summary>
    private HashSet<IrField> KeptIn(string name, int position, HashSet<(string, int)> seen) {
      if (!seen.Add((name, position)) || this._module.Functions.FirstOrDefault(other => other.Name == name) is not { } function || position >= function.Parameters.Count)
        return [];

      var parameter = function.Parameters[position];
      bool Names(IrExpr value) => Arrays(value).Any(array => array is IrLocalRef { Local: var local } && ReferenceEquals(local, parameter));
      var fields = new HashSet<IrField>();
      foreach (var statement in IrClosures.Within(function.Body)) {
        if (statement is IrFieldStore { Target.Type.IsObject: true } store && Names(store.Value))
          fields.Add(store.Field);
        foreach (var (callee, arguments, offset) in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).SelectMany(node => this.Callees(function, node)))
          for (var index = 0; index < arguments.Count; ++index)
            if (Names(arguments[index]))
              fields.UnionWith(this.KeptIn(callee, index + offset, seen));
      }

      return fields;
    }

    private bool IsFieldRead(IrField field) {
      if (!this._fieldsRead.TryGetValue(field, out var read))
        this._fieldsRead[field] = read = this.FieldRead(field);
      return read;
    }

    /// <summary>Whether an object is one the function makes: a variable declared with a construction and given nothing else.</summary>
    private bool IsMadeHere(IrFunction function, IrExpr? target)
      => target is IrLocalRef { Local: var local } && !function.Parameters.Contains(local)
        && IrClosures.Within(function.Body).ToList() is var statements
        && !statements.Any(statement => statement is IrAssign { Local: var assigned } && assigned == local)
        && statements.OfType<IrDeclare>().Where(declare => declare.Local == local).ToList() is [{ Initializer: { } made }]
        && (made is IrNew || made is IrCall call && call.Function.StartsWith(ObjectLowering.NewPrefix, StringComparison.Ordinal));

    /// <summary>Whether nothing holds an object of a function after it ends: each use of its variable reads or writes a field.</summary>
    private bool StaysInside(IrFunction function, IrExpr target) {
      bool Names(IrExpr value) => value is IrLocalRef { Local: var local } && local == ((IrLocalRef)target).Local;
      return IrClosures.Within(function.Body).All(statement => IrTree.Expressions(statement).All(root => !Names(root) || statement is IrFieldStore store && ReferenceEquals(store.Target, root))
        && IrTree.Expressions(statement).SelectMany(IrTree.Nodes).All(node => node is IrFieldLoad || !IrTree.Operands(node).Any(Names)));
    }

  }

}
