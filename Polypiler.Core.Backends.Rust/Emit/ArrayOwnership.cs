using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>Who holds an array a variable or a result of a function names.</summary>
internal enum ArrayHolder {

  /// <summary>Not an array.</summary>
  None,

  /// <summary>The variable owns it: a <c>Vec&lt;T&gt;</c>, created in the function or given back by a call that created it.</summary>
  Owned,

  /// <summary>The variable borrows it from a parameter: <c>&amp;[T]</c> or <c>&amp;mut [T]</c>.</summary>
  Borrowed

}

/// <summary>What one function does with arrays: which parameters it writes, what its result is, and who holds the array of each local.</summary>
internal sealed class FunctionArrays {

  /// <summary>The indices of the array parameters the function writes, directly or through a callee: <c>&amp;mut [T]</c>.</summary>
  public SortedSet<int> MutableParameters { get; } = [];

  /// <summary>The indices of the array parameters the function assigns a new array to: never written, they are copied into a vector of their own.</summary>
  public SortedSet<int> CopiedParameters { get; } = [];

  /// <summary>The indices of the pointer parameters the function writes through, directly or through a callee: a <c>&amp;mut [T]</c> region.</summary>
  public SortedSet<int> MutablePointers { get; } = [];

  /// <summary>
  /// The indices of the array parameters a variable holds with a new array, written and given back, where every caller gives the
  /// result back to the variable it passes, the only holder of its array, <c>excluded = exclude(table, excluded)</c> of compression/ppmd.js (#3165): moved in
  /// and out as the vector itself, <c>Vec&lt;T&gt;</c>.
  /// </summary>
  public SortedSet<int> MovedParameters { get; } = [];

  /// <summary>Who holds the array the function returns.</summary>
  public ArrayHolder Result { get; set; }

  /// <summary>
  /// Whether the array the function returns may be a copy of a field's or of a list's element, which the IR
  /// shares with the field: a caller may read it, and refuses to write it.
  /// </summary>
  public bool CopiedResult { get; set; }

  /// <summary>The indices of the parameters a borrowed result may borrow from.</summary>
  public SortedSet<int> ResultParameters { get; } = [];

  /// <summary>Who holds the array of each array local.</summary>
  public Dictionary<IrLocal, ArrayHolder> Locals { get; } = [];

  /// <summary>The array locals that are written: a <c>let mut</c> vector or a <c>&amp;mut</c> borrow.</summary>
  public HashSet<IrLocal> MutableLocals { get; } = [];

  /// <summary>The array locals that name the array a field of an object holds, each with the load it is declared with.</summary>
  public Dictionary<IrLocal, IrFieldLoad> FieldAliases { get; } = [];

  /// <summary>The variables whose fields' arrays the function writes in place (<c>o.items[i] = v</c>), directly or through a callee.</summary>
  public HashSet<IrLocal> WrittenFieldTargets { get; } = [];

  /// <summary>
  /// The element types of the arrays the function may write that none of its own variables made and no array parameter
  /// brought: the array of a field, of a list's element or of a global, directly or through a callee (#3183);
  /// <see cref="IrType.Void"/> where a function value runs that may write any.
  /// </summary>
  public HashSet<IrType> WrittenElsewhere { get; } = [];

  /// <summary>
  /// The declarations and assignments that move an array from one variable into another: an array the
  /// function made, which the source variable never names again, so the vector changes owner instead of
  /// being shared or cloned.
  /// </summary>
  public HashSet<IrStmt> Moves { get; } = new(ReferenceEqualityComparer.Instance);

  /// <summary>Why the arrays of the function have no safe Rust form, or <see langword="null"/>.</summary>
  public string? Problem { get; set; }

  /// <summary>The same facts, for the fixed point to compare.</summary>
  public string Key => $"{string.Join(",", this.MutableParameters)}|{this.Result}|{this.CopiedResult}|{string.Join(",", this.ResultParameters)}|{string.Join(",", this.MutablePointers)}|{string.Join(",", this.MovedParameters)}|{this.WrittenElsewhere.Count}";

}

/// <summary>
/// The ownership analysis of arrays, which decides the Rust form of every array a module names. An
/// array of the IR is a reference that several variables may share; Rust lets one owner hold it and
/// others borrow it. The variables of a function that one array may flow into are grouped (an
/// assignment, a declaration, a return, a call that gives back a borrowed parameter join their
/// groups); a group holds a new array (<c>Vec&lt;T&gt;</c>), a parameter's (<c>&amp;[T]</c>, or
/// <c>&amp;mut [T]</c> where any variable of the group is written), never both. A group that is
/// written and has more than one owner, or an owned and a borrowed array, is refused: safe Rust has
/// no shared mutable array; one nothing writes is a value, copied where it changes hands. A constant table is never in a group: the IR reads its elements only, and lets no variable
/// hold it. Parameters written by a callee are written by the caller, and a borrowed result a caller
/// writes through is exclusive; the facts of the functions are computed to their fixed point.
/// </summary>
internal static class ArrayOwnership {

