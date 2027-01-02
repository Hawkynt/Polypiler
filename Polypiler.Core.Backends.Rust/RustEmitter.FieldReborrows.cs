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
    /// whose borrow ends at the variable's last use. A variable read as the field touches the field where it stands, which
    /// may leave another variable of the field touched: the functions are looked at again until none changes (#2516).
    /// </summary>
    private IrModule ReborrowedFieldAliases(IrModule module) {
      var stored = FieldsStored(module, this._classes);
      var effects = new Lazy<IrEffectTable>(() => IrEffectQuery.Of(module));
      var functions = module.Functions.Select(function => {
        // Each round reads one variable or more as the field, which a function holds finitely many of.
        for (var next = this.Reborrowed(function, stored, effects); !ReferenceEquals(next, function); next = this.Reborrowed(function, stored, effects))
          function = next;
        return function;
      }).ToList();
      return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
    }

    /// <summary>What follows the declaration of a variable while it holds the borrow: all of its block, or up to its last use where it borrows a plain struct's field.</summary>
    private IReadOnlyList<IrStmt> Lived(IReadOnlyList<IrStmt> following, IrDeclare declare) {
      if (declare.Initializer is not IrFieldLoad { Target: IrLocalRef { Local.Type: var owner } } || !this.IsPlain(owner))
        return following;

      return Used(following, declare);
    }

    /// <summary>What follows the declaration of a variable up to its last use: what a variable read as the field may find replaced (#2549).</summary>
    private static IReadOnlyList<IrStmt> Used(IReadOnlyList<IrStmt> following, IrDeclare declare) {
      var last = following.ToList().FindLastIndex(statement => IrTree.Nodes(statement).Any(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, declare.Local)));
      return [.. following.Take(last + 1)];
    }

    /// <summary>The variable an object is read from: itself, or through the fields that hold objects on the way (<c>this.perm</c>); otherwise <see langword="null"/>.</summary>
    private static IrLocal? HeldRoot(IrExpr target) => target switch {
      IrLocalRef { Local: var owner, Type.IsObject: true } => owner,
      IrFieldLoad { Type.IsObject: true, Target: var inner } => HeldRoot(inner),
      _ => null
    };

    /// <summary>The fields a load reads on the way to its array: its own and those of the objects it goes through.</summary>
    private static List<IrField> Chain(IrFieldLoad load) {
      var fields = new List<IrField> { load.Field };
      for (var target = load.Target; target is IrFieldLoad inner; target = inner.Target)
        fields.Add(inner.Field);

      return fields;
    }

    /// <summary>A function with the variables of fields it touches otherwise read as the fields (<see cref="ReborrowedFieldAliases"/>).</summary>
    private IrFunction Reborrowed(IrFunction function, IReadOnlyDictionary<string, HashSet<IrField>> stored, Lazy<IrEffectTable> effects) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      var captured = IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures).ToHashSet(ReferenceEqualityComparer.Instance);
      var assigned = statements.OfType<IrAssign>().Select(assign => (object)assign.Local).ToHashSet(ReferenceEqualityComparer.Instance);
      var aliases = new Dictionary<IrLocal, IrExpr>(ReferenceEqualityComparer.Instance);
      var binds = statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).OfType<IrBind>().ToList();
      // The object is evaluated where each use stands: nothing may give its variable another object while the variable lives.
      // The object may itself be the object a field holds, `this.perm.words` (#2900): it is evaluated where each use stands too.
      IrFieldLoad? Named(IrLocal local, IrExpr? value, IrBlock scope)
        => local.Type.IsArray && value is IrFieldLoad { Target: var target } load && HeldRoot(target) is { } owner
          && !assigned.Contains(local) && !ArrayOwnership.Statements(scope).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, owner))
          && !captured.Contains(local) && !function.Parameters.Contains(local) ? load : null;

      // A variable declared with the field, or bound to it once inside an expression - an operand read twice -
      // and declared with no value: what follows its declaration, or the whole function, may touch the field.
      // The borrow of a plain struct's field ends at the variable's last use: only what comes before it matters (#2516).
      // The touches that matter are those while the borrow lives; a replacement of the field matters only up to the variable's
      // last use, after which a variable read as the field is gone (#2549).
      var candidates = new List<(IrLocal Local, IrFieldLoad Load, IrBlock Scope, IrBlock Used)>();
      foreach (var declare in statements.OfType<IrDeclare>())
        if ((Following(function.Body, declare.Local) ?? []) is var rest && new IrBlock(this.Lived(rest, declare)) is var following && Named(declare.Local, declare.Initializer, following) is { } load
            && statements.OfType<IrDeclare>().Count(other => ReferenceEquals(other.Local, declare.Local)) == 1 && !binds.Any(bind => ReferenceEquals(bind.Local, declare.Local)))
          candidates.Add((declare.Local, load, following, new IrBlock(Used(rest, declare))));
      foreach (var bind in binds)
        if (Named(bind.Local, bind.Value, function.Body) is { Target: IrLocalRef { Local.Type: var ownerType } } load && !this.IsPlain(ownerType) && binds.Count(other => ReferenceEquals(other.Local, bind.Local)) == 1
            && statements.OfType<IrDeclare>().All(declare => !ReferenceEquals(declare.Local, bind.Local) || declare.Initializer is null))
          candidates.Add((bind.Local, load, function.Body, Within(bind) is { } own ? new IrBlock([own]) : function.Body));

      // The statement a bind and every read of its variable are in, the bounds check of a read of a field's array (#2625):
      // the variable lives in it alone, so only a replacement of the field there would part the two.
      IrStmt? Within(IrBind bind) {
        bool Names(IrExpr node) => node is IrLocalRef reference && ReferenceEquals(reference.Local, bind.Local);
        var own = statements.FirstOrDefault(statement => IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => ReferenceEquals(node, bind)));
        return own is not null && IrTree.Expressions(own).SelectMany(IrTree.Nodes).Count(Names) == IrTree.Nodes(function.Body).Count(Names) ? own : null;
      }

      // The loads that declare the variables copied: each is replaced by a copy of the field's array where it stands.
      var copies = new Dictionary<IrExpr, IrExpr>(ReferenceEqualityComparer.Instance);
      var declared = statements.OfType<IrDeclare>().Select(declare => declare.Local).ToHashSet(ReferenceEqualityComparer.Instance);
      foreach (var (local, load, scope, used) in candidates) {
        var nodes = IrTree.Nodes(scope).ToList();
        var touches = nodes.Any(node => node is IrFieldLoad other && other.Field == load.Field || node is IrMethodCall or IrInvoke
          || node is IrCall call && (this.FieldsTouched(call.Function) is not { } fields || fields.Contains(load.Field)))
          // A plain struct's field borrowed for the variable's life holds the struct, which a use of it as a whole - a call
          // given the struct - would find held, whatever that call touches (#2891).
          || load.Target is IrLocalRef { Local: var owner } && this.IsPlain(owner.Type)
            && nodes.Any(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, owner) && !IsFieldTarget(scope, node));
        var usedNodes = IrTree.Nodes(used).ToList();
        // The field, and each field of the objects on the way to it, which a store would give another object (#2900).
        var chain = Chain(load);
        var replaced = ArrayOwnership.Statements(used).Any(statement => statement is IrFieldStore store && chain.Contains(store.Field))
          || usedNodes.Any(node => node is IrInvoke
            || node is IrCall call && stored.TryGetValue(call.Function, out var fields) && chain.Any(fields.Contains)
            || node is IrMethodCall method && Implementations(method, this._classes).Any(name => !stored.TryGetValue(name, out var fields) || chain.Any(fields.Contains)));
        // The array of a field of an object a field holds, `this.parts.k1`, has no cell of a variable's object to hold borrowed
        // for the variable's life: it is read as the field wherever it is named, or where a call may replace the field or an
        // object on the way, `decipher3.key = k3` of modes/ede.js, copied where neither the variable nor the field's array is
        // ever written, nor any place the variable gives the array to - the copies then stay alike, as the one array .NET shares (#3286).
        if ((touches || load.Target is not IrLocalRef) && !replaced)
          aliases[local] = load;
        else if (load.Target is not IrLocalRef && load.Type.Element is { IsNumeric: true } element && declared.Contains(local)
            && !(this._arrays.TryGetValue(function.Name, out var facts) && facts.MutableLocals.Contains(local)) && !this.FieldWritten(load.Field)
            && this.StaysUnwritten(function, local, [])) {
          var copy = new IrIntrinsic(IrIntrinsicOp.ViewToArray, load.Type, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(element), [load])]);
          copies[load] = this._arrayNulls.MayBeNull(function.Name, load) ? new IrConditional(new IrIsNull(load), new IrNull(load.Type), copy) : copy;
        }
      }

      var positions = new Dictionary<IrLocal, IrStmt>(ReferenceEqualityComparer.Instance);
      foreach (var (local, element, position) in this.ElementAliases(function, statements, stored, effects, captured, assigned, binds)) {
        aliases[local] = element;
        if (position is not null)
          positions[local] = position;
      }

      var given = this.GivenToFields(function, function.Body, stored, captured);
      if (copies.Count > 0)
        given = AliasSpecialization.Rewrite(given, expression => copies.GetValueOrDefault(expression, expression));
      if (aliases.Count == 0)
        return ReferenceEquals(given, function.Body) ? function : function with { Body = given };

      var body = AliasSpecialization.Rewrite(Without(given, aliases, positions), expression => expression switch {
        IrLocalRef reference when aliases.TryGetValue(reference.Local, out var field) => field,
        IrBind bind when aliases.ContainsKey(bind.Local) => bind.Value,
        _ => expression
      });
      return function with { Body = body, Locals = [.. function.Locals.Where(local => !aliases.ContainsKey(local)), .. positions.Values.Cast<IrDeclare>().Select(declare => declare.Local)] };
    }

    /// <summary>
    /// Whether nothing the function hands a variable's array to can write it: the variable is only read, measured, tested for
    /// null, walked and copied out of, stored in fields no function writes the arrays of, and given to functions that do no more
    /// with it. Any other use - given back, given to another variable, a list or a closure - may let somebody write it (#3286).
    /// </summary>
    private bool StaysUnwritten(IrFunction function, IrLocal local, HashSet<(string, int)> seen) {
      bool Names(IrExpr? node) => node is IrLocalRef { Local: var other } && ReferenceEquals(other, local);
      var statements = IrClosures.Within(function.Body).ToList();
      var nodes = statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).ToList();
      if (nodes.Any(node => node is IrLambda lambda && lambda.Captures.Contains(local)))
        return false;

      var copied = nodes.OfType<IrIntrinsic>().Where(node => node.Op == IrIntrinsicOp.ViewToArray).Select(node => node.Arguments[0]).ToHashSet<IrExpr>(ReferenceEqualityComparer.Instance);
      var harmless = statements.Count(statement => statement is IrFieldStore store && Names(store.Value) && !this.FieldWritten(store.Field)
        || statement is IrForEachSequence loop && Names(loop.Sequence));
      foreach (var node in nodes)
        harmless += node switch {
          IrArrayLoad load when Names(load.Array) => 1,
          IrArrayLength length when Names(length.Array) => 1,
          IrIsNull test when Names(test.Value) => 1,
          IrIntrinsic { Op: IrIntrinsicOp.ViewOf } view when Names(view.Arguments[0]) && (!view.Type.IsWritableSequence || copied.Contains(view)) => 1,
          IrCollection { Op: IrCollectionOp.ListFromArray } list when Names(list.Arguments[0]) => 1,
          IrCall call => Given([call.Function], call.Arguments, 0),
          IrMethodCall method => Given(Implementations(method, this._classes).Where(name => this.MayRun(method, name, function)), method.Arguments, 1),
          _ => 0
        };
      return harmless == nodes.Count(Names);

      // The arguments that name the variable, where every function the call may run does no more with each than this function may.
      int Given(IEnumerable<string> callees, IReadOnlyList<IrExpr> arguments, int offset) {
        var given = Enumerable.Range(0, arguments.Count).Where(index => Names(arguments[index])).Select(index => index + offset).ToList();
        if (given.Count == 0)
          return 0;

        var called = callees.Select(name => this._module.Functions.FirstOrDefault(other => other.Name == name)).ToList();
        return given.All(index => called.All(callee => callee is not null && index < callee.Parameters.Count
            && !(this._arrays.TryGetValue(callee.Name, out var facts) && facts.MutableParameters.Contains(index))
            && (!seen.Add((callee.Name, index)) || this.StaysUnwritten(callee, callee.Parameters[index], seen)))) ? given.Count : 0;
      }
    }

    /// <summary>
    /// The variables that name an element of a list of arrays, <c>var row = rows[i];</c> - the JavaScript frontend binds
    /// one before every store into an element of such an element (#2484) - read as the element where each use stands:
    /// the list is borrowed for each use rather than its element moved out of it, which a copy would part from the list
    /// .NET shares it with. Only where the element stays the one the variable names while it lives: the variable never
    /// given another array, read at least once and captured by no closure; the list and the position made of variables
    /// no statement there assigns, constants, fields nothing there stores, and arithmetic of them; the list named there
    /// only to read an element or its count, and reached by no call there - a field's by none that touches the field,
    /// a module's by none that may write the module's state, a variable's by none, as no closure captures it.
    /// </summary>
    private IEnumerable<(IrLocal Local, IrExpr Element, IrDeclare? Position)> ElementAliases(IrFunction function, List<IrStmt> statements, IReadOnlyDictionary<string, HashSet<IrField>> stored,
        Lazy<IrEffectTable> effects, HashSet<object?> captured, HashSet<object> assigned, List<IrBind> binds) {
      foreach (var declare in statements.OfType<IrDeclare>()) {
        if (declare is not { Local: { Type.IsArray: true } local, Initializer: IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } element }
            || assigned.Contains(local) || captured.Contains(local) || function.Parameters.Contains(local)
            || binds.Any(bind => ReferenceEquals(bind.Local, local)) || statements.OfType<IrDeclare>().Count(other => ReferenceEquals(other.Local, local)) != 1
            || list is not (IrLocalRef or IrGlobalRef or IrFieldLoad { Target: IrLocalRef { Type.IsObject: true } }
              // A row of a list a list of a variable holds, `roundKeys[round][0]` of block/unicorn-a.js (#2852).
              or IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef, _], Type.IsList: true }))
          continue;

        // What follows the declaration up to the last statement that names the variable: what comes after it cannot change what it names.
        var following = After(function.Body, declare) ?? [];
        bool Names(IrStmt statement) => IrTree.Nodes(new IrBlock([statement])).Any(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, local));
        var last = following.ToList().FindLastIndex(Names);
        if (last < 0)
          continue;

        var scope = new IrBlock([.. following.Take(last + 1)]);
        var nodes = IrTree.Nodes(scope).ToList();

        var written = ArrayOwnership.Statements(scope).SelectMany(statement => statement switch {
          IrDeclare inner => [inner.Local],
          IrAssign assign => [assign.Local],
          IrFor loop => loop.PerIteration,
          IrForEachCollection loop => [loop.Element, loop.Value],
          IrForEachSequence loop => [loop.Element],
          _ => Enumerable.Empty<IrLocal?>()
        }).Concat(nodes.OfType<IrBind>().Select(bind => bind.Local)).Concat(nodes.OfType<IrStep>().Select(step => (step.Target as IrLocalRef)?.Local))
          .OfType<IrLocal>().ToHashSet(ReferenceEqualityComparer.Instance);
        var fieldsStored = ArrayOwnership.Statements(scope).OfType<IrFieldStore>().Select(store => store.Field).ToHashSet();
        var calls = nodes.Where(node => node is IrCall or IrMethodCall or IrInvoke).ToList();
        bool Stores(IrField field) => fieldsStored.Contains(field) || calls.Any(node => node is not IrCall call
          || !stored.TryGetValue(call.Function, out var fields) || fields.Contains(field));
        bool Stable(IrExpr operand) => operand switch {
          IrConst or IrStrConst => true,
          IrLocalRef reference => !written.Contains(reference.Local) && !captured.Contains(reference.Local),
          IrGlobalRef global => calls.All(call => effects.Value.Expression(call) is { WritesEverything: false } effect
            && !effect.Writes.Contains(new IrPlace(IrPlaceKind.Global, global.Global.Name))) && !this._module.Functions.SelectMany(other => ArrayOwnership.Statements(other.Body))
            .Any(statement => statement is IrGlobalAssign assign && assign.Global == global.Global),
          IrFieldLoad { Target: IrLocalRef owner } load => Stable(owner) && !Stores(load.Field),
          IrConvert or IrBinary or IrUnary => IrTree.Operands(operand).All(Stable),
          // An element of an array of numbers nothing there may write: no array of its type, and no call whose writes reach one.
          IrArrayLoad { Array.Type.Element: { IsNumeric: true } element } load => Stable(load.Array) && Stable(load.Index)
            && !ArrayOwnership.Statements(scope).Any(statement => statement is IrStore store && store.Array.Type.Element == element)
            && !nodes.Any(node => node is IrStep { Target: IrArrayLoad stepped } && stepped.Array.Type.Element == element
              || node is IrIntrinsic intrinsic && intrinsic.Arguments.Any(argument => argument.Type.IsArray && argument.Type.Element == element)
                && intrinsic.Op is not (IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig))
            && calls.All(call => effects.Value.Expression(call) is { WritesEverything: false } effect
              && !effect.Writes.Contains(new IrPlace(IrPlaceKind.Elements, element.ToString()))),
          // An element of a list of numbers, or a list a list holds, that nothing there changes, and no call that may change a collection.
          IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var items, var at] } got when got.Type.IsNumeric || got.Type.IsList => Stable(items) && Stable(at)
            && !nodes.Any(node => node is IrCollection { Op: not (IrCollectionOp.ListGet or IrCollectionOp.ListCount) } other && other.Arguments.Count > 0
              && other.Arguments[0].Type == items.Type)
            // What each call does itself: its operands are nodes of the scope, looked at on their own (#2852).
            && calls.All(call => effects.Value.Node(call) is { WritesEverything: false }),
          _ => false
        };
        // A position that cannot change the list: no step, no bind, no call of a function value or a method, and no call that may store a field.
        static bool Unchanging(IrExpr operand, IReadOnlyDictionary<string, HashSet<IrField>> stored) => IrTree.Nodes(operand).All(node => node is not (IrStep or IrBind or IrInvoke or IrMethodCall or IrLambda)
          && (node is not IrCall call || stored.TryGetValue(call.Function, out var fields) && fields is { Count: 0 }));
        // A call touches a field's list unless it touches no such field, or only reads rows of it: each use reads the row from the list
        // again, so a callee that reads it sees what the variable names, and borrows the list no longer than its own read (#2563).
        bool Touched(IrExpr target) => target switch {
          IrFieldLoad load => calls.Any(node => node switch {
            IrCall call => (this.FieldsTouched(call.Function) is not { } fields || fields.Contains(load.Field)) && !this.ReadsFieldOnly(call.Function, load.Field, []),
            _ => true
          }),
          _ => false
        };
        // The list named there only where an element of it is read or counted, or, a variable's, given to a function that only reads it (#2563).
        // Every use is looked at where it stands, as an operand of its parent: one node may stand in several places, the list
        // of a read and of a store alike (#2563), and a statement may name the list as a whole.
        var readOnly = nodes.All(parent => IrTree.Operands(parent).All(operand => !operand.Equals(list)
            || parent is IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount } read && ReferenceEquals(read.Arguments[0], operand)
            || list is IrLocalRef && this.ReadOnlyArgument(parent, operand, [])))
          && ArrayOwnership.Statements(scope).All(statement => IrTree.Expressions(statement).All(root => !root.Equals(list)));
        // A list in a list, or one other places share, may change through another name of it: an element put in, moved or taken out.
        // Appending moves none.
        var changed = (list is IrCollection || list.Type.IsList && this.IsSharedCollection(list.Type)) && NamedAfterAChange(scope, list.Type, Names);
        if (!Stable(list) || Touched(list) || !readOnly || changed)
          continue;
        if (Stable(index)) {
          yield return (local, element, null);
        } else if (Unchanging(index, stored)) {
          // A position something there changes is taken where the variable is declared, as the variable takes its element there (#2549).
          var position = new IrLocal(local.Name + "At", index.Type);
          yield return (local, element with { Arguments = [list, new IrLocalRef(position)] }, new IrDeclare(position, index));
        }
      }
    }

    /// <summary>
    /// Whether a block may name a variable after it changes a list of a type, an element put in, moved or taken out (#2852). The
    /// value a list takes is read before the list changes, and what one branch of a condition does the other does not see; any other
    /// statement that holds both, a loop among them, counts as naming the variable after the change.
    /// </summary>
    private static bool NamedAfterAChange(IrBlock block, IrType list, Func<IrStmt, bool> names) {
      bool IsChange(IrExpr node) => node is IrCollection {
        Op: IrCollectionOp.ListSet or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast or IrCollectionOp.ListClear,
        Arguments: [var changed, ..]
      } && changed.Type == list;
      var after = false;
      foreach (var statement in block.Statements) {
        var named = names(statement);
        var changes = IrTree.Nodes(new IrBlock([statement])).Count(IsChange);
        if (named && (after || changes > 0 && !(statement switch {
          IrIf choice => !IrTree.Nodes(choice.Condition).Any(IsChange) && IrTree.Blocks(choice).All(branch => !NamedAfterAChange(branch, list, names)),
          IrExprStmt { Expression: var root } => changes == 1 && IsChange(root),
          _ => false
        })))
          return true;
        after |= changes > 0;
      }

      return false;
    }

    /// <summary>
    /// Whether a function of the module - a method called directly among them, once objects are lowered - only reads the rows of a field's list of arrays: it names the
    /// field only to read an element of the list or to count it, reads a row - or a variable it gives a row once - only for an element
    /// or its length, stores into no row, steps none, stores no field of that name, makes no closure, and what it calls reads the rows
    /// only as well or touches no such field (#2563, stream/tsc-4.js).
    /// </summary>
    private bool ReadsFieldOnly(string name, IrField field, HashSet<string> visiting) {
      if (!visiting.Add(name))
        return true;

      var callee = this._module.Functions.FirstOrDefault(function => function.Name == name);
      if (callee is null)
        return false;

      var nodes = IrTree.Nodes(callee.Body).ToList();
      var statements = ArrayOwnership.Statements(callee.Body).ToList();
      bool Field(IrExpr expression) => expression is IrFieldLoad load && load.Field == field;
      bool RowRead(IrExpr expression) => expression is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, _] } && Field(list);
      var rows = statements.OfType<IrDeclare>().Where(declare => declare.Initializer is { } value && RowRead(value)).Select(declare => declare.Local)
        .ToHashSet(ReferenceEqualityComparer.Instance);
      if (rows.Any(row => statements.Count(statement => statement is IrDeclare declare && ReferenceEquals(declare.Local, row)) != 1
          || statements.Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, row))
          || nodes.Any(node => node is IrBind bind && ReferenceEquals(bind.Local, row))))
        return false;

      bool Row(IrExpr expression) => RowRead(expression) || expression is IrLocalRef { Local: var local } && rows.Contains(local);
      return !nodes.Any(node => node is IrLambda or IrInvoke || node is IrMethodCall
          || node is IrStep { Target: IrArrayLoad { Array: var stepped } } && Row(stepped))
        && statements.All(statement => statement is not IrFieldStore store || store.Field != field)
        && statements.All(statement => statement is not IrStore { Array: var stored } || !Row(stored))
        && statements.All(statement => IrTree.Expressions(statement).All(root => !Field(root)
          && (!Row(root) || statement is IrDeclare declare && rows.Contains(declare.Local) && RowRead(root))))
        && nodes.All(parent => IrTree.Operands(parent).All(operand =>
          Field(operand) ? parent is IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount } use && ReferenceEquals(use.Arguments[0], operand)
          : !Row(operand) || parent is IrArrayLoad load && ReferenceEquals(load.Array, operand) || parent is IrArrayLength))
        && nodes.All(node => node switch {
          IrCall call => this.FieldsTouched(call.Function) is { } fields && !fields.Contains(field) || this.ReadsFieldOnly(call.Function, field, visiting),
          _ => true
        });
    }

    /// <summary>
    /// Whether <paramref name="parent"/> is a call of a function of the module - a direct call of a method is one once objects are lowered - that is given
    /// <paramref name="argument"/>, a list of arrays, and only reads it: the parameter named only to count the list or to read an
    /// element of one of its arrays, or handed on to a call that only reads it (#2563); a row it gives a variable once is read
    /// the same way.
    /// </summary>
    private bool ReadOnlyArgument(IrExpr parent, IrExpr argument, HashSet<(string, int)> visiting) {
      var (name, index) = parent switch {
        IrCall call => (call.Function, IndexOf(call.Arguments, argument)),
        _ => (null, -1)
      };
      if (name is null || index < 0)
        return false;
      if (!visiting.Add((name, index)))
        return true;

      var callee = this._module.Functions.FirstOrDefault(function => function.Name == name);
      if (callee is null || index >= callee.Parameters.Count || !callee.Parameters[index].Type.IsList)
        return false;

      var parameter = callee.Parameters[index];
      var nodes = IrTree.Nodes(callee.Body).ToList();
      if (ArrayOwnership.Statements(callee.Body).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, parameter))
          || nodes.Any(node => node is IrBind bind && ReferenceEquals(bind.Local, parameter) || node is IrLambda))
        return false;

      // Each use where it stands: a row read is the array of an element read or measured, never stored into, stepped or named otherwise.
      var statements = ArrayOwnership.Statements(callee.Body).ToList();
      bool Names(IrExpr expression) => expression is IrLocalRef { Local: var named } && ReferenceEquals(named, parameter);
      bool IsRow(IrExpr expression) => expression is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, _] } && Names(list);
      // A variable declared once with a row and never given another, `const sbox = octetTables[k];`, reads the row where it is
      // named (block/darkcrypt-khufu512.js): it is a row read as the row is.
      var rows = statements.OfType<IrDeclare>().Where(declare => declare.Initializer is { } row && IsRow(row)).Select(declare => declare.Local)
        .Where(local => statements.Count(statement => statement is IrDeclare other && ReferenceEquals(other.Local, local)) == 1
          && !statements.Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, local))
          && !nodes.Any(node => node is IrBind bind && ReferenceEquals(bind.Local, local)))
        .ToHashSet(ReferenceEqualityComparer.Instance);
      bool IsHeldRow(IrExpr expression) => expression is IrLocalRef { Local: var held } && rows.Contains(held);
      bool Declares(IrStmt statement, IrExpr root) => statement is IrDeclare { Local: var declared, Initializer: var value } && ReferenceEquals(value, root) && rows.Contains(declared);
      return nodes.All(parent => IrTree.Operands(parent).All(operand =>
          Names(operand) ? parent is IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet } use && ReferenceEquals(use.Arguments[0], operand) || this.ReadOnlyArgument(parent, operand, visiting)
          : !IsRow(operand) && !IsHeldRow(operand) || parent is IrArrayLoad load && ReferenceEquals(load.Array, operand) || parent is IrArrayLength))
        && !nodes.Any(node => node is IrStep { Target: IrArrayLoad { Array: var stepped } } && (IsRow(stepped) || IsHeldRow(stepped)))
        && statements.All(statement => statement is not IrStore { Array: var stored } || !IsRow(stored) && !IsHeldRow(stored) && !Names(stored))
        && statements.All(statement => IrTree.Expressions(statement).All(root => !Names(root) && !IsHeldRow(root) && (!IsRow(root) || statement is IrStore || Declares(statement, root))));

      static int IndexOf(IReadOnlyList<IrExpr> arguments, IrExpr argument) {
        for (var at = 0; at < arguments.Count; ++at)
          if (ReferenceEquals(arguments[at], argument))
            return at;
        return -1;
      }
    }

    /// <summary>
    /// A block with the variables whose array it gives to a field, <c>this.Lr = Lr;</c>, read as the field after that
    /// up to their last use: the field and the variable name one array, as .NET has it, which a later write through
    /// the variable must reach - Rust would have moved or copied the vector into the field. Only where nothing gives the
    /// field another array, or the variable or its object another value, until then, and no closure captures the
    /// variable (#2484).
    /// </summary>
    private IrBlock GivenToFields(IrFunction function, IrBlock block, IReadOnlyDictionary<string, HashSet<IrField>> stored, HashSet<object?> captured) {
      var statements = new List<IrStmt>(block.Statements.Count);
      var changed = false;
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        var inner = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
        if (inner.Count > 0) {
          var walked = inner.Select(child => this.GivenToFields(function, child, stored, captured)).ToList();
          if (!walked.SequenceEqual(inner, ReferenceEqualityComparer.Instance)) {
            statement = statement is IrBlock ? walked[0] : IrTree.With(statement, IrTree.Expressions(statement), walked);
            changed = true;
          }
        }

        statements.Add(statement);
        if (statement is not IrFieldStore { Target: IrLocalRef { Local: var owner, Type.IsObject: true } target, Field: var field, Value: IrLocalRef { Local: { Type.IsArray: true } local } }
            || function.Parameters.Contains(local) || captured.Contains(local))
          continue;

        var rest = block.Statements.Skip(index + 1).ToList();
        bool Names(IrStmt other) => IrTree.Nodes(new IrBlock([other])).Any(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, local));
        var last = rest.FindLastIndex(Names);
        if (last < 0)
          continue;

        var scope = new IrBlock([.. rest.Take(last + 1)]);
        // A plain struct's copy stays alike where neither side is written; its field is read only where one is (#4730).
        if (this.IsPlain(owner.Type) && !IrClosures.Within(scope).SelectMany(other => this.Written(function, other))
              .Any(array => array is IrLocalRef { Local: var written } && ReferenceEquals(written, local) || array is IrFieldLoad { Field: var part } && part == field))
          continue;

        var nodes = IrTree.Nodes(scope).ToList();
        var reassigned = ArrayOwnership.Statements(scope).Any(other => other is IrAssign assign && (ReferenceEquals(assign.Local, local) || ReferenceEquals(assign.Local, owner))
            || other is IrFieldStore again && again.Field == field)
          || nodes.Any(node => node is IrBind bind && (ReferenceEquals(bind.Local, local) || ReferenceEquals(bind.Local, owner)) || node is IrInvoke
            || node is IrCall call && stored.TryGetValue(call.Function, out var fields) && fields.Contains(field)
            || node is IrMethodCall method && Implementations(method, this._classes).Any(name => !stored.TryGetValue(name, out var fields) || fields.Contains(field)));
        if (reassigned)
          continue;

        if (this.HeldTwiceAndWritten(function, (IrFieldStore)statement, local, scope)) {
          this._construct = $"the function '{function.Name}'";
          this.Refuse("an array two places keep that is written after");
          continue;
        }

        var load = new IrFieldLoad(target, field);
        statements.AddRange(AliasSpecialization.Rewrite(scope, expression => expression is IrLocalRef reference && ReferenceEquals(reference.Local, local) ? load : expression).Statements);
        index += last + 1;
        changed = true;
      }

      return changed ? block with { Statements = statements } : block;
    }

    /// <summary>
    /// Whether the array a variable gives to a field is written, in what follows, while a second place keeps it as well: another
    /// field, or a constructor or a function that stores it, <c>const p = new Parts(a, b, c); p.k3 = a; a[1] = v;</c> (#3747).
    /// Each place has a vector of its own, so the write would reach only the one the variable is read as. A place that is given
    /// the array after the last write holds a copy that stays alike, and one given it before the variable was assigned again
    /// holds another array.
    /// </summary>
    private bool HeldTwiceAndWritten(IrFunction function, IrFieldStore store, IrLocal array, IrBlock scope) {
      var statements = IrClosures.Within(function.Body).ToList();
      var names = OtherNames(function, array);
      names.Add(array);

      bool Names(IrExpr value) => value is IrLocalRef { Local: var local } && names.Contains(local);
      int At(IrStmt statement) => statements.FindIndex(other => ReferenceEquals(other, statement));
      var writes = IrClosures.Within(scope).Where(statement => this.WritesArray(statement, Names)).Select(At).ToList();
      if (writes.Count == 0)
        return false;

      var here = At(store);
      var last = writes.Max();
      for (var index = 0; index <= last; ++index) {
        if (index == here || statements.Where((other, at) => at > index && at < here && other is IrAssign { Local: var assigned } && names.Contains(assigned)).Any())
          continue;

        if (statements[index] is IrFieldStore { Value: var value } second && Names(value) && second.Field != store.Field && this.FieldRead(second.Field)
            || IrTree.Expressions(statements[index]).SelectMany(IrTree.Nodes).Any(node => node switch {
              IrCall call => Kept([call.Function], call.Arguments, 0),
              IrMethodCall method => Kept(Implementations(method, this._classes).Where(name => this.MayRun(method, name, function)), method.Arguments, 1),
              _ => false
            }))
          return true;
      }

      return false;

      bool Kept(IEnumerable<string> callees, IReadOnlyList<IrExpr> arguments, int offset)
        => Enumerable.Range(0, arguments.Count).Where(at => Names(arguments[at])).Any(at => callees.Any(callee => this.KeepsArray(callee, at + offset, [])));
    }

    /// <summary>Whether a function stores the array it is given at a position in a field somebody reads, itself or through a function it gives the array to.</summary>
    private bool KeepsArray(string name, int position, HashSet<(string, int)> seen) {
      if (!seen.Add((name, position)) || this._module.Functions.FirstOrDefault(other => other.Name == name) is not { } function || position >= function.Parameters.Count)
        return false;

      var parameter = function.Parameters[position];
      bool Names(IrExpr value) => value is IrLocalRef { Local: var local } && ReferenceEquals(local, parameter);
      return IrClosures.Within(function.Body).Any(statement => statement is IrFieldStore { Value: var value } store && Names(value) && this.FieldRead(store.Field)
        || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrCall call
          && Enumerable.Range(0, call.Arguments.Count).Any(at => Names(call.Arguments[at]) && this.KeepsArray(call.Function, at, seen))));
    }

    /// <summary>The statements after a declaration, in the block that holds it; <see langword="null"/> where no block of the body holds it.</summary>
    private static IReadOnlyList<IrStmt>? After(IrBlock block, IrDeclare declaration) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        if (ReferenceEquals(statement, declaration))
          return [.. block.Statements.Skip(index + 1)];

        foreach (var child in statement is IrBlock nested ? [nested] : IrTree.Blocks(statement))
          if (After(child, declaration) is { } found)
            return found;
      }

      return null;
    }

    /// <summary>A block without the declarations of the variables, each in place of its position's where it has one.</summary>
    private static IrBlock Without(IrBlock block, IReadOnlyDictionary<IrLocal, IrExpr> aliases, IReadOnlyDictionary<IrLocal, IrStmt> positions) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        if (statement is IrDeclare declare && aliases.ContainsKey(declare.Local)) {
          if (positions.TryGetValue(declare.Local, out var position))
            statements.Add(position);
          continue;
        }

        statements.Add(statement switch {
          IrBlock nested => Without(nested, aliases, positions),
          _ when IrTree.Blocks(statement) is { Count: > 0 } blocks => IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(inner => Without(inner, aliases, positions))]),
          _ => statement
        });
      }

      return new IrBlock(statements);
    }

    /// <summary>The functions a call that selects its method by its object may run: those of every method of its slot.</summary>
    private static IEnumerable<string> Implementations(IrMethodCall call, IEnumerable<IrClassType> classes) => Implementations(call.Method, classes);

    /// <summary>The functions of every method of the slot of a method.</summary>
    private static IEnumerable<string> Implementations(IrMethod slot, IEnumerable<IrClassType> classes)
      => classes.SelectMany(type => type.Methods).Where(method => ReferenceEquals(method.Root, slot.Root)).Select(method => method.Function).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The fields every function stores, itself, through the closures it makes or through the functions it calls, a
    /// fixed point. A call that selects its method by its object stores what any method of its slot does. A call of a
    /// function value stores what any function value of the module may: the closures it makes, the functions it names
    /// and the methods it binds (#2670); a function outside the module stores none of its fields, as a call of one does.
    /// What a constructor of a class stores into its own object is not counted: that object is made by the
    /// construction, so no variable that lives across the call names one of its arrays - a <c>CreateInstance</c> a hash
    /// reaches gives the new instance its salt, not the instance whose salt a variable names.
    /// </summary>
    private static Dictionary<string, HashSet<IrField>> FieldsStored(IrModule module, IEnumerable<IrClassType> classes) {
      var constructors = classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
      var nodes = module.Functions.ToDictionary(function => function.Name, function => IrTree.Nodes(function.Body).ToList(), StringComparer.Ordinal);
      var values = nodes.Values.SelectMany(all => all).ToList();
      var lambdas = values.OfType<IrLambda>().ToList();
      static IEnumerable<IrField> Made(IEnumerable<IrLambda> made) => made.SelectMany(lambda => ArrayOwnership.Statements(lambda.Body)).OfType<IrFieldStore>().Select(store => store.Field);
      var stored = module.Functions.ToDictionary(function => function.Name,
        function => (HashSet<IrField>)[.. ArrayOwnership.Statements(function.Body).OfType<IrFieldStore>().Where(store => !IntoTheMadeObject(function, store, constructors)).Select(store => store.Field),
          .. Made(nodes[function.Name].OfType<IrLambda>())],
        StringComparer.Ordinal);
      // A name no function of the module has: what a call of a function value may run.
      const string Invoked = "";
      stored[Invoked] = [.. Made(lambdas)];
      IEnumerable<string> Callees(IEnumerable<IrExpr> within) => within.SelectMany(node => node switch {
        IrCall call => [call.Function],
        IrMethodCall method => Implementations(method, classes),
        IrInvoke => [Invoked],
        _ => Enumerable.Empty<string>()
      });
      var callees = module.Functions.ToDictionary(function => function.Name, function => Callees(nodes[function.Name]).Where(stored.ContainsKey).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
      callees[Invoked] = [.. Callees(lambdas.SelectMany(lambda => IrTree.Nodes(lambda.Body)))
        .Concat(values.OfType<IrFunctionRef>().Select(reference => reference.Function))
        .Concat(values.OfType<IrBoundMethod>().SelectMany(bound => Implementations(bound.Method, classes).Append(bound.Method.Function)))
        .Where(stored.ContainsKey).Distinct(StringComparer.Ordinal)];
      for (var changed = true; changed;) {
        changed = false;
        foreach (var (name, called) in callees) {
          var own = stored[name];
          foreach (var callee in called) {
            var before = own.Count;
            own.UnionWith(stored[callee]);
            changed |= own.Count != before;
          }
        }
      }

      stored.Remove(Invoked);
      return stored;
    }

    /// <summary>Whether a store is one a constructor makes into the object it is constructing, through the receiver it is given.</summary>
    private static bool IntoTheMadeObject(IrFunction function, IrFieldStore store, HashSet<string> constructors)
      => constructors.Contains(function.Name) && store.Target is IrLocalRef { Local: var target } && ReferenceEquals(target, function.Parameters.FirstOrDefault());

  }

}
