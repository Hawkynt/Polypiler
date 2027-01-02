using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// Refuses an array a field is given from a parameter, <c>this.data = data</c>, where a caller still names the array
    /// after the call and one side writes it (#2631): .NET shares the one array between the field and the caller's
    /// variable, the field's vector is a copy of it, and a write on either side would not reach the other. A caller that
    /// passes a new array, the result of a call, or its variable at its last use gives the array away; one where neither
    /// the variable after the call nor the field is ever written keeps two arrays that stay alike.
    /// </summary>
    private void RefuseDivergingKeptArray(IrFieldStore store) {
      if (store.Field.Type.IsArray && store.Value is IrLocalRef { Local: var parameter } && this._function.Parameters.Contains(parameter)
          && this.FieldRead(store.Field) && this.MayDiverge(this._function.Name, this._function.Parameters.ToList().IndexOf(parameter), store.Field, []))
        this.Refuse("an array a field keeps that its caller writes after");
    }

    /// <summary>
    /// Whether a function that may run reads a field: one that is no method, or a method a call names or a call that selects its
    /// method by its object may run. A field nobody reads shows neither side's writes, whatever the caller does with the array it
    /// gave (hash/chc.js, whose block cipher instance takes the key on a slot only the hash's own, never-read property fills, #2856).
    /// </summary>
    private bool FieldRead(IrField field) {
      var methods = this._classes.SelectMany(type => type.Methods).Select(method => method.Function).ToHashSet(StringComparer.Ordinal);
      bool Loads(IrFunction function) => IrClosures.Within(function.Body).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes)
        .Any(node => node is IrFieldLoad load && load.Field == field);
      bool Runs(IrFunction function) => !methods.Contains(function.Name)
        || this._module.Functions.Any(caller => IrClosures.Within(caller.Body).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).Any(node => node switch {
          IrCall call => call.Function == function.Name,
          IrMethodCall method => this.MayRun(method, function.Name, caller),
          _ => false
        }));
      return this._module.Functions.Any(function => Loads(function) && Runs(function));
    }

    /// <summary>Whether a caller of a function passes, at a position, an array it still names after the call while it or the field is written.</summary>
    private bool MayDiverge(string function, int position, IrField field, HashSet<(string, int)> seen) {
      if (!seen.Add((function, position)))
        return false;

      foreach (var caller in this._module.Functions)
        foreach (var statement in IrClosures.Within(caller.Body))
          foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
            var argument = node switch {
              IrCall call when call.Function == function && position < call.Arguments.Count => call.Arguments[position],
              IrMethodCall method when position > 0 && position - 1 < method.Arguments.Count && this.MayRun(method, function, caller)
                => method.Arguments[position - 1],
              _ => null
            };
            if (argument is not null && this.Diverges(caller, statement, argument, field, seen))
              return true;
          }

      return false;
    }

    /// <summary>Whether an argument is an array its caller, or the caller's caller, names after the call while one side writes it.</summary>
    private bool Diverges(IrFunction caller, IrStmt call, IrExpr argument, IrField field, HashSet<(string, int)> seen) {
      switch (argument) {
        // A copy a view makes is a new array too, `v.slice(0, n)` of a typed array (#3904, asymmetric/hqc.js).
        case IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewToArray } or IrCall or IrMethodCall or IrNull:
          return false;
        // A copy of part of an array, key.slice(0, n), is a new one (modes/ede.js, #3286).
        case IrIntrinsic { Op: IrIntrinsicOp.ViewToArray } or IrCollection { Op: IrCollectionOp.ListCopyToArray }:
          return false;
        case IrBlockValue { Value: var value }:
          return this.Diverges(caller, call, value, field, seen);
        case IrConditional choice:
          return this.Diverges(caller, call, choice.WhenTrue, field, seen) || this.Diverges(caller, call, choice.WhenFalse, field, seen);
        case IrLocalRef { Local: var local }:
          if (caller.Parameters.Contains(local) && this.MayDiverge(caller.Name, caller.Parameters.ToList().IndexOf(local), field, seen))
            return true;
          // Another variable of the caller that names the array, `const b = a;`, may write it, or read what the field writes, after the
          // call as the argument itself may (#3747).
          var others = OtherNames(caller, local);
          if (others.Count > 0 && NamedAfter(caller, call, others)
              && (this.WrittenAfter(caller, call, array => array is IrLocalRef { Local: var other } && others.Contains(other)) || this.FieldWritten(field)))
            return true;
          // At its last use, also where the call reads it before in an argument that runs first (#3170).
          if (Moves.IsLast(caller.Body, call, local) || Moves.IsLastAfterEarlierArguments(caller.Body, call, local, argument, this.FunctionsByName()))
            return false;

          bool Names(IrExpr array) => array is IrLocalRef { Local: var other } && ReferenceEquals(other, local);
          return this.WrittenAfter(caller, call, Names) || this.FieldWritten(field);
        case IrFieldLoad load:
          return this.FieldWritten(load.Field) || this.FieldWritten(field);
        case IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef { Local: var list }, ..] } when !caller.Parameters.Contains(list):
          return this.ListElementDiverges(caller, call, list) || this.FieldWritten(field);
        case IrGlobalRef { Global: var global }:
          // A table of the module nobody writes, kept by objects that never write it either (ecc/bacon-shor-code.js, hash/cubehash.js).
          return !this.IsUnwrittenTable(global) || this.FieldWritten(field);
        case IrConstRef:
          // The same of a table that is a constant (#4935).
          return this.FieldWritten(field);
        default:
          return true;
      }
    }

    /// <summary>The other variables of a function that are given an array a variable names, or give it theirs, directly or through one another.</summary>
    private static HashSet<IrLocal> OtherNames(IrFunction function, IrLocal local) {
      var pairs = IrClosures.Within(function.Body).Select(statement => statement switch {
        IrDeclare { Local: var declared, Initializer: IrLocalRef { Local: var named } } => (Given: declared, Named: named),
        IrAssign { Local: var assigned, Value: IrLocalRef { Local: var named } } => (Given: assigned, Named: named),
        _ => default((IrLocal Given, IrLocal Named)?)
      }).OfType<(IrLocal Given, IrLocal Named)>().ToList();
      var names = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance) { local };
      for (var before = 0; before != names.Count;) {
        before = names.Count;
        foreach (var (given, named) in pairs)
          if (names.Contains(given) || names.Contains(named))
            names.UnionWith([given, named]);
      }

      names.Remove(local);
      return names;
    }

    /// <summary>Whether a function names one of some variables in a statement after another, or in a loop around it.</summary>
    private static bool NamedAfter(IrFunction function, IrStmt after, HashSet<IrLocal> locals) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      var at = statements.FindIndex(statement => ReferenceEquals(statement, after));
      return at < 0 || statements.Where((statement, index) => index > at
          || statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence && ArrayOwnership.Statements(new IrBlock([statement])).Contains(after))
        .Any(statement => IrTree.Nodes(new IrBlock([statement])).Any(node => node is IrLocalRef { Local: var named } && locals.Contains(named)));
    }

    /// <summary>
    /// Whether an element of a local list of arrays handed over may part from the field's copy (#3807, asymmetric/sike.js's
    /// <c>ladder3pt(pk[0], ..)</c>): the function writes an array of the list after the call - through an element of it, a
    /// variable given one, or a call that writes such an argument - or names the list other than to read an element of it.
    /// </summary>
    private bool ListElementDiverges(IrFunction caller, IrStmt call, IrLocal list) {
      static bool Element(IrExpr expression, IrLocal list)
        => expression is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef { Local: var read }, ..] } && ReferenceEquals(read, list);
      var nodes = IrClosures.Within(caller.Body).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).ToList();
      if (nodes.Count(node => node is IrLocalRef { Local: var named } && ReferenceEquals(named, list)) != nodes.Count(node => Element(node, list)))
        return true;

      var aliases = IrClosures.Within(caller.Body).Select(statement => statement switch {
        IrDeclare { Local: var declared, Initializer: { } initial } when Element(initial, list) => declared,
        IrAssign { Local: var assigned, Value: var given } when Element(given, list) => assigned,
        _ => null
      }).OfType<IrLocal>().ToHashSet(ReferenceEqualityComparer.Instance);
      bool Names(IrExpr array) => Element(array, list) || array is IrLocalRef { Local: var local } && aliases.Contains(local);
      return this.WrittenAfter(caller, call, Names);
    }

    /// <summary>
    /// Whether a function writes an array a test names after a statement: in a statement that follows it, or in a loop
    /// around both, which runs the write again after the statement. A variable the ownership analysis finds written
    /// where none of the writes looked for is counts as written after.
    /// </summary>
    private bool WrittenAfter(IrFunction function, IrStmt after, Func<IrExpr, bool> names) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      var at = statements.FindIndex(statement => ReferenceEquals(statement, after));
      var loops = statements.Where(statement => statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence)
        .Where(loop => ArrayOwnership.Statements(new IrBlock([loop])).Contains(after)).ToList();
      var writes = statements.Where(statement => this.WritesArray(statement, names)).ToList();
      if (writes.Count == 0)
        return this._arrays.TryGetValue(function.Name, out var facts) && facts.MutableLocals.Any(local => names(new IrLocalRef(local)));

      return at < 0 || writes.Any(write => statements.IndexOf(write) > at || loops.Any(loop => ArrayOwnership.Statements(new IrBlock([loop])).Contains(write)));
    }

    /// <summary>
    /// Whether any function of the module writes the elements of the arrays a field holds, through the field or a variable that
    /// names it. A method that writes the field of its own object counts only where an object it runs on may run the function
    /// that stores the array: a class that replaces the storing method keeps arrays of its own there (#2627, modes/xts.js, whose
    /// rijndael clears the key its own setter copied, not the one the base class's setter keeps).
    /// </summary>
    private bool FieldWritten(IrField field) {
      bool Loads(IrExpr array) => array is IrFieldLoad load && load.Field == field;
      return this._module.Functions.Any(function => IrClosures.Within(function.Body).Any(statement => this.WritesArray(statement, Loads)) && this.MayHoldStored(function, field))
        || this._arrays.Values.Any(facts => facts.FieldAliases.Any(alias => alias.Value.Field == field && facts.MutableLocals.Contains(alias.Key)));
    }

    /// <summary>Whether any function of the module writes the elements of the arrays a field holds, whatever object it is of.</summary>
    private bool ElementsWritten(IrField field) {
      bool Loads(IrExpr array) => array is IrFieldLoad load && load.Field == field;
      return this._module.Functions.Any(function => IrClosures.Within(function.Body).Any(statement => this.WritesArray(statement, Loads)))
        || this._arrays.Values.Any(facts => facts.FieldAliases.Any(alias => alias.Value.Field == field && facts.MutableLocals.Contains(alias.Key)));
    }

    /// <summary>
    /// Whether a function that writes a field may write the array the function being written stores there: it writes the field of an
    /// object other than its own, or it is a method of a class some object of which - of the class or one derived from it - runs the
    /// storing function where it calls the storing method.
    /// </summary>
    private bool MayHoldStored(IrFunction writer, IrField field) {
      var storing = this._classes.SelectMany(type => type.Methods).FirstOrDefault(method => method.Function == this._function.Name && !method.IsStatic);
      var owner = this._classes.FirstOrDefault(type => type.Methods.Any(method => method.Function == writer.Name && !method.IsStatic));
      if (storing is null || owner is null || writer.Parameters.Count == 0)
        return true;

      var self = writer.Parameters[0];
      bool Own(IrExpr array) => array is IrFieldLoad { Target: IrLocalRef { Local: var target } } load && load.Field == field && ReferenceEquals(target, self);
      bool Other(IrExpr array) => array is IrFieldLoad load && load.Field == field && !Own(array);
      if (IrClosures.Within(writer.Body).Any(statement => this.WritesArray(statement, Other)))
        return true;

      return this._classes.Where(type => Derives(type, owner)).Any(type => Resolved(type, storing.Root) == this._function.Name);

      static bool Derives(IrClassType type, IrClassType ancestor) {
        for (var at = type; at is not null; at = at.Base)
          if (ReferenceEquals(at, ancestor))
            return true;
        return false;
      }
    }

    /// <summary>The function a class runs for a method slot, its own or the nearest base's; <see langword="null"/> where none has it.</summary>
    private static string? Resolved(IrClassType type, IrMethod root) {
      for (var at = type; at is not null; at = at.Base)
        if (at.Methods.FirstOrDefault(method => ReferenceEquals(method.Root, root)) is { } found)
          return found.Function;
      return null;
    }

    /// <summary>
    /// Whether a call that selects its method by its object may run a function: some class the module makes objects of runs it for
    /// the call's slot. A base class's setter every class that is made replaces never runs (hash/chc.js, whose IBlockCipherInstance
    /// keeps the key it is given and whose only instances are block/rijndael.js's, which copy it, #2856); a class that is no
    /// receiver's class or derived from it is no object the call can have.
    /// </summary>
    private bool MayRun(IrMethodCall call, string function, IrFunction caller)
      => ((call.Target is { } target ? this.Holds(target, caller, []) : null) ?? (this._made ??= this.Made()))
        .Any(type => (call.Target?.Type.ClassType is not { } receiver || type.DerivesFrom(receiver)) && Resolved(type, call.Method.Root) == function);

    /// <summary>
    /// The classes of the objects an expression may give, where the module says: a construction, a call of a function of the
    /// module whose every result says, and a variable whose every value says (cipherInstance = this.blockCipher.CreateInstance(false)
    /// of hash/chc.js, whose implementations make block/rijndael.js's instances only, #2856); <see langword="null"/> for any other.
    /// </summary>
    private List<IrClassType>? Holds(IrExpr value, IrFunction scope, HashSet<string> asked) {
      switch (value) {
        case IrNew { Type.ClassType: { } made }:
          return [made];
        case IrNull:
          return [];
        case IrLocalRef { Local: var local } when !scope.Parameters.Contains(local): {
          var values = IrClosures.Within(scope.Body).SelectMany(statement => statement switch {
            IrDeclare { Local: var declared, Initializer: { } initial } when ReferenceEquals(declared, local) => [initial],
            IrDeclare { Local: var declared, Initializer: null } when ReferenceEquals(declared, local) => [null!],
            IrAssign { Local: var assigned, Value: var given } when ReferenceEquals(assigned, local) => [given],
            _ => Array.Empty<IrExpr>()
          }).ToList();
          return values.Count > 0 && values.All(given => given is not null) ? Union(values.Select(given => this.Holds(given, scope, asked))) : null;
        }
        case IrCall call when this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } callee:
          return this.ResultClasses(callee, asked);
        case IrMethodCall method:
          // What the classes the call can have run: the made ones of its receiver's class (an IBlockCipher's CreateInstance, never a hash's).
          return Union((this._made ??= this.Made()).Where(type => method.Target?.Type.ClassType is not { } receiver || type.DerivesFrom(receiver))
            .Select(type => Resolved(type, method.Method.Root)).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(name => this._module.Functions.FirstOrDefault(function => function.Name == name))
            .Select(callee => callee is null ? null : this.ResultClasses(callee, asked)));
        default:
          return null;
      }
    }

    /// <summary>The classes of the objects a function may give back; a function already being asked about gives none more.</summary>
    private List<IrClassType>? ResultClasses(IrFunction function, HashSet<string> asked) {
      if (!asked.Add(function.Name))
        return [];

      var returned = IrClosures.Within(function.Body).OfType<IrReturn>().ToList();
      return returned.All(result => result.Value is not null) ? Union(returned.Select(result => this.Holds(result.Value!, function, asked))) : null;
    }

    private static List<IrClassType>? Union(IEnumerable<List<IrClassType>?> parts) {
      var all = new List<IrClassType>();
      foreach (var part in parts) {
        if (part is null)
          return null;
        all.AddRange(part.Where(type => !all.Any(known => ReferenceEquals(known, type))));
      }
      return all;
    }

    /// <summary>
    /// The classes the module makes objects of: a construction outside the functions object lowering adds per constructor, and the
    /// class of each of those functions something calls. Lowering adds one for every class, made or not.
    /// </summary>
    private List<IrClassType> Made() {
      static IEnumerable<IrExpr> Nodes(IrFunction function) => IrClosures.Within(function.Body).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes);
      bool Maker(IrFunction function) => function.Name.StartsWith(ObjectLowering.NewPrefix, StringComparison.Ordinal);
      var called = this._module.Functions.Where(function => !Maker(function)).SelectMany(Nodes).OfType<IrCall>().Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
      return [.. this._module.Functions.Where(function => !Maker(function) || called.Contains(function.Name)).SelectMany(Nodes)
        .OfType<IrNew>().Select(creation => creation.Type.ClassType).OfType<IrClassType>().Distinct<IrClassType>(ReferenceEqualityComparer.Instance)];
    }

    private List<IrClassType>? _made;

    /// <summary>Whether a result is the array a field of an object holds, on some path: <c>return this.keep;</c>.</summary>
    private static bool ReturnsField(IrExpr value)
      => value is IrFieldLoad { Target.Type.IsObject: true } || value is IrConditional choice && (ReturnsField(choice.WhenTrue) || ReturnsField(choice.WhenFalse));

    /// <summary>
    /// Whether a caller writes the array a function gives back (#4086): through the call, <c>d.r()[1] = 9</c>, through a variable
    /// given the call, or through the callers of a caller that gives the call back in turn. The function's vector is a copy of
    /// the field's, so such a write would not reach the field, which JavaScript and .NET share with the caller.
    /// </summary>
    private bool ResultWritten(string function, HashSet<string> seen) {
      if (!seen.Add(function))
        return false;

      foreach (var caller in this._module.Functions) {
        bool Calls(IrExpr value) => value is IrCall call && call.Function == function || value is IrMethodCall method && this.MayRun(method, function, caller);
        var statements = IrClosures.Within(caller.Body).ToList();
        if (!statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).Any(Calls))
          continue;

        var held = statements.Select(statement => statement switch {
          IrDeclare { Local: var declared, Initializer: { } initial } when Calls(initial) => declared,
          IrAssign { Local: var assigned, Value: var given } when Calls(given) => assigned,
          _ => null
        }).OfType<IrLocal>().ToHashSet(ReferenceEqualityComparer.Instance);
        bool Names(IrExpr array) => Calls(array) || array is IrLocalRef { Local: var local } && held.Contains(local);
        if (statements.Any(statement => this.WritesArray(statement, Names))
            || this._arrays.TryGetValue(caller.Name, out var facts) && facts.MutableLocals.Any(held.Contains)
            || statements.Any(statement => statement is IrReturn { Value: { } given } && Names(given)) && this.ResultWritten(caller.Name, seen))
          return true;
      }

      return false;
    }

    /// <summary>Whether a statement writes the elements of an array a test names: a store, a step, a fill or a copy into it, a writable view, a call that writes its parameter.</summary>
    private bool WritesArray(IrStmt statement, Func<IrExpr, bool> names) {
      var nodes = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).ToList();
      // A view only copied out of, key.slice(0, n) as the copy of a part of the view of the array, writes nothing (modes/ede.js, #3286).
      var copied = new HashSet<IrExpr>(ReferenceEqualityComparer.Instance);
      foreach (var copy in nodes.OfType<IrIntrinsic>().Where(node => node.Op == IrIntrinsicOp.ViewToArray))
        for (var view = copy.Arguments[0]; view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } part; view = part.Arguments[0])
          copied.Add(part);
      return statement is IrStore { Array: var stored } && names(stored)
        || nodes.Any(node => node switch {
          IrStep { Target: IrArrayLoad load } => names(load.Array),
          IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => names(copy.Arguments[2]),
          IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } fill => names(fill.Arguments[0]),
          IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsWritableSequence: true } view => !copied.Contains(view) && names(view.Arguments[0]),
          IrCall call => this._arrays.TryGetValue(call.Function, out var callee) && callee.MutableParameters.Any(index => index < call.Arguments.Count && names(call.Arguments[index])),
          _ => false
        });
    }

  }

}