  /// <summary>The array a view of it is made of, through views of views, or <see langword="null"/>.</summary>
  private static IrExpr? ViewRoot(IrExpr view) => view switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } operation => operation.Arguments[0].Type.IsArray ? operation.Arguments[0] : ViewRoot(operation.Arguments[0]),
    _ => null
  };

  /// <summary>
  /// Whether a function writes the elements of a writable view variable: a store, a step, a copy into it or a
  /// fill of it, through the variable or a view made of it - directly, or held by another view variable the
  /// function writes - or handed to a function of <paramref name="functions"/> that writes the view it takes (#2861).
  /// </summary>
  internal static bool WritesView(IrFunction function, IrLocal local, IReadOnlyDictionary<string, IrFunction>? functions = null)
    => WritesView(function, local, [], functions);

  // A variable of one function is told from one of another by the function's name, since the two may be equal records.
  private static bool WritesView(IrFunction function, IrLocal local, HashSet<(string, IrLocal)> seen, IReadOnlyDictionary<string, IrFunction>? functions) {
    if (local.Type.Kind != IrTypeKind.Span || !seen.Add((function.Name, local)))
      return false;
    if (function.Locals.Any(variable => variable.Type.IsPointer) && PointerRegions.Of(function).Written.Any(region => region.Kind == RegionKind.Variable && region.Owner == local))
      return true;

    bool Reaches(IrExpr view) => view is IrLocalRef reference && reference.Local == local
      || view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } operation && Reaches(operation.Arguments[0]);
    return Statements(function.Body).Any(statement => statement switch {
      IrStore { Array: var target } => Reaches(target),
      IrExprStmt { Expression: IrStep { Target: IrArrayLoad { Array: var target } } } => Reaches(target),
      IrDeclare { Local: var derived, Initializer: { } view } when derived != local && Reaches(view) => WritesView(function, derived, seen, functions),
      IrAssign { Local: var derived, Value: var view } when derived != local && Reaches(view) => WritesView(function, derived, seen, functions),
      _ => false
    } || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node switch {
      IrIntrinsic { Op: IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.ViewFill } operation => Reaches(operation.Arguments[operation.Op == IrIntrinsicOp.ViewFill ? 0 : 1]),
      IrCall call when functions is not null && functions.TryGetValue(call.Function, out var callee) => call.Arguments.Take(callee.Parameters.Count).Select((argument, index) => (argument, index))
        .Any(handed => Reaches(handed.argument) && WritesView(callee, callee.Parameters[handed.index], seen, functions)),
      _ => false
    }));
  }

  private static readonly object _result = new();

  /// <summary>The facts of every function of a module, by name.</summary>
  public static IReadOnlyDictionary<string, FunctionArrays> Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var facts = module.Functions.ToDictionary(function => function.Name, _ => new FunctionArrays(), StringComparer.Ordinal);
    // The functions whose borrowed result a caller writes through: their result is an exclusive borrow.
    var writtenResults = new HashSet<string>(StringComparer.Ordinal);
    var byName = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var foreignByName = module.ForeignFunctions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    // The functions one call of a method may run, by each of them: the method's and those that override it.
    var overrides = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Where(method => facts.ContainsKey(method.Function))
      .GroupBy(method => method.Root.Function, StringComparer.Ordinal).Select(slot => slot.Select(method => method.Function).Distinct(StringComparer.Ordinal).ToArray()).Where(slot => slot.Length > 1)
      .SelectMany(slot => slot.Select(name => (name, slot))).ToLookup(pair => pair.name, pair => pair.slot, StringComparer.Ordinal);
    for (var round = 0; round <= 2 * module.Functions.Count + 1; ++round) {
      var changed = false;
      foreach (var function in module.Functions) {
        var before = facts[function.Name].Key;
        var results = writtenResults.Count;
        var analysed = Analyse(function, facts, writtenResults, byName, foreignByName);
        foreach (var other in overrides[function.Name].SelectMany(slot => slot).Where(name => name != function.Name))
          analysed.WrittenElsewhere.UnionWith(facts[other].WrittenElsewhere);
        facts[function.Name] = analysed;
        changed |= facts[function.Name].Key != before || writtenResults.Count != results;
      }

      if (!changed)
        break;
    }

    return facts;
  }

  /// <summary>Every statement of a block and of the blocks inside it, outer ones first.</summary>
  public static IEnumerable<IrStmt> Statements(IrBlock block) {
    foreach (var statement in block.Statements) {
      yield return statement;
      foreach (var inner in IrTree.Blocks(statement))
        foreach (var nested in Statements(inner))
          yield return nested;
    }
  }

  private static FunctionArrays Analyse(IrFunction function, IReadOnlyDictionary<string, FunctionArrays> facts, HashSet<string> writtenResults, IReadOnlyDictionary<string, IrFunction> byName, IReadOnlyDictionary<string, IrForeignFunction> foreignByName) {
    var first = Analyse(function, facts, writtenResults, byName, foreignByName, null);
    var moves = first.Moves.Count == 0 ? null : first.Moves;
    return moves is null ? first : Analyse(function, facts, writtenResults, byName, foreignByName, moves);
  }

  /// <summary>
  /// The statements, in the order of the function, outer ones first, each with whether a loop holds it.
  /// </summary>
  private static IEnumerable<(IrStmt Statement, bool InLoop)> Ordered(IrBlock block, bool inLoop) {
    foreach (var statement in block.Statements) {
      yield return (statement, inLoop);
      var loop = inLoop || statement is IrWhile or IrDoWhile or IrFor;
      foreach (var inner in IrTree.Blocks(statement))
        foreach (var nested in Ordered(inner, loop))
          yield return nested;
    }
  }

  /// <summary>Whether a statement names a variable in its own expressions, declares or assigns it.</summary>
  private static bool Names(IrStmt statement, IrLocal local)
    => statement is IrDeclare declare && declare.Local == local || statement is IrAssign assign && assign.Local == local
      || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef reference && reference.Local == local);

  /// <summary>
  /// The moves of a function among the links of its first pass: <c>x = y</c> of two array locals, outside every
  /// loop, where <c>y</c> holds an array the function made with no parameter in its group, and nothing after the
  /// statement names <c>y</c>.
  /// </summary>
  private static void FindMoves(IrFunction function, FunctionArrays result, Func<object, object> find, HashSet<object> owned) {
    var ordered = Ordered(function.Body, false).ToList();
    for (var index = 0; index < ordered.Count; ++index) {
      var (statement, inLoop) = ordered[index];
      var (target, source) = MoveOf(statement);
      if (target is null || source is null || inLoop || target == source || function.Parameters.Contains(target) || function.Parameters.Contains(source)
          || result.FieldAliases.ContainsKey(source) || result.FieldAliases.ContainsKey(target)
          || !owned.Contains(find(source)) || function.Parameters.Any(parameter => find(parameter) == find(source))
          || ordered.Skip(index + 1).Any(after => Names(after.Statement, source)))
        continue;

      result.Moves.Add(statement);
    }
  }

  /// <summary>Whether a value gives a new array, which no variable holds yet: one made, or a call's that makes its result.</summary>
  private static bool GivesNew(IrExpr value, IReadOnlyDictionary<string, FunctionArrays> facts) => value switch {
    IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.StrToCodeUnits or IrIntrinsicOp.StrSplit or IrIntrinsicOp.ViewToArray } => true,
    IrCall call => facts.TryGetValue(call.Function, out var callee) && callee.Result != ArrayHolder.Borrowed,
    _ => false
  };

  /// <summary>What may hold a parameter's own array: the parameter, and whatever is given the array of one that may.</summary>
  private static HashSet<object> Holders(IrLocal parameter, List<(object Target, object Source)> flows) {
    var holders = new HashSet<object>(ReferenceEqualityComparer.Instance) { parameter };
    for (var grown = true; grown;) {
      grown = false;
      foreach (var (target, source) in flows)
        grown |= holders.Contains(source) && holders.Add(target);
    }

    return holders;
  }

  /// <summary>The variables of a statement that gives one array variable another's array, <c>x = y</c>; nulls for any other statement.</summary>
  internal static (IrLocal? Target, IrLocal? Source) MoveOf(IrStmt statement) => statement switch {
    IrDeclare { Local.Type.IsArray: true, Initializer: IrLocalRef { Local: var from } } declare => (declare.Local, from),
    IrAssign { Local.Type.IsArray: true, Value: IrLocalRef { Local: var from } } assign => (assign.Local, from),
    _ => (null, null)
  };

  private static FunctionArrays Analyse(IrFunction function, IReadOnlyDictionary<string, FunctionArrays> facts, HashSet<string> writtenResults, IReadOnlyDictionary<string, IrFunction> byName, IReadOnlyDictionary<string, IrForeignFunction> foreignByName, HashSet<IrStmt>? moves) {
    var result = new FunctionArrays();
    var groups = new Groups();
    // The same unions but for the moves, a variable given the array of one read for the last time: one owner after the other, never two at once.
    var shared = new Groups();
    IrStmt? current = null;
    var written = new List<object>();
    var writtenBy = new Dictionary<IrStmt, HashSet<IrLocal>>(ReferenceEqualityComparer.Instance);
    var writtenAnywhere = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance);
    // The statements that write an array none of the variables they name made, by the types of its elements: a list, a field or a
    // global may hold there what a variable handed on (#3183). A write of no one statement is one at any time.
    var elsewhereBy = new Dictionary<IrStmt, HashSet<IrType>>(ReferenceEqualityComparer.Instance);
    var elsewhereAnywhere = new HashSet<IrType>();
    var created = new List<object>();
    var problems = new List<string>();
    // The variables given a choice of a field's array and another (#1422): each holds a copy of the field's, as a read of the field as a whole does.
    var copies = new List<object>();
    // The copies that may be told from what they copy, which nothing may write.
    var attached = new List<object>();
    // What is given an array a method's object may hold, besides the copies: a write of one may be a write of a kept array.
    var reached = new List<object>();
    // Who is given whose array, target from source: the variables that may hold a parameter's own array are those it reaches.
    var flows = new List<(object Target, object Source)>();
    var reassigned = Statements(function.Body).OfType<IrAssign>().Select(assign => assign.Local).ToHashSet(ReferenceEqualityComparer.Instance);

    void Link(object node, IrExpr value) {
      switch (value) {
        case IrLocalRef reference:
          groups.Union(node, reference.Local);
          flows.Add((node, reference.Local));
          // A variable returned leaves the function with its array: two returned on two paths never hold one at once (#2517).
          if (!(node is IrLocal && current is IrDeclare or IrAssign && Moves.IsLast(function.Body, current, reference.Local)) && !(node == _result && current is IrReturn))
            shared.Union(node, reference.Local);
          break;
        case IrNewArray:
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.StrToCodeUnits or IrIntrinsicOp.StrSplit or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.EnumNames or IrIntrinsicOp.EnumValues }:
          created.Add(node);
          break;
        case IrInvoke { Callee: IrLambda lambda } when MakesItsResult(lambda):
          // A closure called where it is made that gives back an array it makes (gift-cofb.js's `this._key ? new
          // Uint8Array(this._key) : null`, whose branch needs statements, #2872): a new array, as a call that makes one gives.
          created.Add(node);
          break;
        case IrCall call when facts.TryGetValue(call.Function, out var callee):
          if (callee.Result == ArrayHolder.Borrowed)
            foreach (var index in callee.ResultParameters)
              Link(node, call.Arguments[index]);
          else
            created.Add(node);
          if (callee.CopiedResult) {
            copies.Add(node);
            attached.Add(node);
          }
          break;
        case IrConditional choice:
          foreach (var branch in new[] { choice.WhenTrue, choice.WhenFalse }) {
            if (branch is IrFieldLoad { Target.Type.IsObject: true } && node is IrLocal) {
              created.Add(node);
              copies.Add(node);
              attached.Add(node);
            } else {
              Link(node, branch);
            }
          }
          break;
        case IrCollection { Op: IrCollectionOp.ListCopyToArray }:
          created.Add(node);
          break;
        case IrMethodCall method:
          // A method its object's class selects gives the vector its trait returns.
          created.Add(node);
          reached.Add(node);
          if (facts.TryGetValue(method.Method.Function, out var slot) && slot.CopiedResult) {
            copies.Add(node);
            attached.Add(node);
          }
          break;
        case IrFieldLoad { Target: { Type.IsObject: true } or IrLocalRef { Type.IsStruct: true } } load when node is IrLocal alias && !(load.Target.Type.IsObject && (current is IrAssign || reassigned.Contains(alias))):
          // A variable that names a field's array, as `var s = this._s;`: it borrows the field's cell. One given it
          // later, `ad = this._ad;` after `let ad = [];`, holds a copy as the choice of a field's array and another does (#2517),
          // and so does one declared with a field's array and given another later (#2549).
          if (!result.FieldAliases.TryAdd(alias, load))
            problems.Add($"the variable '{alias.Name}' given the arrays of two fields");
          break;
        case IrFieldLoad { Target.Type.IsObject: true }:
        case IrCollection { Op: IrCollectionOp.ListGet }:
        case IrGlobalRef:
          // The field's array, a list's element or a module's table given back or bound as a whole: a copy, as a read of
          // the field as a whole is, which no one may write - the IR shares it with the field, the list or the module.
          // One whose object or list is read no more in that part may be written: no one else sees it (#2549).
          created.Add(node);
          copies.Add(node);
          if (!(node is IrLocal && current is IrDeclare or IrAssign && value switch {
            IrFieldLoad field => DetachedCopies.IsDetached(function, current, field),
            IrCollection element => DetachedCopies.IsDetached(function, current, element),
            _ => false
          }))
            attached.Add(node);
          break;
        case IrThrowExpression:
          // A branch that throws gives no array: the other one alone says who owns it (#4462).
          break;
        case IrNull:
          // Null holds no array: the variable is an Option, which ArrayNullness finds.
          break;
        case IrAwait { Operand: IrAsync { Op: IrAsyncOp.WhenAll } }:
          created.Add(node);
          break;
        case IrAwait { Operand: IrAsync { Op: IrAsyncOp.FromResult } result }:
          Link(node, result.Arguments[0]);
          break;
        case IrAwait { Operand: IrCall awaitedCall }:
          Link(node, awaitedCall);
          break;
        case IrBind bind:
          Link(bind.Local, bind.Value);
          groups.Union(node, bind.Local);
          flows.Add((node, bind.Local));
          shared.Union(node, bind.Local);
          break;
        default:
          problems.Add($"an array of the form {value.GetType().Name[2..]}");
          break;
      }
    }

    void Elsewhere(IrType element) {
      result.WrittenElsewhere.Add(element);
      if (current is null)
        elsewhereAnywhere.Add(element);
      else if (elsewhereBy.TryGetValue(current, out var types))
        types.Add(element);
      else
        elsewhereBy[current] = [element];
    }

    void Write(IrExpr array) {
      if (array is not (IrLocalRef or IrConditional or IrNewArray or IrNull or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }) && !(array is IrCall made && facts.TryGetValue(made.Function, out var maker) && !maker.CopiedResult))
        Elsewhere((array.Type.IsView ? ViewRoot(array)?.Type : array.Type)?.Element ?? IrType.Void);
      switch (array) {
        case IrLocalRef reference:
          written.Add(reference.Local);
          // Which statement writes it, for the variables that hold one array only to read it (#3183); a write of no one statement is one at any time.
          if (current is null)
            writtenAnywhere.Add(reference.Local);
          else if (writtenBy.TryGetValue(current, out var locals))
            locals.Add(reference.Local);
          else
            writtenBy[current] = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance) { reference.Local };
          break;
        case IrFieldLoad { Target: IrLocalRef target }:
          result.WrittenFieldTargets.Add(target.Local);
          break;
        case IrCall call when facts.TryGetValue(call.Function, out var callee) && callee.Result == ArrayHolder.Borrowed:
          writtenResults.Add(call.Function);
          foreach (var index in callee.ResultParameters)
            Write(call.Arguments[index]);
          break;
        case IrConditional choice:
          Write(choice.WhenTrue);
          Write(choice.WhenFalse);
          break;
      }
    }

    foreach (var local in function.Parameters.Concat(function.Locals).Where(local => local.Type.IsArray))
      groups.Add(local);

    // A store through a pointer writes its region: the pinned array, or the region of a pointer parameter.
    var pointers = PointerRegions.Of(function);
    void WriteRegion(PointerRegion? region) {
      if (region is { Kind: RegionKind.Variable, Owner.Type.IsArray: true })
        Write(new IrLocalRef(region.Owner));
      else if (region is { Kind: RegionKind.Parameter })
        result.MutablePointers.Add(function.Parameters.ToList().IndexOf(region.Owner));
    }

    // What a function called writes that its caller hands it no array for; one the module does not hold may write any.
    void WrittenBy(string name) {
      if (facts.TryGetValue(name, out var callee))
        foreach (var element in callee.WrittenElsewhere.ToList())
          Elsewhere(element);
      else
        Elsewhere(IrType.Void);
    }

    foreach (var region in pointers.Written)
      WriteRegion(region);

    foreach (var statement in Statements(function.Body)) {
      current = statement;
      switch (statement) {
        case IrDeclare or IrAssign when moves is not null && moves.Contains(statement):
          // The array changes owner: the two variables never hold it at once.
          break;
        case IrDeclare { Local.Type.IsArray: true, Initializer: { } initializer } declare:
          Link(declare.Local, initializer);
          break;
        case IrAssign { Local.Type.IsArray: true } assign:
          Link(assign.Local, assign.Value);
          break;
        case IrReturn { Value: { Type.IsArray: true } value }:
          Link(_result, value);
          break;
        case IrStore store:
          Write(store.Array);
          break;
        case IrFieldStore store when RustEmitter.ElementOf(store.Target) is { } array:
          Write(array);
          break;
      }

      foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
        switch (node) {
          case IrStep { Target: IrArrayLoad load }:
            Write(load.Array);
            break;
          case IrLambda lambda:
            // What a closure writes, it writes where it is made or where it is called, below.
            foreach (var store in Statements(lambda.Body).OfType<IrStore>())
              Elsewhere(store.Array.Type.Element ?? IrType.Void);
            break;
          case IrInvoke { Callee: not IrLambda }:
            Elsewhere(IrType.Void);
            break;
          case IrMethodCall method:
            WrittenBy(method.Method.Function);
            break;
          case IrNew instance:
            WrittenBy(instance.Constructor.Function);
            break;
          case IrBind { Local.Type.IsArray: true } bind:
            current = null;
            Link(bind.Local, bind.Value);
            break;
          case IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy:
            Write(copy.Arguments[2]);
            break;
          case IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } fill:
            Write(fill.Arguments[0]);
            break;
          case IrCall call when facts.TryGetValue(call.Function, out var callee):
            WrittenBy(call.Function);
            foreach (var index in callee.MutableParameters)
              Write(call.Arguments[index]);
            foreach (var index in callee.MutablePointers)
              WriteRegion(pointers.Of(call.Arguments[index], false));
            // A writable view of an array the callee writes through writes the array.
            if (byName.TryGetValue(call.Function, out var target))
              for (var index = 0; index < call.Arguments.Count && index < target.Parameters.Count; ++index)
                if (ViewRoot(call.Arguments[index]) is { } viewed && WritesView(target, target.Parameters[index], byName))
                  Write(viewed);
            break;
          case IrForeignCall foreignCall when foreignByName.TryGetValue(foreignCall.Function, out var declared):
            for (var index = 0; index < foreignCall.Arguments.Count && index < declared.Parameters.Count; ++index)
              if (declared.Parameters[index].Marshal.Kind is IrMarshalKind.Array or IrMarshalKind.ByRef
                && declared.Parameters[index].Marshal.Direction != IrMarshalDirection.In)
                Write(foreignCall.Arguments[index]);
            break;
          case IrIntrinsic { Op: IrIntrinsicOp.ViewFill or IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy } operation
            when ViewRoot(operation.Arguments[operation.Op == IrIntrinsicOp.ViewFill ? 0 : 1]) is { } viewed:
            Write(viewed);
            break;
        }
      }

      if (statement is IrDeclare { Local.Type.IsView: true, Initializer: { } view } viewDeclare && ViewRoot(view) is { } root && WritesView(function, viewDeclare.Local, byName))
        Write(root);
    }

    if (writtenResults.Contains(function.Name))
      written.Add(_result);

    // A variable given a field's array, a list's element or one an enumeration gives writes what they hold.
    var elements = Statements(function.Body).SelectMany(statement => statement switch {
      IrForEachCollection loop => [loop.Element, loop.Value],
      IrForEachSequence loop => [loop.Element],
      _ => Array.Empty<IrLocal?>()
    }).OfType<IrLocal>().Where(local => local.Type.IsArray);
    var holding = copies.Concat(reached).Concat(result.FieldAliases.Keys).Concat(elements).Select(groups.Find).ToHashSet(ReferenceEqualityComparer.Instance);
    foreach (var local in writtenAnywhere.Where(local => local.Type.IsArray && holding.Contains(groups.Find(local)))) {
      current = null;
      Elsewhere(local.Type.Element!);
    }

    foreach (var (statement, locals) in writtenBy)
      foreach (var local in locals.Where(local => local.Type.IsArray && holding.Contains(groups.Find(local)))) {
        current = statement;
        Elsewhere(local.Type.Element!);
      }

    // Whether a statement's own expressions may write an array of a type that something other than the variables holds.
    bool WritesElsewhere(IrStmt statement, IrType element) => elsewhereAnywhere.Contains(element) || elsewhereAnywhere.Contains(IrType.Void)
      || elsewhereBy.TryGetValue(statement, out var types) && (types.Contains(element) || types.Contains(IrType.Void));

    // A group that holds an array the function made: each new array is one group of its own. An
    // array nothing writes is a value: who holds it cannot be told apart, so a group of a parameter
    // and a new array, or of two owners, copies it where it changes hands.
    var owned = created.Select(groups.Find).ToHashSet(ReferenceEqualityComparer.Instance);
    var writtenRoots = written.Select(groups.Find).ToHashSet(ReferenceEqualityComparer.Instance);
    // A copy is the field's array only where neither is written: .NET shares it.
    // Every copy is held by a variable or is the result: a result is written only through a borrowed one, never a copy.
    if (attached.FirstOrDefault(copy => writtenRoots.Contains(groups.Find(copy))) is IrLocal copied)
      problems.Add($"the variable '{copied.Name}' given a field's array or another one, and written");

    for (var index = 0; index < function.Parameters.Count; ++index) {
      var parameter = function.Parameters[index];
      if (!parameter.Type.IsArray)
        continue;

      var root = groups.Find(parameter);
      // A parameter given a new array, where nothing that may still hold the caller's array is written
      // (`if (short) { tmp = ...; key = tmp; }`): a copy of it, as one nothing writes is.
      var callers = owned.Contains(root) && writtenRoots.Contains(root) ? Holders(parameter, flows) : null;
      if (callers is not null && written.Any(callers.Contains) && groups.Find(_result) == root && !written.Contains(parameter) && MovedArrays.GivenBack(function, index, byName))
        result.MovedParameters.Add(index);
      else if (callers is not null && written.Any(callers.Contains))
        problems.Add($"the parameter '{parameter.Name}' and a new array in one variable");
      else if (owned.Contains(root))
        result.CopiedParameters.Add(index);
      if (writtenRoots.Contains(root) && callers is null && !result.MovedParameters.Contains(index))
        result.MutableParameters.Add(index);
    }

    // A vector the function owns is written where it is shared: one moved on or returned before the writes is not (#2517).
    var sharedWritten = written.Select(shared.Find).ToHashSet(ReferenceEqualityComparer.Instance);
    foreach (var local in function.Locals.Where(local => local.Type.IsArray)) {
      var root = groups.Find(local);
      var holder = !owned.Contains(root) && function.Parameters.Any(parameter => groups.Find(parameter) == root) ? ArrayHolder.Borrowed : ArrayHolder.Owned;
      var reads = holder == ArrayHolder.Owned && writtenRoots.Contains(root) && !result.FieldAliases.ContainsKey(local) && SharesLocal(local);
      result.Locals[local] = reads || result.FieldAliases.ContainsKey(local) || holder == ArrayHolder.Owned && writtenRoots.Contains(root) && BorrowsLocal(function, local) ? ArrayHolder.Borrowed : holder;
      if (!reads && writtenRoots.Contains(root) && (result.Locals[local] != ArrayHolder.Owned || sharedWritten.Contains(shared.Find(local))))
        result.MutableLocals.Add(local);
    }

    // A variable declared with another's array and only read while it lives, nor the other written or given another array then,
    // shares it, let b: &[T] = &a; (#3183): where it leaves the function, a collection or a closure it takes a copy instead.
    bool SharesLocal(IrLocal local) {
      if (written.Any(node => ReferenceEquals(node, local)) || writtenAnywhere.Contains(local) || reassigned.Contains(local))
        return false;

      foreach (var block in Blocks(function.Body)) {
        var at = block.Statements.ToList().FindIndex(statement => statement is IrDeclare { Initializer: IrLocalRef } declare && ReferenceEquals(declare.Local, local));
        if (at < 0)
          continue;

        var owner = ((IrLocalRef)((IrDeclare)block.Statements[at]).Initializer!).Local;
        if (!owner.Type.IsArray || function.Parameters.Contains(owner) || writtenAnywhere.Contains(owner) || Moves.IsLast(function.Body, block.Statements[at], owner))
          return false;

        bool Names(IrExpr node, IrLocal variable) => node is IrLocalRef reference && ReferenceEquals(reference.Local, variable);
        var following = block.Statements.Skip(at + 1).ToList();
        var last = following.FindLastIndex(statement => IrTree.Nodes(statement).Any(node => Names(node, local)));
        var living = Statements(new IrBlock([.. following.Take(last + 1)])).ToList();
        // An array something keeps is written where that is, in whatever way it is named there: no borrow, nor a copy, sees it.
        if (living.Any(statement => WritesElsewhere(statement, local.Type.Element!))
            && Statements(function.Body).Any(statement => SharedReads.Escaping(statement, variable => variable.Type.IsArray && groups.Find(variable) == groups.Find(owner), byName).Any()))
          return false;

        return !living.Any(statement => writtenBy.TryGetValue(statement, out var locals) && (locals.Contains(owner) || locals.Contains(local))
            || SharedReads.Escaping(statement, variable => ReferenceEquals(variable, local), byName).Any()
            || statement is IrDeclare { Local: var given } && ReferenceEquals(given, owner) || statement is IrAssign { Local: var target } && ReferenceEquals(target, owner)
            || statement is IrDeclare { Initializer: { } initial } && IrTree.Nodes(initial).Any(node => Names(node, local)) && initial.Type.IsOptionalReference
            || statement is IrAssign { Value: var value } && IrTree.Nodes(value).Any(node => Names(node, local)) && value.Type.IsOptionalReference
            || statement is IrReturn { Value: { } returned } && IrTree.Nodes(returned).Any(node => Names(node, local)))
          && !living.SelectMany(IrTree.Nodes).Any(node => node is IrLambda lambda && IrTree.Nodes(lambda.Body).Any(inner => Names(inner, local) || Names(inner, owner))
            || node is IrBind bind && (IrTree.Nodes(bind.Value).Any(inner => Names(inner, local))))
          && !Statements(function.Body).Any(statement => statement is IrDeclare { Local.Type.IsView: true, Initializer: { } view } && ViewRoot(view) is IrLocalRef { Local: var viewed } && (ReferenceEquals(viewed, local) || ReferenceEquals(viewed, owner)));
      }

      return false;
    }

    if (moves is null)
      FindMoves(function, result, groups.Find, owned);
    else
      result.Moves.UnionWith(moves);

    // Two owners of one array at once: Rust moves a vector, where the IR shares it. A move hands it from one to the next.
    // Grouped by the root itself: two variables of one name and type in two blocks are equal records, yet two arrays.
    // Owners that only read it while they share it each take a copy, which nothing tells apart (#3183).
    var arrays = function.Parameters.Concat(function.Locals).Where(local => local.Type.IsArray).ToList();
    var owners = function.Locals.Where(local => result.Locals.GetValueOrDefault(local) == ArrayHolder.Owned).GroupBy(groups.Find, ReferenceEqualityComparer.Instance)
      .Where(group => writtenRoots.Contains(group.Key)).SelectMany(group => group.GroupBy(shared.Find, ReferenceEqualityComparer.Instance))
      .Where(group => group.Count() > 1).FirstOrDefault(group => !ReadsShared(group.Key));
    if (owners is not null)
      problems.Add($"one array shared by the variables {string.Join(" and ", owners.Select(local => $"'{local.Name}'"))}");

    bool ReadsShared(object root) {
      var members = arrays.Where(local => shared.Find(local) == root).ToList();
      // A view of one writes it where the view is written, after the statement that makes it.
      if (members.Any(local => writtenAnywhere.Contains(local) || function.Parameters.Contains(local) || result.FieldAliases.ContainsKey(local) || attached.Contains(local))
        || Statements(function.Body).Any(statement => statement is IrDeclare { Local.Type.IsView: true, Initializer: { } view } && ViewRoot(view) is IrLocalRef { Local: var viewed } && members.Any(local => ReferenceEquals(local, viewed))))
        return false;
      if (SharedReads.WrittenWhileShared(function, members, writtenBy, statement => WritesElsewhere(statement, members[0].Type.Element!), value => GivesNew(value, facts), byName))
        return false;

      // Each holds its own array: one is mutable where it is written itself.
      foreach (var local in members.Where(local => !written.Any(node => ReferenceEquals(node, local))))
        result.MutableLocals.Remove(local);
      return true;
    }

    var returnedType = function.ReturnType.IsAsync ? function.ReturnType.Element! : function.ReturnType;
    if (returnedType.IsArray) {
      if (function.IsAsync) {
        result.Result = ArrayHolder.Owned;
      } else {
        var root = groups.Find(_result);
        var borrowed = function.Parameters.Select((parameter, index) => (parameter, index)).Where(pair => pair.parameter.Type.IsArray && groups.Find(pair.parameter) == root).ToList();
        result.Result = !owned.Contains(root) && borrowed.Count > 0 ? ArrayHolder.Borrowed : ArrayHolder.Owned;
        result.CopiedResult = copies.Any(copy => groups.Find(copy) == root);
        if (result.Result == ArrayHolder.Borrowed)
          foreach (var (_, index) in borrowed)
            result.ResultParameters.Add(index);
      }
    }

    result.Problem = problems.FirstOrDefault();
    return result;
  }

  /// <summary>
  /// Whether a variable can borrow the array or collection of the variable it is declared with, <c>let r = &amp;mut a;</c>
  /// (#1393): it is declared with another local that is read again later and never given another value, and from its declaration to its
  /// last read in the block that declares it nothing names the other variable, returns it or captures it in a
  /// lambda - the borrow ends before the owner is used again.
  /// </summary>
  internal static bool BorrowsLocal(IrFunction function, IrLocal local) {
    if (Statements(function.Body).Any(statement => statement is IrAssign assign && assign.Local == local))
      return false;

    foreach (var block in Blocks(function.Body)) {
      var at = block.Statements.ToList().FindIndex(statement => statement is IrDeclare { Initializer: IrLocalRef } declare && declare.Local == local);
      if (at < 0)
        continue;

      var owner = ((IrLocalRef)((IrDeclare)block.Statements[at]).Initializer!).Local;
      // Where the declaration reads the other variable for the last time, the value moves instead.
      if (function.Parameters.Contains(owner) || Moves.IsLast(function.Body, block.Statements[at], owner))
        return false;

      bool Refers(IrStmt statement, IrLocal variable) => IrTree.Nodes(statement).Any(node => node is IrLocalRef reference && reference.Local == variable);
      var following = block.Statements.Skip(at + 1).ToList();
      var last = following.FindLastIndex(statement => Refers(statement, local));
      var living = following.Take(last + 1).ToList();
      return !living.Any(statement => Refers(statement, owner))
        && !living.SelectMany(IrTree.Nodes).OfType<IrLambda>().Any(lambda => IrTree.Nodes(lambda.Body).Any(node => node is IrLocalRef reference && reference.Local == local))
        && !Statements(new IrBlock(living)).Any(statement => statement is IrReturn { Value: IrLocalRef reference } && reference.Local == local);
    }

    return false;
  }

  /// <summary>Every block of a body, the body first.</summary>
  private static IEnumerable<IrBlock> Blocks(IrBlock block) {
    yield return block;
    foreach (var statement in block.Statements)
      foreach (var inner in statement is IrBlock nested ? [nested] : IrTree.Blocks(statement))
        foreach (var deeper in Blocks(inner))
          yield return deeper;
  }

  /// <summary>Unions of the variables of a function and of the sentinel of its result.</summary>
  private sealed class Groups {

    private readonly Dictionary<object, object> _parents = new(ReferenceEqualityComparer.Instance);

    public void Add(object node) => this._parents.TryAdd(node, node);

    public bool Contains(object node) => this._parents.ContainsKey(node);

    public object Find(object node) {
      this.Add(node);
      var parent = this._parents[node];
      if (ReferenceEquals(parent, node))
        return node;

      var root = this.Find(parent);
      this._parents[node] = root;
      return root;
    }

    public void Union(object first, object second) {
      var a = this.Find(first);
      var b = this.Find(second);
      if (!ReferenceEquals(a, b))
        this._parents[b] = a;
    }

  }

  /// <summary>Whether every value a closure gives back is an array it makes: a new one, a variable of its own that holds only new ones, or what a closure of the same kind called where it is made gives.</summary>
  private static bool MakesItsResult(IrLambda lambda) {
    var statements = Statements(lambda.Body).ToList();
    bool Fresh(IrExpr value) => value switch {
      IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrNull => true,
      IrInvoke { Callee: IrLambda inner } => MakesItsResult(inner),
      IrConditional choice => Fresh(choice.WhenTrue) && Fresh(choice.WhenFalse),
      IrLocalRef { Local: var local } when lambda.Locals.Contains(local) => statements.All(statement => statement switch {
        IrDeclare { Local: var declared, Initializer: var initial } when declared == local => initial is null || Fresh(initial),
        IrAssign { Local: var assigned, Value: var given } when assigned == local => Fresh(given),
        _ => true
      }),
      _ => false
    };
    var results = statements.OfType<IrReturn>().ToList();
    return results.Count > 0 && results.All(result => result.Value is { } value && Fresh(value));
  }

}
