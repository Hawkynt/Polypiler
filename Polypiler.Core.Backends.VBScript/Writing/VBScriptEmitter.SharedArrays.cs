using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  private sealed partial class Writer {

    /// <summary>The union-find of the places that hold arrays: a local, a global, a field or the result of a function.</summary>
    private readonly Dictionary<object, object> _slotParents = new(ReferenceEqualityComparer.Instance);

    /// <summary>The places that always hold a VBScript array of their own and never a shared one.</summary>
    private readonly HashSet<object> _pinnedSlots = new(ReferenceEqualityComparer.Instance);

    /// <summary>The representatives of the classes of places that hold their arrays in a <c>ply_Arr</c>.</summary>
    private readonly HashSet<object> _sharedSlots = new(ReferenceEqualityComparer.Instance);

    /// <summary>The classes one of whose arrays an element is stored into.</summary>
    private readonly HashSet<object> _changedSlots = new(ReferenceEqualityComparer.Instance);

    /// <summary>The place of the elements of each type of list and map that holds arrays (#1799).</summary>
    private readonly Dictionary<IrType, object> _elementSlots = [];

    /// <summary>The place the function being written returns into, or <see langword="null"/> in a lambda.</summary>
    private object? _resultSlot;

    /// <summary>
    /// Finds the arrays VBScript has to share (#1785). The IR shares an array between every place it
    /// is given to; VBScript copies it on every assignment. Places an array, or an optional of one
    /// (#3434), moves between - a local, a
    /// parameter, a global, a field of a class, the result of a function and the elements of every list
    /// or map of one type (#1799) - form one class each. A class is shared when a copy into one of its
    /// places is one a run could tell from sharing (<see cref="AnalyzeArrayCopies"/>), or a store into
    /// an array a collection lends, and an element of an array of the class is stored: each place of it
    /// then holds a <c>ply_Arr</c>, given on with <c>Set</c>. Every other array stays a VBScript array,
    /// since a copy that is never changed is the same array to every run. A place the writer gives a
    /// form of its own - a local a lambda captures, a parameter of a lambda or of a function used as a
    /// value, a field of a structure, the key of a loop over a map, the element of a loop over a set or
    /// a sequence, the result of an iterator or of an async function - is pinned: it never joins a
    /// class, and a shared array copied into it is refused.
    /// </summary>
    private void AnalyzeSharedArrays(IrModule module) {
      this._structFields.UnionWith(module.Types.OfType<IrStructType>().SelectMany(type => type.Fields));
      this.AnalyzeKeptArrays(module);
      foreach (var function in module.Functions)
        this.PinSlots(function);

      var observed = new List<object>();
      var changed = new List<object>();
      foreach (var function in module.Functions) {
        this.AnalyzeArrayCopies(function);
        // The array a parameter is given in place of the caller's is not the caller's (#3469).
        observed.AddRange(function.Parameters.Where(parameter => IsReplaced(function.Body, parameter)));
        var lambdas = IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => Blocks(lambda.Body)).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var block in Blocks(function.Body))
          foreach (var statement in block.Statements)
            this.Join(statement, lambdas.Contains(block) ? null : function, observed, changed);
      }

      foreach (var global in module.Globals.Where(global => global.Initializer is not null)) {
        this.JoinCopy(null, global.Initializer!, global, observed);
        foreach (var node in DirectExprNodes(global.Initializer!))
          this.JoinExpression(null, node, observed, changed);
      }

      var stored = new HashSet<object>(changed, ReferenceEqualityComparer.Instance);
      observed.AddRange(module.Functions.SelectMany(function => this.KeptParameters(function, stored)));
      this._changedSlots.UnionWith(changed.Select(this.Find));
      foreach (var slot in observed.Select(this.Find).Where(this._changedSlots.Contains))
        this._sharedSlots.Add(slot);
      this._sequenceArraysChange = module.Functions.Any(function => Uses(function.Body) is var uses
        && Blocks(function.Body).SelectMany(block => block.Statements).OfType<IrForEachSequence>()
          .Any(loop => loop.Element.Type.IsArray && uses.GetValueOrDefault(loop.Element) is var held && held.All != held.Reads));
      this._unobservableCopies.Clear();
      this._ownedLocals.Clear();
    }

    /// <summary>Whether a loop over a sequence does more with an array it is given than read it.</summary>
    private bool _sequenceArraysChange;

    /// <summary>Pins the places of a function that the writer gives a form of their own.</summary>
    private void PinSlots(IrFunction function) {
      if (IrSequences.IsIterator(function)) {
        this._pinnedSlots.Add(function);
        this._pinnedSlots.UnionWith(function.Locals);
      }

      if (function.IsAsync)
        this._pinnedSlots.Add(function);
      foreach (var node in IrTree.Nodes(function.Body))
        switch (node) {
          case IrLambda lambda:
            this._pinnedSlots.UnionWith(lambda.Parameters);
            break;
          case IrFunctionRef reference when this._functionMap.GetValueOrDefault(reference.Function) is { } referenced:
            this.PinFunction(referenced);
            break;
          case IrBoundMethod bound:
            foreach (var method in this.Implementations(bound.Method))
              this.PinFunction(method);
            break;
        }

      foreach (var block in Blocks(function.Body))
        foreach (var statement in block.Statements)
          if (statement is IrForEachCollection loop)
            this._pinnedSlots.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>().Where(local => !ReferenceEquals(local, LoopElement(loop))));
          else if (statement is IrForEachSequence sequence)
            this._pinnedSlots.Add(sequence.Element);
    }

    private void PinFunction(IrFunction function) {
      this._pinnedSlots.Add(function);
      this._pinnedSlots.UnionWith(function.Parameters);
    }

    /// <summary>Joins the places a statement moves an array between, and notes the copies a run could tell and the arrays changed.</summary>
    private void Join(IrStmt statement, IrFunction? function, List<object> observed, List<object> changed) {
      switch (statement) {
        case IrDeclare { Initializer: { } value } declare:
          this.JoinCopy(declare, value, declare.Local, observed);
          break;
        case IrAssign assign:
          this.JoinCopy(assign, assign.Value, assign.Local, observed);
          break;
        case IrFieldStore store:
          this.JoinCopy(store, store.Value, store.Field, observed);
          break;
        case IrGlobalAssign assign:
          this.JoinCopy(assign, assign.Value, assign.Global, observed);
          break;
        case IrReturn { Value: { } value }:
          foreach (var source in Sources(value))
            if (this.JoinSlots(this.Slot(source), function) && !(source is IrLocalRef { Local: var local } && this._ownedLocals.Contains(local)) && IsHolder(source))
              observed.Add(function!);
          break;
        case IrStore store:
          this.Changed(store.Array, observed, changed);
          break;
        case IrForEachCollection loop when LoopElement(loop) is { } element && this.JoinSlots(element, this.ElementSlot(loop.Collection.Type)):
          // Each pass gives the local an array the collection lends, as `var x = l[i]` would.
          observed.Add(element);
          break;
      }

      foreach (var expression in IrTree.Expressions(statement))
        foreach (var node in DirectExprNodes(expression))
          this.JoinExpression(statement, node, observed, changed);
    }

    /// <summary>The fields of the structures, whose copies hold the same arrays.</summary>
    private readonly HashSet<IrField> _structFields = new(ReferenceEqualityComparer.Instance);

    /// <summary>Joins the places an expression passes an array to, and notes the arrays it changes.</summary>
    private void JoinExpression(IrStmt? statement, IrExpr node, List<object> observed, List<object> changed) {
      switch (node) {
        case IrCollection collection when Stored(collection).Count > 0 && this.ElementSlot(CollectionOf(collection)) is { } elements:
          var direct = statement is IrExprStmt { Expression: var whole } && ReferenceEquals(whole, collection) ? statement : null;
          foreach (var value in Stored(collection))
            this.JoinCopy(direct, value, elements, observed);
          break;
        case IrBind bind:
          this.JoinCopy(null, bind.Value, bind.Local, observed);
          break;
        case IrStructNew made:
          foreach (var (value, field) in made.Arguments.Zip(made.Type.StructType!.Fields))
            this.JoinCopy(null, value, field, this._movedIntoStructures.Contains(value) ? [] : observed);
          break;
        case IrCall call:
          this.JoinArguments(call.Arguments, this._functionMap.GetValueOrDefault(call.Function) is { } callee ? [callee] : [], 0, observed, changed);
          break;
        case IrNew created:
          this.JoinArguments(created.Arguments, this._functionMap.GetValueOrDefault(created.Constructor.Function) is { } constructor ? [constructor] : [], 1, observed, changed);
          break;
        case IrMethodCall call:
          var family = this.Family(call);
          foreach (var member in family.Skip(1))
            this.JoinSlots(family[0], member);
          this.JoinArguments(call.Arguments, family, call.Target is null ? 0 : 1, observed, changed);
          break;
        case IrInvoke invoke:
          this.JoinArguments(invoke.Arguments, [], 0, observed, changed);
          break;
        case IrStep { Target: IrArrayLoad load }:
          this.Changed(load.Array, observed, changed);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy:
          this.Changed(copy.Arguments[2], observed, changed);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } filled:
          this.Changed(filled.Arguments[0], observed, changed);
          break;
        case IrIntrinsic when FilledOnTheSpot(node) is { } view:
          this.Changed(view.Arguments[0], observed, changed);
          break;
        case IrArraySequence sequence when !IsHandedOn(statement, sequence):
          // The sequence is one more holder: a loop over it reads the elements as they are then (#3490).
          var places = Sources(sequence.Array).Where(IsHolder).Select(source => this.Slot(source)).OfType<object>().ToList();
          foreach (var other in places.Skip(1))
            this.JoinSlots(places[0], other);
          observed.AddRange(places);
          break;
        case IrIntrinsic when ViewedArray(node) is { } viewed && !this._droppedViews.Contains(node):
          this.JoinView(node, viewed, observed, changed);
          break;
      }
    }

    /// <summary>Whether an iterator hands on every element of a sequence where it makes it, before anything can change them.</summary>
    private static bool IsHandedOn(IrStmt? statement, IrArraySequence sequence) => statement is IrYieldFrom { Sequence: var given } && ReferenceEquals(given, sequence);

    /// <summary>Joins a copy of a value into a place; a copy of a variable or a field a run could tell is noted.</summary>
    private void JoinCopy(IrStmt? statement, IrExpr value, object target, List<object> observed) {
      var unobservable = statement is not null && this._unobservableCopies.Contains(statement);
      foreach (var source in Sources(value))
        if (this.JoinSlots(this.Slot(source), target) && !unobservable && IsHolder(source))
          observed.Add(target);
    }

    /// <summary>
    /// Joins the arguments of a call with the parameters of every function it may run; an array another
    /// place keeps, passed by value to a parameter the callee changes (<see cref="IsPassedByValue"/>), is
    /// noted. An array passed where it joins no parameter - to a
    /// function value, to a function not of the module, to a pinned parameter - may be changed there,
    /// as VBScript passes the variable itself, unless the callee only reads it.
    /// </summary>
    private void JoinArguments(IReadOnlyList<IrExpr> arguments, IReadOnlyList<IrFunction> callees, int offset, List<object> observed, List<object> changed) {
      for (var index = 0; index < arguments.Count; ++index) {
        if (!HoldsArray(arguments[index].Type))
          continue;
        var parameters = callees.Where(callee => index + offset < callee.Parameters.Count).Select(callee => (Callee: callee, Parameter: callee.Parameters[index + offset])).ToList();
        this._passedParameters.UnionWith(parameters.Select(pair => pair.Parameter));
        foreach (var source in Sources(arguments[index])) {
          var slot = this.Slot(source);
          if (parameters.Count == 0 && slot is not null)
            changed.Add(slot);
          foreach (var (callee, parameter) in parameters) {
            var onlyRead = OnlyRead(callee, parameter);
            if (!this.JoinSlots(slot, parameter)) {
              if (slot is not null && !onlyRead)
                changed.Add(slot);
            } else if (!onlyRead && IsHolder(source) && IsPassedByValue(arguments[index], parameter) || this.IsSeenTwice(source, arguments, parameter, onlyRead)) {
              observed.Add(parameter);
            }
          }
        }
      }
    }

    /// <summary>
    /// Notes the places whose array an element is stored into; the places one store may change are
    /// joined. A store into the array a collection lends, into the one a conditional or <c>??</c>
    /// chooses, or into what the optional of anything but a variable holds, is a store into a copy,
    /// which a run can tell.
    /// </summary>
    private void Changed(IrExpr array, List<object> observed, List<object> changed) {
      var slots = Sources(array).Select(source => this.Slot(source)).OfType<object>().ToList();
      foreach (var other in slots.Skip(1))
        this.JoinSlots(slots[0], other);
      changed.AddRange(slots);
      if (array is IrConditional or IrCoalesce or IrBlockValue or IrUnwrap { Value: not (IrLocalRef or IrGlobalRef) })
        observed.AddRange(slots);
      // A structure and its copies hold one array.
      observed.AddRange(Sources(array).Where(source => source is IrCollection || source is IrFieldLoad load && this._structFields.Contains(load.Field)).Select(source => this.Slot(source)).OfType<object>());
    }

    /// <summary>The place of the elements of a list or a map of arrays, or <see langword="null"/>: a set keeps its arrays as keys, which stay refused.</summary>
    private object? ElementSlot(IrType collection) {
      if (collection.Kind is not (IrTypeKind.List or IrTypeKind.Map) || collection.Element is not { IsArray: true })
        return null;
      if (!this._elementSlots.TryGetValue(collection, out var slot))
        this._elementSlots[collection] = slot = new object();
      return slot;
    }

    /// <summary>The type of the collection an operation stores into.</summary>
    private static IrType CollectionOf(IrCollection collection)
      => collection.Op == IrCollectionOp.ListOf ? collection.Type : collection.Arguments[0].Type;

    /// <summary>The local of a loop over a list or a map that each pass gives an array of the collection, or <see langword="null"/>.</summary>
    private static IrLocal? LoopElement(IrForEachCollection loop) => loop.Collection.Type.Kind switch {
      IrTypeKind.List when loop.Element is { Type.IsArray: true } element => element,
      IrTypeKind.Map when loop.Value is { Type.IsArray: true } value => value,
      _ => null
    };

    /// <summary>Whether a function only indexes and measures a parameter.</summary>
    private static bool OnlyRead(IrFunction function, IrLocal parameter) {
      var (all, reads) = Uses(function.Body).GetValueOrDefault(parameter);
      return all == reads;
    }

    /// <summary>Joins the classes of two places, unless one is absent or pinned; whether they are joined.</summary>
    private bool JoinSlots(object? first, object? second) {
      if (first is null || second is null || this._pinnedSlots.Contains(first) || this._pinnedSlots.Contains(second))
        return false;
      var (left, right) = (this.Find(first), this.Find(second));
      if (!ReferenceEquals(left, right))
        this._slotParents[left] = right;
      return true;
    }

    /// <summary>Whether two places are of one class: both present and neither pinned.</summary>
    private bool JoinsSlots(object? first, object? second)
      => first is not null && second is not null && !this._pinnedSlots.Contains(first) && !this._pinnedSlots.Contains(second);

    private object Find(object slot) {
      while (this._slotParents.TryGetValue(slot, out var parent))
        slot = parent;
      return slot;
    }

    /// <summary>Whether an element of an array of the class of a place is stored.</summary>
    private bool IsChanged(object slot) => this._changedSlots.Contains(this.Find(slot));

    /// <summary>Whether a place holds its array in a <c>ply_Arr</c>.</summary>
    private bool IsShared(object? slot) => slot is not null && !this._pinnedSlots.Contains(slot) && this._sharedSlots.Contains(this.Find(slot));

    /// <summary>Whether an expression is a place, or the call of a function, that holds a shared array.</summary>
    private bool IsSharedArray(IrExpr expression) => this.IsShared(this.Slot(expression));

    /// <summary>Whether one of the arrays an expression may give is shared.</summary>
    private bool MayBeShared(IrExpr expression) => Sources(expression).Any(this.IsSharedArray);

    /// <summary>The values an expression may give: each branch of a conditional and each side of <c>??</c>, an optional as the array it holds.</summary>
    private static IEnumerable<IrExpr> Sources(IrExpr value)
      => ArrayOf(value) is var held && Alternatives(held) is { } alternatives ? alternatives.SelectMany(Sources) : [held];

    /// <summary>
    /// Whether VBScript passes an argument as a copy: anything but a variable is a temporary, and the
    /// parameter of an optional array is <c>ByVal</c>.
    /// </summary>
    private static bool IsPassedByValue(IrExpr argument, IrLocal parameter)
      => argument is not (IrLocalRef or IrGlobalRef) || IsOptionalArray(parameter.Type);

    /// <summary>Whether an expression names a variable or a field, whose array another holder may keep.</summary>
    private static bool IsHolder(IrExpr value) => value is IrLocalRef or IrGlobalRef or IrFieldLoad || (value is IrCollection collection && LendsArray(collection));

    /// <summary>The place an expression of an array, or of an optional of one, reads, or the function whose result it is; otherwise <see langword="null"/>.</summary>
    private object? Slot(IrExpr expression) => !HoldsArray(expression.Type) ? null : ArrayOf(expression) switch {
      IrLocalRef reference => reference.Local,
      IrBind bind => bind.Local,
      IrGlobalRef global => global.Global,
      IrFieldLoad field => field.Field,
      IrCall call => this._functionMap.GetValueOrDefault(call.Function),
      IrMethodCall call => this.Family(call).FirstOrDefault(),
      IrCollection collection when LendsArray(collection) => this.ElementSlot(collection.Arguments[0].Type),
      _ => null
    };

    /// <summary>The functions a method call may run, the one named first.</summary>
    private List<IrFunction> Family(IrMethodCall call) {
      if (call.Target is null || call.Kind == IrMethodCallKind.Base)
        return this._functionMap.GetValueOrDefault(call.Method.Function) is { } named ? [named] : [];
      return this.Implementations(call.Method);
    }

    /// <summary>The functions of the methods that override, or implement, a method, its own first.</summary>
    private List<IrFunction> Implementations(IrMethod method) {
      var functions = new List<IrFunction>();
      if (this._functionMap.GetValueOrDefault(method.Function) is { } own)
        functions.Add(own);
      foreach (var candidate in this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods))
        if ((candidate.Root == method.Root || candidate.Implements.Contains(method))
            && this._functionMap.GetValueOrDefault(candidate.Function) is { } function
            && !functions.Contains(function, ReferenceEqualityComparer.Instance))
          functions.Add(function);
      return functions;
    }

    /// <summary>
    /// The text of a <c>ply_Arr</c> that holds an array: the shared array itself, or a new holder of
    /// an array that has no other holder. The holder of none is one of no array, <c>Null</c> (#3434).
    /// </summary>
    private string EmitHolder(IrExpr value, StringBuilder pre, int indent) {
      if (value is IrConditional conditional) {
        var pad = Indent(indent);
        var condition = this.EmitExpr(conditional.Condition, pre, indent);
        var held = this.NewTemp("ply_h");
        pre.Append(pad).Append("If ").Append(condition).Append(" Then\n");
        var whenTrue = this.EmitHolder(conditional.WhenTrue, pre, indent + 1);
        pre.Append(Indent(indent + 1)).Append("Set ").Append(held).Append(" = ").Append(whenTrue).Append('\n');
        pre.Append(pad).Append("Else\n");
        var whenFalse = this.EmitHolder(conditional.WhenFalse, pre, indent + 1);
        pre.Append(Indent(indent + 1)).Append("Set ").Append(held).Append(" = ").Append(whenFalse).Append('\n');
        pre.Append(pad).Append("End If\n");
        return held;
      }

      if (value is IrCoalesce coalesce) {
        var pad = Indent(indent);
        var held = this.NewTemp("ply_h");
        pre.Append(SetHolder(held, this.EmitHolder(coalesce.Value, pre, indent), pad));
        this.LeaveOnRaise(pre, pad);
        pre.Append(pad).Append("If ").Append(held).Append(".IsNone Then\n");
        pre.Append(SetHolder(held, this.EmitHolder(coalesce.Fallback, pre, indent + 1), Indent(indent + 1)));
        pre.Append(pad).Append("End If\n");
        return held;
      }

      if (value is IrBlockValue block) {
        this.EmitBlock(block.Body, pre, indent);
        return this.EmitHolder(block.Value, pre, indent);
      }

      if (value is IrSome some)
        return this.EmitHolder(some.Value, pre, indent);
      if (value is IrUnwrap unwrap)
        return this.EmitHolder(unwrap.Value, pre, indent) + (unwrap.IsTested ? "" : ".Held()");
      if (this.IsSharedArray(value))
        return this.EmitExprCore(value, pre, indent);
      return $"{this.Use(VBScriptHelpers.SharedArray)}({this.EmitExpr(value, pre, indent)})";
    }

    /// <summary>The array of a shared place as a VBScript array, a copy for reading: a call's holder goes through a temporary.</summary>
    private string EmitSharedRead(IrExpr value, StringBuilder pre, int indent) {
      var holder = this.EmitHolder(value, pre, indent);
      if (!IsPlace(value)) {
        var held = this.NewTemp("ply_h");
        pre.Append(SetHolder(held, holder, Indent(indent)));
        this.LeaveOnRaise(pre, Indent(indent));
        holder = held;
      }

      return holder + ".a";
    }

    /// <summary>The holder of an array an element is stored into: <see cref="EmitHolder"/>, refused where a pinned array would get a copy.</summary>
    private string EmitChangedHolder(IrExpr array, StringBuilder pre, int indent) {
      foreach (var source in Sources(array).Where(source => !this.IsSharedArray(source) && this.Slot(source) is { } slot && this._pinnedSlots.Contains(slot)))
        this.ReportConstruct($"the array {SourceName(source)} changed where a shared array may be, which VBScript would copy where the IR shares it");
      var holder = this.EmitHolder(array, pre, indent);
      if (array is IrConditional or IrCoalesce || IsPlace(array))
        return holder;
      var held = this.NewTemp("ply_h");
      pre.Append(SetHolder(held, holder, Indent(indent)));
      this.LeaveOnRaise(pre, Indent(indent));
      return held;
    }

    /// <summary>Whether the holder of a shared array is read from a variable or a field, and not given by a call or an assignment.</summary>
    private static bool IsPlace(IrExpr value) => value switch {
      IrSome some => IsPlace(some.Value),
      IrUnwrap unwrap => unwrap.IsTested && IsPlace(unwrap.Value),
      _ => value is IrLocalRef or IrGlobalRef or IrFieldLoad
    };

    /// <summary>A store of a holder, with <c>Set</c>.</summary>
    private static string SetHolder(string target, string holder, string pad) => $"{pad}Set {target} = {holder}\n";

    /// <summary>The holder a shared place starts with, before anything is assigned to it: of no array, as VBScript's own arrays start.</summary>
    private string EmptyHolder() => $"{this.Use(VBScriptHelpers.SharedArray)}(Null)";

    /// <summary>A value a collection operation stores: a shared array as its holder.</summary>
    private string EmitStored(IrCollection collection, IrExpr value, StringBuilder pre, int indent)
      => value.Type.IsArray && this.IsShared(this.ElementSlot(CollectionOf(collection)))
        ? this.EmitHolder(value, pre, indent)
        : this.CopyIfStruct(value.Type, this.EmitExpr(value, pre, indent), pre, indent);

    /// <summary>The store of the value a function returns into the place that returns it.</summary>
    private string ReturnStore(IrType type, string target, string value, string pad)
      => this.IsShared(this._resultSlot) ? SetHolder(target, value, pad) : this.Store(type, target, value, pad);

    /// <summary>How a refusal names the array an expression gives.</summary>
    private static string SourceName(IrExpr source) => source switch {
      IrLocalRef local => local.Local.Name,
      IrBind bind => bind.Local.Name,
      IrGlobalRef global => global.Global.Name,
      IrFieldLoad field => $"the field {field.Field.Name}",
      IrCall call => $"the result of {call.Function}",
      IrMethodCall call => $"the result of {call.Method.Name}",
      IrCollection => "of a collection",
      _ => "of the expression"
    };

    /// <summary>
    /// Refuses a shared array copied into a place that holds an array of its own (#1785): a pinned
    /// place, a collection or a parameter of a function value. VBScript would copy the array, and a
    /// change through one holder would not reach the other.
    /// </summary>
    private void RefuseSharedCopy(IrExpr value, string target, object? targetSlot) {
      if (!HoldsArray(value.Type) || this.IsShared(targetSlot))
        return;
      foreach (var source in Sources(value).Where(this.IsSharedArray))
        this.ReportConstruct($"the shared array {SourceName(source)} assigned to {target}, which VBScript would copy where the IR shares it");
    }

  }

}
