using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The fields every function reads or writes, itself or through the functions it calls; <see langword="null"/> where a call that selects its method by the object may reach any.</summary>
    private Dictionary<string, HashSet<IrField>?>? _fieldsTouched;

    /// <summary>The guards of field arrays dropped after a statement of the function being written, the last that reads them, as the field is touched later.</summary>
    private readonly Dictionary<IrStmt, List<IrLocal>> _dropsAfter = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables of the function being written that hold a closure from their declaration on, with it.</summary>
    private readonly Dictionary<IrLocal, IrLambda> _heldLambdas = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables of the function being written that take their field's array out of the field (<see cref="TakesField"/>): vectors of their own.</summary>
    private readonly HashSet<IrLocal> _takenAliases = new(ReferenceEqualityComparer.Instance);

    /// <summary>Writes <c>drop(s);</c> for the guards of field arrays read for the last time by the statements.</summary>
    private void DropGuards(IEnumerable<IrStmt> statements, List<RsStatement> into) {
      foreach (var statement in statements)
        if (this._dropsAfter.TryGetValue(statement, out var guards))
          foreach (var guard in guards)
            into.Add(new RsExpressionStatement(new RsCall(new RsPath("drop"), [new RsPath(this._locals[guard])]) { Type = IrType.Void }));
    }

    /// <summary>Whether a variable names the array a field of an object holds (<c>var s = this._s;</c>).</summary>
    private bool IsFieldAlias(IrLocal local) => this._arrayFacts.FieldAliases.ContainsKey(local);

    /// <summary>
    /// What a call of a function value may run, as a function of its own in <see cref="FieldsTouched"/>: the body of every
    /// lambda of the module and every function or method of it made a value - a function value is one of those (#2897).
    /// </summary>
    private const string Invoked = "\0invoked";

    /// <summary>
    /// The fields a function touches, a fixed point over the calls of the module: a call that selects
    /// its method by its object touches what its methods do, one of a function value what any function
    /// value of the module may (<see cref="Invoked"/>).
    /// </summary>
    private HashSet<IrField>? FieldsTouched(string function) {
      if (this._fieldsTouched is null) {
        var lambdas = this._module.Functions.SelectMany(candidate => IrTree.Nodes(candidate.Body)).OfType<IrLambda>().ToList();
        var bodies = this._module.Functions.Select(candidate => (candidate.Name, Nodes: IrTree.Nodes(candidate.Body).ToList(), Body: candidate.Body))
          .Append((Name: Invoked, Nodes: [.. lambdas.SelectMany(lambda => IrTree.Nodes(lambda.Body))], Body: new IrBlock([.. lambdas.Select(lambda => (IrStmt)lambda.Body)])))
          .ToList();
        var touched = bodies.ToDictionary(body => body.Name, body => (HashSet<IrField>?)[.. Direct(body.Nodes, body.Body)], StringComparer.Ordinal);
        // A call that selects its method by its object reaches what any method of its slot does (#2549); one of a slot
        // no class of the module fills may reach anything.
        foreach (var body in bodies.Where(body => body.Nodes.Any(node => node is IrMethodCall method && !Implementations(method, this._classes).Any(touched.ContainsKey))))
          touched[body.Name] = null;

        // The functions made values, which a call of a function value may run.
        var valued = bodies.SelectMany(body => body.Nodes).SelectMany(node => node switch {
          IrFunctionRef reference => [reference.Function],
          IrBoundMethod { Kind: IrMethodCallKind.Direct } bound => [bound.Method.Function],
          IrBoundMethod bound => this._classes.SelectMany(type => type.Methods).Where(method => ReferenceEquals(method.Root, bound.Method.Root)).Select(method => method.Function),
          _ => Enumerable.Empty<string>()
        }).ToList();
        for (var changed = true; changed;) {
          changed = false;
          foreach (var body in bodies) {
            if (touched[body.Name] is not { } own)
              continue;

            var callees = body.Nodes.SelectMany(node => node switch {
              IrCall call => [call.Function],
              IrMethodCall method => Implementations(method, this._classes),
              IrInvoke => [Invoked],
              _ => Enumerable.Empty<string>()
            }).Concat(body.Name == Invoked ? valued : []).Where(touched.ContainsKey);
            foreach (var name in callees) {
              if (touched[name] is not { } callee) {
                touched[body.Name] = null;
                changed = true;
                break;
              }

              var before = own.Count;
              own.UnionWith(callee);
              changed |= own.Count != before;
            }
          }
        }

        this._fieldsTouched = touched;
      }

      return this._fieldsTouched.GetValueOrDefault(function, []);

      static IEnumerable<IrField> Direct(IEnumerable<IrExpr> nodes, IrBlock body)
        => nodes.OfType<IrFieldLoad>().Select(load => load.Field)
          .Concat(ArrayOwnership.Statements(body).OfType<IrFieldStore>().Select(store => store.Field));
    }

    /// <summary>
    /// Checks the aliases of field arrays of the function being written: each holds the field's
    /// <c>RefCell</c> borrowed for as long as it lives, so nothing else in the function may touch the
    /// field - no other read or write of it, no call that may reach it - and the variable is never
    /// given another array. Otherwise the borrow would panic where .NET runs on. A guard the field is
    /// touched after only once the variable is read for the last time is dropped there; a variable
    /// whose field is given another array before anything else touches it takes the array out of the
    /// field instead, which then holds an empty one until the store (#2549).
    /// </summary>
    private void FieldAliases(IrFunction function) {
      this._dropsAfter.Clear();
      this._takenAliases.Clear();
      this._heldLambdas.Clear();
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      foreach (var declare in statements.OfType<IrDeclare>())
        if (declare is { Local: var local, Initializer: IrLambda lambda } && statements.Count(statement => statement is IrDeclare other && ReferenceEquals(other.Local, local)) == 1
            && !statements.Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, local)))
          this._heldLambdas[local] = lambda;
      this.ChosenCopies(function, statements);
      foreach (var (alias, load) in this._arrayFacts.FieldAliases) {
        // The borrow lives from the declaration to the end of its block: only what follows it there matters.
        // A plain borrow, of no cell, ends where the variable is read for the last time.
        var direct = !load.Target.Type.IsObject || this.IsPlain(load.Target.Type);
        var following = Following(function.Body, alias);
        var last = (following ?? []).Select((statement, index) => (statement, index)).LastOrDefault(pair => IrTree.Nodes(pair.statement).Any(node => node is IrLocalRef reference && reference.Local == alias));
        IReadOnlyList<IrStmt> lived = [.. (following ?? []).Take(last.statement is null ? 0 : last.index + 1)];
        var block = new IrBlock(direct ? lived : following ?? []);
        // A plain struct has one owner: the field of another variable's struct is another array (#2549).
        var touches = this.TouchesField(block, load.Field, direct && load.Target is IrLocalRef { Local: var single } ? single : null);
        var assigned = ArrayOwnership.Statements(function.Body).Any(statement => statement is IrAssign assign && assign.Local == alias);
        // The borrow of a plain struct's field holds the struct: nothing may take the struct as a whole while it lives.
        touches |= direct && load.Target is IrLocalRef { Local: var owner }
          && IrTree.Nodes(block).Any(node => node is IrLocalRef reference && reference.Local == owner)
          && !IrTree.Nodes(block).All(node => node is not IrLocalRef reference || reference.Local != owner || IsFieldTarget(block, node));
        if (following is null || assigned || load.Target is not IrLocalRef)
          this.Refuse("a variable that names a field's array where the function touches the field otherwise while it lives");
        else if (touches && this.TakesField(function, alias, load, following))
          this._takenAliases.Add(alias);
        // A variable handed back as a whole would part from its field by a copy; one whose object nobody else can reach takes it (#2563).
        else if (!touches && load.Target is IrLocalRef { Local: var maker } && Returned(function.Body, alias) && (!this.IsNullableArray(alias) || this.IsOptionGuard(alias))
            && this.Confined(function, maker) && !this.TouchesField(new IrBlock(following), load.Field, maker))
          this._takenAliases.Add(alias);
        else if (touches && !direct && last.statement is not null && !this.TouchesField(new IrBlock(lived), load.Field))
          this.DropAfter(last.statement, alias);
        else if (touches)
          this.Refuse("a variable that names a field's array where the function touches the field otherwise while it lives");
      }
    }

    /// <summary>
    /// Refuses a variable given the array of the class an object is, <c>const k = b is A ? ((A)b).k : ((B)b).k</c>, which holds a copy
    /// (#3556), where an element of the fields' arrays may be written while it is read: .NET and JavaScript would see the write through
    /// the variable. Another choice of two arrays stays the copy it is: a program that reads each element before it writes it is right
    /// with one, as stream/darkcrypt-isaac.js, and no analysis here tells it from one that is not.
    /// </summary>
    private void ChosenCopies(IrFunction function, IReadOnlyList<IrStmt> statements) {
      foreach (var statement in statements) {
        var (local, value) = statement switch {
          IrDeclare { Initializer: IrConditional initial } declare => (declare.Local, initial),
          IrAssign { Value: IrConditional given } assign => (assign.Local, given),
          _ => ((IrLocal?)null, (IrConditional?)null)
        };
        if (local is not { Type.IsArray: true } || value is not { Condition: IrTypeTest } || !this.HoldsCell(value))
          continue;

        var following = statement is IrDeclare ? Following(function.Body, local) ?? function.Body.Statements : function.Body.Statements;
        var last = following.ToList().FindLastIndex(each => IrTree.Nodes(each).Any(node => node is IrLocalRef reference && reference.Local == local));
        var lived = new IrBlock([.. following.Take(last + 1)]);
        if (Fields(value).Any(field => this.TouchesField(lived, field) && this.ElementsWritten(field)))
          this.Refuse("a variable given the array of the class its object is, whose elements may be written while it lives");
      }

      static IEnumerable<IrField> Fields(IrExpr array) => array switch {
        IrFieldLoad load => [load.Field],
        IrConditional choice => Fields(choice.WhenTrue).Concat(Fields(choice.WhenFalse)),
        _ => []
      };
    }

    /// <summary>Whether a block reads or stores a field, or calls what may; of one variable's struct only, where it is given.</summary>
    private bool TouchesField(IrBlock block, IrField field, IrLocal? owner = null) {
      bool Same(IrExpr target) => owner is null || target is not IrLocalRef { Local: var other } || ReferenceEquals(other, owner);
      // A call reaches one variable's struct only where it is given it.
      bool Given(IrExpr call) => owner is null || IrTree.Nodes(call).Any(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, owner));
      // A call that selects its method by its object touches what any method of its slot may (#2549).
      bool Reaches(string function) => this.FieldsTouched(function) is not { } fields || fields.Contains(field);
      // A call of a closure a variable holds touches what the closure's body does; so does one of a closure made where it is
      // called, the form of a statement inside an expression, data[offset++] (#2563); one of any other function value what
      // a function value of the module may (#2897).
      return IrTree.Nodes(block).Any(node => node is IrFieldLoad other && other.Field == field && Same(other.Target)
          || node is IrInvoke invoke && (invoke.Callee is IrLambda made ? this.TouchesField(made.Body, field, owner)
            : invoke.Callee is IrLocalRef { Local: var held } && this._heldLambdas.TryGetValue(held, out var lambda) ? this.TouchesField(lambda.Body, field, owner)
            : Reaches(Invoked))
          || node is IrMethodCall method && Given(method) && Implementations(method, this._classes).Any(Reaches)
          || node is IrCall call && Given(call) && Reaches(call.Function))
        || ArrayOwnership.Statements(block).Any(statement => statement is IrFieldStore store && store.Field == field && Same(store.Target));
    }

    /// <summary>Drops the guard of a field array after a statement, the last that reads it.</summary>
    private void DropAfter(IrStmt statement, IrLocal alias) {
      if (!this._dropsAfter.TryGetValue(statement, out var guards))
        this._dropsAfter[statement] = guards = [];
      guards.Add(alias);
    }

    /// <summary>
    /// Whether a variable may take its field's array out of the field: a statement of its block gives the field of its
    /// object another array, and nothing before it touches the field - the field's old array is then the variable's
    /// alone, as .NET has it once the field holds the new one. One that may be null takes the field's <c>Option</c>.
    /// </summary>
    private bool TakesField(IrFunction function, IrLocal alias, IrFieldLoad load, IReadOnlyList<IrStmt> following) {
      if (load.Target is not IrLocalRef { Local: var owner } || this.IsNullableArray(alias) && !this.IsOptionGuard(alias))
        return false;

      var store = following.ToList().FindIndex(statement => statement is IrFieldStore { Target: IrLocalRef target } stored && ReferenceEquals(target.Local, owner) && stored.Field == load.Field);
      // A direct call of a method of the object that gives the field another array before it touches the field otherwise - a setter,
      // `this.signature = bytes` in asymmetric/dilithium.js's Verify - stores it as well, where nothing touches the field before.
      // A method called directly is a call of its function with the object first once objects are lowered.
      var first = following.ToList().FindIndex(statement => this.TouchesField(new IrBlock([statement]), load.Field));
      string? method = null;
      IReadOnlyList<IrExpr> arguments = [];
      if (first >= 0 && following[first] is IrExprStmt { Expression: IrMethodCall { Kind: IrMethodCallKind.Direct, Target: IrLocalRef { Local: var called } } direct } && ReferenceEquals(called, owner))
        (method, arguments) = (direct.Method.Function, direct.Arguments);
      else if (first >= 0 && following[first] is IrExprStmt { Expression: IrCall { Arguments: [IrLocalRef { Local: var receiver }, ..] } lowered } && ReferenceEquals(receiver, owner))
        (method, arguments) = (lowered.Function, [.. lowered.Arguments.Skip(1)]);
      if ((store < 0 || first < store) && method is not null && !arguments.Any(argument => this.TouchesField(new IrBlock([new IrExprStmt(argument)]), load.Field))
          && this._module.Functions.FirstOrDefault(candidate => candidate.Name == method) is { } callee && this.StoresFirst(callee, load.Field))
        return !ArrayOwnership.Statements(new IrBlock([.. following.Take(first)])).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, owner));

      // An object the function makes and keeps to itself, whose field nothing touches once the variable has it: nobody can
      // see the field again, so the variable may take its array (#2563, ecc/parvaresh-vardy-code.js).
      if (store < 0)
        return this.Confined(function, owner) && !this.TouchesField(new IrBlock(following), load.Field, owner);

      var before = new List<IrStmt>(following.Take(store)) { new IrExprStmt(((IrFieldStore)following[store]).Value) };
      return !this.TouchesField(new IrBlock(before), load.Field)
        && !ArrayOwnership.Statements(new IrBlock(before)).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, owner));
    }

    /// <summary>Whether a method's first statement that touches a field of its object stores the field, with a value that does not touch it.</summary>
    private bool StoresFirst(IrFunction method, IrField field) {
      if (method.Parameters.Count == 0)
        return false;

      var self = method.Parameters[0];
      var first = method.Body.Statements.FirstOrDefault(statement => this.TouchesField(new IrBlock([statement]), field));
      return first is IrFieldStore { Target: IrLocalRef { Local: var target }, Value: var value } stored && ReferenceEquals(target, self) && stored.Field == field
        && !this.TouchesField(new IrBlock([new IrExprStmt(value)]), field);
    }

    /// <summary>
    /// Whether a variable holds an object its function makes and that no other code can reach once the function returns: declared
    /// once with a new object and never assigned, named only to read or store its fields and to be given to functions of the module - its
    /// constructor and the methods called directly among them, which are such functions once objects are lowered - that do the same with it (#2563).
    /// </summary>
    private bool Confined(IrFunction function, IrLocal owner) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      var declares = statements.OfType<IrDeclare>().Where(declare => ReferenceEquals(declare.Local, owner)).ToList();
      if (declares is not [{ Initializer: { } made }] || !this.Made(made)
          || statements.Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, owner)))
        return false;

      return this.KeepsTo(function.Body, expression => expression is IrLocalRef { Local: var named } && ReferenceEquals(named, owner), []);
    }

    /// <summary>
    /// Whether an expression makes a new object no other code holds: a new object of a class of the module whose constructor keeps it
    /// to itself, or a call of the maker of such objects, which declares one, keeps it to itself and hands it back (#2563).
    /// </summary>
    private bool Made(IrExpr value) {
      if (value is IrNew creation)
        return creation.Type.ClassType is { IsLibrary: false } && this.KeptBy(creation.Constructor.Function, 0, []);
      if (value is not IrCall call || this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is not { } maker)
        return false;

      if (maker.Body.Statements is not [IrDeclare { Local: var made, Initializer: { } initializer }, .., IrReturn { Value: IrLocalRef { Local: var returned } } giveBack]
          || !ReferenceEquals(made, returned) || !this.Made(initializer)
          || ArrayOwnership.Statements(maker.Body).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, made)))
        return false;

      var rest = new IrBlock([.. maker.Body.Statements.Skip(1).SkipLast(1)]);
      return ArrayOwnership.Statements(maker.Body).Count(statement => statement is IrReturn) == 1
        && this.KeepsTo(rest, expression => expression is IrLocalRef { Local: var named } && ReferenceEquals(named, made), []);
    }

    /// <summary>Whether a parameter of a function of the module is used only as <see cref="KeepsTo"/> allows: the object stays where it was.</summary>
    private bool KeptBy(string name, int index, HashSet<(string, int)> visiting) {
      if (!visiting.Add((name, index)))
        return true;

      var callee = this._module.Functions.FirstOrDefault(function => function.Name == name);
      if (callee is null || index >= callee.Parameters.Count)
        return false;

      var parameter = callee.Parameters[index];
      return !ArrayOwnership.Statements(callee.Body).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, parameter))
        && this.KeepsTo(callee.Body, expression => expression is IrLocalRef { Local: var named } && ReferenceEquals(named, parameter), visiting);
    }

    /// <summary>Whether a body names an object only as the target of a field read or store, or as an argument a callee keeps to itself; no closure is made there.</summary>
    private bool KeepsTo(IrBlock body, Func<IrExpr, bool> names, HashSet<(string, int)> visiting) {
      var nodes = IrTree.Nodes(body).ToList();
      if (nodes.Any(node => node is IrLambda))
        return false;

      bool Kept(IrExpr parent, IrExpr operand) => parent switch {
        IrFieldLoad load => ReferenceEquals(load.Target, operand),
        IrCall call => Position(call.Arguments, operand) is >= 0 and var at && this.KeptBy(call.Function, at, visiting),
        _ => false
      };
      return nodes.All(parent => IrTree.Operands(parent).All(operand => !names(operand) || Kept(parent, operand)))
        && ArrayOwnership.Statements(body).All(statement => IrTree.Expressions(statement).All(root => !names(root) || statement is IrFieldStore store && ReferenceEquals(store.Target, root)));

      static int Position(IReadOnlyList<IrExpr> arguments, IrExpr argument) {
        for (var at = 0; at < arguments.Count; ++at)
          if (ReferenceEquals(arguments[at], argument))
            return at;
        return -1;
      }
    }

    /// <summary>Whether a block hands a variable back as a whole, <c>return best;</c>.</summary>
    private static bool Returned(IrBlock body, IrLocal local)
      => ArrayOwnership.Statements(body).Any(statement => statement is IrReturn { Value: IrLocalRef { Local: var returned } } && ReferenceEquals(returned, local));

    /// <summary>Whether a node is the object or struct of a field read or written in a block, not a value of its own.</summary>
    private static bool IsFieldTarget(IrBlock block, IrExpr node)
      => IrTree.Nodes(block).Any(other => other is IrFieldLoad load && ReferenceEquals(load.Target, node))
        || ArrayOwnership.Statements(block).Any(statement => statement is IrFieldStore store && ReferenceEquals(store.Target, node));

    /// <summary>The statements after the declaration of a variable with its value, in the block that declares it; <see langword="null"/> where there is no such declaration.</summary>
    private static IReadOnlyList<IrStmt>? Following(IrBlock block, IrLocal local) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        if (statement is IrDeclare { Initializer: IrFieldLoad or IrConditional } declare && declare.Local == local)
          return [.. block.Statements.Skip(index + 1)];

        var inner = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
        foreach (var child in inner)
          if (Following(child, local) is { } found)
            return found;
      }

      return null;
    }

    /// <summary>The value an alias of a field array is declared with: the field's cell borrowed, <c>self.s.borrow_mut()</c> where the function writes through it.</summary>
    private RsExpression FieldAlias(IrLocal alias) {
      var load = this._arrayFacts.FieldAliases[alias];
      var mutable = this._arrayFacts.MutableLocals.Contains(alias);
      if (this._takenAliases.Contains(alias))
        return this.TakenField(alias, load);

      // The array of a plain struct or of a struct value is borrowed from the struct itself, no cell between them.
      return load.Target.Type.IsStruct ? new RsReference(mutable, this.Place(load, mutable)) { Type = alias.Type }
        : this.IsPlain(load.Target.Type) ? new RsReference(mutable, this.FieldArray(load, mutable)) { Type = alias.Type }
        // A field that may hold null: the guard of its Option, which every use of the variable tests.
        : this.IsOptionGuard(alias) ? new RsMethodCall(this.FieldCell(load.Target, load.Field), mutable ? "borrow_mut" : "borrow", []) { Type = alias.Type }
        : this.FieldArray(load, mutable);
    }

    /// <summary>The array of a field taken out of it, <c>std::mem::take(&amp;mut *self.s.borrow_mut())</c>, an empty one staying; the <c>Option</c> of one that may be null, <c>self.s.borrow_mut().take()</c>.</summary>
    private RsExpression TakenField(IrLocal alias, IrFieldLoad load) {
      if (!load.Target.Type.IsStruct && !this.IsPlain(load.Target.Type) && this._arrayNulls.MayBeNull(load.Field)) {
        var option = new RsMethodCall(new RsMethodCall(this.FieldCell(load.Target, load.Field), "borrow_mut", []) { Type = load.Type }, "take", []) { Type = load.Type };
        return this.IsOptionGuard(alias) ? option : this.NullReference(option);
      }

      var place = load.Target.Type.IsStruct ? this.Place(load, true)
        : this.IsPlain(load.Target.Type) ? this.FieldArray(load, true)
        : new RsUnary("*", new RsMethodCall(this.FieldCell(load.Target, load.Field), "borrow_mut", []) { Type = load.Type }) { Type = load.Type };
      return new RsCall(new RsPath("std::mem::take"), [new RsReference(true, place) { Type = load.Type }]) { Type = load.Type };
    }

    /// <summary>Whether a variable holds the guard of a field's <c>Option</c>: it names the array of a field of an object that may be null.</summary>
    private bool IsOptionGuard(IrLocal alias)
      => this._arrayFacts.FieldAliases.TryGetValue(alias, out var load) && load.Target.Type.IsObject && !this.IsPlain(load.Target.Type)
        && this._arrayNulls.MayBeNull(load.Field) && this.IsNullableArray(alias);

    /// <summary>An alias of a field array as a slice, <c>&amp;s[..]</c> or <c>&amp;mut s[..]</c>, which its guard derefs to.</summary>
    private RsExpression FieldAliasSlice(IrLocal alias, bool mutable)
      => new RsReference(mutable, new RsIndex(new RsPath(this._locals[alias]), new RsRange(null, null, false))) { Type = alias.Type };

  }

}
