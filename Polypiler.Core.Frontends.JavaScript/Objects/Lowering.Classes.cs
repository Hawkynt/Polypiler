using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The objects of the classes of the file: <c>this</c>, <c>new</c>, <c>null</c>, fields, accessors and
/// methods of an object, static fields and methods of a class, and <c>===</c> between references.
/// Whatever makes an object more than its class says - a property added outside the constructor, a
/// method taken from its object, <c>call</c>, <c>apply</c> and <c>bind</c> - is refused by name.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The receiver of the member being lowered, <c>this</c>; <see langword="null"/> in a function of the module and a static method.</summary>
  private IrLocal? _receiver;

  /// <summary>The receiver of a member function, and the statements its constructor starts with: the values of the field declarations of its class.</summary>
  private (IrLocal? Receiver, List<IrStmt> Prologue) Member(FunctionModel model) {
    if (model.Candidate is not { Class: { } owner, IsStatic: false } candidate)
      return (null, []);

    var receiver = new IrLocal("this", IrType.Object(owner.Ir));
    this._receiver = receiver;
    var prologue = candidate.Member != MemberKind.Constructor ? [] : owner.Fields.Where(field => field.Start is not null)
      .Select(field => (IrStmt)new IrFieldStore(new IrLocalRef(receiver), field.Ir!, this.Value(field.Start!, field.Ir!.Type))).ToList();
    // A field a store adds outside the constructor (#2378) is no key of the object until the store (#3834).
    if (candidate.Member == MemberKind.Constructor)
      prologue.AddRange(owner.Fields.Where(field => field.Undefined is not null && field.Deleted is not null)
        .Select(field => (IrStmt)new IrFieldStore(new IrLocalRef(receiver), field.Deleted!, Flag(true))));

    return (receiver, prologue);
  }

  /// <summary>The source of every call of a method, by identity, which a diagnostic about the call points at.</summary>
  public Dictionary<IrMethodCall, Node> Sites { get; } = new(ReferenceEqualityComparer.Instance);

  /// <summary>A call of a method, its source noted.</summary>
  private IrMethodCall Site(IrMethodCall call, Node node) {
    this.Sites[call] = node;
    return call;
  }

  /// <summary>How a call on an object reaches a method: by the class of the object where a class derived from the method's own overrides it.</summary>
  private static IrMethodCallKind Dispatch(IrMethod method) => method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct;

  /// <summary>An expression about objects, or <see langword="null"/> for any other.</summary>
  private IrExpr? Instance(Node node) {
    if (Inheritance.Of(node, this._model.Candidate.Class, types.Names.ClassNamed) is { } inherited)
      return this.Inherited(inherited, node);

    if (this.ErrorExpression(node) is { } error)
      return error;

    switch (node) {
      case BinaryExpression { Operator: Operator.InstanceOf } test when types.Names.ClassNamed(test.Right) is { } tested:
        var value = this.Expression(test.Left);
        if (!value.Type.IsObject)
          throw this.Unsupported(test, $"instanceof of {types.Text(test.Left)}, which is no object of a class");

        // An object of a class made for literals is none of the classes it derives from (#1388).
        var records = types.Shapes.Classes.RecordsBelow(tested).ToList();
        if (records.Count > 0 && value is not IrLocalRef)
          throw this.Unsupported(test, $"instanceof of {types.Text(test.Left)}, which may be an object literal and is no variable");

        return records.Aggregate((IrExpr)new IrTypeTest(value, IrType.Object(tested.Ir)),
          (both, record) => new IrBinary(IrBinaryOp.LogicalAnd, both, new IrUnary(IrUnaryOp.LogicalNot, new IrTypeTest(value, IrType.Object(record.Ir)))));
      case MemberExpression { Object: Super } read:
        var ancestor = this._model.Candidate.Class?.Base ?? throw this.Unsupported(read, "super outside a derived class");
        return Binder.KeyOf(read) is { } name && ancestor.Member(MemberKind.Getter, name) is { } getter
          ? new IrMethodCall(types.ModelOf(getter).ReturnType, ClassModel.MethodOf(getter), new IrLocalRef(this._receiver!), []) { Kind = ClassModel.MethodOf(getter).IsVirtual ? IrMethodCallKind.Base : IrMethodCallKind.Direct }
          : throw this.Unsupported(read, $"{types.Text(read)}, which reads no getter of the base class");
      case ThisExpression:
        // Outside a method or a constructor this is no object of a class.
        return this._receiver is { } receiver ? new IrLocalRef(receiver) : throw this.Unsupported(node, "this");
      case NullLiteral:
        // null takes the type of the place it goes to (see To) or of what it is compared with.
        return new IrNull(IrType.Void);
      case NewExpression creation when types.Names.ClassNamed(creation.Callee) is { Forwards: true } forwarding && types.Shapes.Classes.ExtensionsOf(creation) is null:
        var (forwarded, given) = this.Forwarded(forwarding, creation, creation.Arguments);
        return new IrNew(IrType.Object(forwarding.Ir), forwarded, given);
      case NewExpression creation when types.Names.ClassNamed(creation.Callee) is { } created:
        return types.Shapes.Classes.ExtensionsOf(creation) is { } extension
          ? this.Extended(extension)
          : this.InFront(this.Unplaced(creation.Arguments, created.Initial),
            this.Kinded(new IrNew(IrType.Object(created.Ir), created.Creator!, this.Arguments(creation, creation.Arguments, created.Initial)), created, creation.Arguments));
      case MemberExpression { Object: ThisExpression self } when this._receiver is null:
        throw this.Unsupported(self, "this");
      case CallExpression { Callee: CallExpression called }:
        // What a call yields is never a function of the subset; a call of call, apply or bind is refused by name.
        this.Instance(called);
        return null;
      case CallExpression { Callee: MemberExpression { Object: MemberExpression inner } bound } when Binder.KeyOf(bound) is "call" or "apply" or "bind" && types.Of(inner.Object).Class is not null:
        throw this.Unsupported(bound, "call, apply or bind of a method");
      case MemberExpression member when this._model.Bindings.GetValueOrDefault(member) is Variable field:
        return Read(field);
      case MemberExpression { Computed: false, Object: MemberExpression inner } member when Binder.KeyOf(member) is "call" or "apply" or "bind" && types.Of(inner.Object).Class is not null:
        throw this.Unsupported(member, "call, apply or bind of a method");
      case MemberExpression member when types.Names.StaticGetter(member) is { Class: { } holder } read:
        // Class.key of a static getter calls it as a static method (#2494).
        return new IrMethodCall(types.ModelOf(read).ReturnType, holder.Methods[read], null, []);
      case MemberExpression member when types.Of(member.Object).Class is { } owner:
        return this.Property(member, owner);
      case CallExpression { Callee: MemberExpression callee } call when types.Names.Callee(callee) is { Class: { } owner, IsStatic: true } named:
        // The specialisation of the kind the call passes (#2744).
        var method = types.Specialised(named, call);
        return this.InFront(this.Unplaced(call.Arguments, method), new IrMethodCall(types.ModelOf(method).ReturnType, owner.Methods[method], null, this.Arguments(call, call.Arguments, method)));
      case CallExpression { Callee: MemberExpression { Computed: false } callee } call when types.Of(callee.Object).Class is { } owner:
        // A field holds a function value, which the call calls; it hides a method of the same key (#1408).
        if (Binder.KeyOf(callee) is { } held && owner.Field(held) is not null)
          return this.Invocation(call);

        if (Binder.KeyOf(callee) is not { } key || types.MethodOf(owner, key, call) is not { } invoked)
          throw this.Unsupported(callee, $"the method {types.Text(callee.Property)} of {owner.Name}, which it does not have");

        // A method a class below declares is called of the object as one of that class (#2619); of one of that class or none where
        // the module may hold an object without it, whose call throws the TypeError node throws rather than trap on a cast (#4165).
        var below = owner.Member(MemberKind.Method, key) is null ? types.DeclaringMethod(owner, key) : null;
        this.Hidden(call, callee, below ?? owner, invoked);
        var target = below is null ? this.Expression(callee.Object)
          : this.Always(owner, [below]) || this.Stored(callee.Object, [below]) ? new IrCast(IrType.Object(below.Ir), this.Expression(callee.Object))
          : new IrAsCast(IrType.Object(below.Ir), this.Expression(callee.Object));
        var reached = ClassModel.MethodOf(invoked);
        var passed = this.Arguments(call, call.Arguments, invoked);
        // JavaScript evaluates the arguments before it finds nothing to call, so where one does more than read,
        // they are evaluated ahead of the call.
        var before = new List<IrStmt>();
        if (target is IrAsCast && passed.SelectMany(IrTree.Nodes).Any(node => node is not (IrFieldLoad or IrGlobalRef or IrNewArray) && !IrPurity.IsSideEffectFreeNode(node))) {
          target = this.Once(target, before);
          passed = [.. passed.Select(argument => argument is IrConst ? argument : this.Kept(argument, before))];
        }

        // The object is read before the arguments no parameter takes (#4508).
        target = this.Before(target, this.Unplaced(call.Arguments, invoked));
        var invocation = this.Site(new IrMethodCall(types.ModelOf(invoked).ReturnType, reached, target, passed) { Kind = Dispatch(reached) }, call);
        return before.Count == 0 ? invocation : new IrBlockValue(new IrBlock(before), invocation);
      case MemberExpression { Object: MemberExpression { Property: Identifier { Name: "prototype" } } } member:
        throw this.Unsupported(member, "prototype mutation");
      case Identifier identifier when !this._model.Bindings.ContainsKey(identifier) && types.Names.ClassNamed(identifier) is not null:
        throw this.Unsupported(identifier, $"the class {identifier.Name} used as a value");
      default:
        return null;
    }
  }

  /// <summary>
  /// Refuses a call of a method through a class whose objects may be of a class below it that hides the method
  /// with another number of parameters (#2371): JavaScript calls the hiding method with the arguments the call
  /// passes, the translation the method the call names. A call through <c>this</c> in a method that every such
  /// class replaces, and that none of them calls through <c>super</c>, never runs on their objects; it stays. A read of a getter
  /// that a class below hides with one of another type (#4158) is refused the same way. An object made of a class that is not the hider
  /// nor below it is none of its objects.
  /// </summary>
  private void Hidden(Node site, MemberExpression callee, ClassModel owner, Candidate invoked) {
    foreach (var hider in this.Hiders) {
      var below = hider.Class!;
      if (below == owner || !below.Lineage.Contains(owner) || hider.Key != invoked.Key || hider.Member != invoked.Member)
        continue;

      if (callee.Object is ThisExpression && this._model.Candidate is { Class: { } running, IsStatic: false, Member: not MemberKind.Constructor } method
          && running == owner && Replaced(below, running, method))
        continue;

      // An object the file made of a class that is not the hider nor below it, new C() or a const of it, is no object of the hider.
      var made = callee.Object as NewExpression ?? (this._model.Bindings.GetValueOrDefault(callee.Object) as Variable)?.Creation;
      if (made is { Callee: var named } && types.Names.ClassNamed(named) is { } creates && !creates.Lineage.Contains(below))
        continue;

      throw this.Unsupported(site, invoked.Member == MemberKind.Getter
        ? $"a read of {invoked.Key} through {owner.Name}, whose objects may be {below.Name}, whose getter gives another type"
        : $"a call of {invoked.Key} through {owner.Name}, whose objects may be {below.Name}, which takes {hider.Function.Params.Count} parameters for its {invoked.Function.Params.Count}");
    }
  }

  /// <summary>
  /// Whether the objects of a class never run a method of a base class: a class between them, or the class itself,
  /// declares the method again, and none of them calls it through <c>super</c>.
  /// </summary>
  private static bool Replaced(ClassModel below, ClassModel declaring, Candidate method) {
    var between = below.Lineage.TakeWhile(type => type != declaring).ToList();
    return between.Any(type => type.OwnMember(method.Member, method.Key) is not null)
      && !between.SelectMany(type => type.Members).Any(member => CallsSuper((Node)member.Function, method.Key));
  }

  /// <summary>Whether a function reads <c>super.key</c> anywhere in its body.</summary>
  private static bool CallsSuper(Node node, string key)
    => node is MemberExpression { Object: Super } reference && Binder.KeyOf(reference) == key || node.ChildNodes.Any(child => CallsSuper(child, key));

  /// <summary>
  /// A <c>new C(…)</c> that the keys of an object are copied into (#1388): an object of the class made
  /// for the keys of the class that object is of, chosen by its class, or a <c>C</c> where it copies
  /// none. The object is a variable that nothing assigns again, so it is the one whose keys are copied.
  /// </summary>
  private IrExpr Extended(RecordClasses.Extension extension) {
    var created = extension.Created;
    if (extension.Source is not Identifier || this._model.Bindings.GetValueOrDefault(extension.Source) is not Variable source
        || !(source.IsConstant || source.IsParameter && !this._model.Flows.Exists(flow => flow.Target == source && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step))
        || types.Of(extension.Source) is not { Kind: JsKind.Object, Class: { } holder })
      throw this.Unsupported(extension.Creation, $"keys copied into new {created.Name} from {types.Text(extension.Source)}, which is no variable that keeps its object");

    var target = this.Expression(extension.Source);
    IrExpr Made(ClassModel type) {
      var made = this.Kinded(new IrNew(IrType.Object(type.Ir), type.Creator!, this.Arguments(extension.Creation, extension.Creation.Arguments, type.Initial)), type, extension.Creation.Arguments);
      return type == created ? made : new IrCast(IrType.Object(created.Ir), made);
    }

    return types.Shapes.Classes.Below(holder).Reverse().Aggregate(Made(created), (rest, from) => extension.Made.TryGetValue(from, out var type)
      ? new IrConditional(new IrTypeTest(target, IrType.Object(from.Ir)), Made(type), rest)
      : rest);
  }

  /// <summary>The arguments of a call of a member, each in the type of its parameter.</summary>
  private List<IrExpr> Arguments(Node call, IReadOnlyList<Node> arguments, Candidate? callee) {
    if (arguments.Any(argument => argument is SpreadElement))
      throw this.Unsupported(call, "a spread argument");

    var parameters = callee is null ? [] : types.ModelOf(callee).Parameters;
    if (callee is not null && types.ModelOf(callee).Problem is not null)
      throw this.Unsupported(call, $"a call of {callee.Name}, which cannot be imported");

    // A parameter left out takes its default or is undefined (#1365, #2495); an argument past the parameters is evaluated behind the
    // last one, and by the caller where no parameter takes any (#4508).
    if (callee is null ? arguments.Count > 0 : Extra(arguments, parameters.Count))
      throw this.Unsupported(call, $"a call with {arguments.Count} arguments for {parameters.Count} parameters");

    List<IrExpr> passed = [.. arguments.Take(parameters.Count).Select((argument, index) => this.Argument(call, argument, parameters[index])),
      .. callee is null ? [] : this.Missing(call, types.ModelOf(callee), System.Math.Min(arguments.Count, parameters.Count))];
    if (passed.Count > 0)
      passed[^1] = this.Before(passed[^1], this.Surplus(arguments, parameters.Count));

    return passed;
  }

  /// <summary>The statements of the arguments of a call of a member without parameters, which <see cref="Arguments"/> has no place for (#4508).</summary>
  private List<IrStmt> Unplaced(IReadOnlyList<Node> arguments, Candidate? callee)
    => callee is null || types.ModelOf(callee).Parameters.Count > 0 || Extra(arguments, 0) ? [] : this.Surplus(arguments, 0);

  /// <summary>An expression behind the statements that run in front of it.</summary>
  private IrExpr InFront(List<IrStmt> steps, IrExpr value) => steps.Count == 0 ? value : new IrBlockValue(new IrBlock(steps), value);

  /// <summary>
  /// The truth of <c>obj.method</c> of an object of a class (#2823): a method is a function, which counts as true, and a key no
  /// class from the object's down has counts as false; an absent object throws JavaScript's TypeError, as reading any property of
  /// it does. <see langword="null"/> where the node is no such read or only the class of the object could tell.
  /// </summary>
  private IrExpr? MethodTruth(Node node) {
    if (node is not MemberExpression { Computed: false, Object: Identifier or ThisExpression } member || Binder.KeyOf(member) is not { } key
        || types.Of(member.Object) is not { Kind: JsKind.Object, Class: { } owner } held || types.HasMethod(owner, key) is not { } has)
      return null;

    var truth = new IrConst(IrType.Bool, has ? 1 : 0);
    if (!held.IsAbsent)
      return truth;

    var thrown = new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1),
      [new IrStrConst($"Cannot read properties of null (reading '{key}')")]);
    return new IrConditional(new IrIsNull(this.Expression(member.Object)), new IrThrowExpression(IrType.Bool, thrown), truth);
  }

  /// <summary>A property read of an object: a field, or the call of a getter.</summary>
  private IrExpr Property(MemberExpression member, ClassModel owner, IrExpr? held = null) {
    // The key a copy by key binds the property to, read as a plain field (#2955); any other string key, by a dispatch.
    if (Binder.KeyOf(member) is null && types.BoundKey(member) is null && this.KeyedField(member, owner, held) is { } keyed)
      return keyed;

    var key = Binder.KeyOf(member) ?? types.BoundKey(member) ?? throw this.Unsupported(member, "a computed member name");
    // A field derived classes declare accessors over is read through the getter of the object's class (#1402).
    if (owner.Field(key) is { Getter: { } virtualGetter } read)
      return this.Site(new IrMethodCall(read.Ir!.Type, virtualGetter, (held ?? this.Expression(member.Object)), []) { Kind = IrMethodCallKind.Virtual }, member);

    if (owner.Field(key) is { } field) {
      var load = Read(new IrFieldLoad((held ?? this.Expression(member.Object)), field.Ir!));
      // A field of this a test proved present is that value behind the test (#2995).
      return held is null && member.Object is ThisExpression && load.Type.IsOptional && types.IsPresentRead(member) ? new IrUnwrap(load) { IsTested = true } : load;
    }

    // The name of an error no store of its class names: of a class below that has one, or the native class's own (#3703, #4717).
    if (key == "name" && held is null && owner.Lineage.Any(ancestor => ancestor.IsLibrary) && (member.Object is Identifier or ThisExpression || this.NamedBelow(owner).Count > 0)) {
      var (first, again) = this.Bound(this.Expression(member.Object));
      return this.ErrorName(first, again, owner, member);
    }

    if (owner.Member(MemberKind.Getter, key) is { } getter) {
      this.Hidden(member, member, owner, getter);
      return this.Site(new IrMethodCall(types.ModelOf(getter).ReturnType, ClassModel.MethodOf(getter), (held ?? this.Expression(member.Object)), []) { Kind = Dispatch(ClassModel.MethodOf(getter)) }, member);
    }

    // A property a class below declares is read of the object as one of that class (#2437), where the file makes no object of another.
    if (held is null && owner.Member(MemberKind.Method, key) is null && owner.Member(MemberKind.Setter, key) is null && types.Declaring(owner, key) is { } below) {
      if (!types.MadeAbove(owner, below))
        return this.Property(member, below, this.Downcast(member, owner, key, [below], below, this.Expression(member.Object)));

      // Where the file makes objects of a class above, one of them reads the property as undefined, as JavaScript does, and the read
      // tests the class rather than trap (#2931). Null, or a variable nothing was assigned to, is no such object: it goes on to the
      // read, which throws as JavaScript's does.
      var reached = types.Of(member);
      var type = reached.Ir is { IsOptional: true } or { IsNullable: true } ? reached.Ir
        : throw this.Unsupported(member, $"the property {key} only a class below {owner.Name} has, of an object that may be one of {owner.Name}");
      var into = new List<IrStmt>();
      var target = this.Once(this.Expression(member.Object), into);
      var present = this.To(new Typed(this.Property(member, below, new IrCast(IrType.Object(below.Ir), target)), reached.Present), type, member);
      IrExpr absent = type.IsOptional ? None(type, true) : new IrNull(type);
      IrExpr has = new IrTypeTest(target, IrType.Object(below.Ir));
      if (types.Of(member.Object).IsAbsent || this._model.Bindings.GetValueOrDefault(member.Object) is Variable { IsUninitialized: true })
        has = new IrBinary(IrBinaryOp.LogicalOr, new IrIsNull(target), has);

      var chosen = new IrConditional(has, present, absent);
      return into.Count == 0 ? chosen : new IrBlockValue(new IrBlock(into), chosen);
    }

    // One that unrelated classes below declare alike is read as the one the object is, tested in turn (#3556). Where the file makes
    // no object of none of them, the last is cast, which null passes on to the read; where it does, such an object reads undefined,
    // as one of a class above does (#2931).
    if (held is null && owner.Member(MemberKind.Method, key) is null && owner.Member(MemberKind.Setter, key) is null && types.Declarings(owner, key) is { Count: > 1 } siblings) {
      var (first, again) = this.Bound(this.Expression(member.Object));
      var outside = types.MadeOutside(owner, siblings);
      var reads = siblings.Select((type, index) => (Class: IrType.Object(type.Ir), Read: this.Property(member, type,
        index < siblings.Count - 1 || outside ? new IrCast(IrType.Object(type.Ir), again) : this.Downcast(member, owner, key, siblings, type, again)))).ToList();
      if (reads.Select(read => read.Read.Type).Distinct().Count() > 1)
        throw this.Unsupported(member, $"the property {key} of {owner.Name}, which the classes below declare as {string.Join(" and ", reads.Select(read => JsType.Spell(read.Read.Type)).Distinct())}");

      IrExpr chain = reads[^1].Read;
      var last = reads.Count - 1;
      if (outside) {
        var reached = types.Of(member);
        var type = reached.Ir is { IsOptional: true } or { IsNullable: true } ? reached.Ir
          : throw this.Unsupported(member, $"the property {key} only classes below {owner.Name} have, of an object that may be none of them");
        reads = [.. reads.Select(read => (read.Class, Read: this.To(new Typed(read.Read, reached.Present), type, member)))];
        chain = type.IsOptional ? None(type, true) : new IrNull(type);
        last = reads.Count;
      }

      for (var index = last - 1; index >= 0; --index)
        chain = new IrConditional(new IrTypeTest(index == 0 ? first : again, reads[index].Class), reads[index].Read, chain);
      return chain;
    }

    throw this.Unsupported(member, owner.Member(MemberKind.Method, key) is not null
      ? "a method taken from its object"
      : owner.Member(MemberKind.Setter, key) is not null ? $"a read of the property {key}, which has no getter" : $"the property {key} of {owner.Name}, which it does not have");
  }

  /// <summary>
  /// The object of a read of a property only classes below its class declare, as one of <paramref name="to"/>, the only one of them
  /// left to be (#4165): a cast where every object the module may hold there is of one of them, or every store of the field read
  /// stores one. An object outside code makes of an exported class, or the module of a class it computes, may be none of them, and
  /// node reads undefined of it, which a cast traps on: a read node goes on to fail on at once throws its TypeError at the read, of
  /// the object as one of the class or none, and any other is refused.
  /// </summary>
  private IrExpr Downcast(MemberExpression member, ClassModel owner, string key, IReadOnlyCollection<ClassModel> below, ClassModel to, IrExpr target)
    => this.Always(owner, below) || this.Stored(member.Object, below) ? new IrCast(IrType.Object(to.Ir), target)
      : this.Dereferenced(member) ? new IrAsCast(IrType.Object(to.Ir), target)
      : throw this.Unsupported(member, $"the property {key} of {owner.Name}, which only some objects of it have");

  /// <summary>
  /// Whether every object of a class or of a class below it that the module may hold is of one of <paramref name="below"/> (#4165):
  /// then a cast to it cannot trap.
  /// </summary>
  private bool Always(ClassModel owner, IReadOnlyCollection<ClassModel> below)
    => types.Classes.Values.Where(type => type.Lineage.Contains(owner) && this.MayHold(type)).All(type => below.Any(type.Lineage.Contains));

  /// <summary>
  /// An assignment to a property: a static field of a class, a field of an object, or the setter of
  /// one; says whether it was one. The object is evaluated once for a compound assignment.
  /// </summary>
  private bool ObjectAssignment(AssignmentExpression assignment, Operator? compound, List<IrStmt> into) {
    if (assignment.Left is not MemberExpression member)
      return false;

    if (this._model.Bindings.GetValueOrDefault(member) is Variable global) {
      var place = Read(global);
      var stored = compound is { } op
        ? this.To(this.Binary(op, member, assignment.Right, Coercion.None, assignment), place.Type, assignment)
        : this.Value(assignment.Right, place.Type);
      into.Add(Write(global, stored));
      return true;
    }

    if (types.Of(member.Object).Class is not { } owner)
      return false;

    var key = Binder.KeyOf(member) ?? throw this.Unsupported(member, "a computed member name");
    if (owner.Frozen is not null)
      throw this.Unsupported(assignment, $"a write into a member of the frozen object {owner.Name}");

    if (owner.IsTypedef)
      throw this.Unsupported(assignment, $"a write into the field {key} of the @typedef {owner.Name}");

    var field = owner.Field(key);
    var setter = owner.Member(MemberKind.Setter, key);
    // A field derived classes declare accessors over is stored through the setter of the object's class (#1402).
    var property = field?.Setter;
    if (field is null && setter is null)
      throw this.Unsupported(assignment, owner.HasInstanceMember(key) ? $"an assignment to the method or getter {key}" : "a property added outside the constructor");

    var target = this.Expression(member.Object);
    // A field that carries the kind of its value is stored with the kind as well, into the same object (#2792).
    var kinded = field?.Kind is not null && compound is null && property is null && !types.Kinds.IsGiven(assignment);
    if (kinded || field?.Deleted is not null && property is null)
      target = this.Once(target, into);

    // A setter lowered after the function that calls it has no parameter in the IR yet: its type is the one it will have (#1377).
    var type = field?.Ir!.Type ?? (types.ModelOf(setter!).Parameters[0] is var parameter && parameter.Parameter is { } lowered ? lowered.Type : this.Storable(parameter.Entry, assignment));
    IrExpr value;
    // The kind of a choice tests again what the value tests, before the value and the store may change that (#2850).
    var tag = kinded ? this.Kind(assignment.Right, field!) : null;
    if (tag is not (null or IrConst or IrFieldLoad))
      tag = this.Kept(tag, into);

    if (compound is { } combining) {
      target = this.Once(target, into);
      this._substitutes[member] = field is not null && property is null ? Read(new IrFieldLoad(target, field.Ir!)) : this.Property(member, owner);
      value = this.To(this.Binary(combining, member, assignment.Right, Coercion.None, assignment), type, assignment);
      this._substitutes.Remove(member);
    } else {
      value = this.Value(assignment.Right, type);
    }

    into.Add(property is not null ? new IrExprStmt(this.Site(new IrMethodCall(IrType.Void, property, target, [value]) { Kind = IrMethodCallKind.Virtual }, assignment))
      : field is not null ? new IrFieldStore(target, field.Ir!, value)
      : new IrExprStmt(this.Site(new IrMethodCall(IrType.Void, ClassModel.MethodOf(setter!), target, [value]) { Kind = Dispatch(ClassModel.MethodOf(setter!)) }, assignment)));
    if (tag is not null)
      into.Add(new IrFieldStore(target, field!.Kind!, tag));

    if (property is null)
      Restored(target, field, into);

    return true;
  }

  /// <summary>
  /// A call of the constructor of the base class - the first statement of a constructor of a derived
  /// class, which <see cref="Function"/> checks - or of a method of a base class on <c>this</c>, which
  /// selects that very method.
  /// </summary>
  private IrExpr Inherited(BaseReference reference, Node node) {
    if (reference.Receiver is { } receiver)
      return this.Explicit(reference, receiver, node);

    var self = new IrLocalRef(this._receiver ?? throw this.Unsupported(node, "super outside a method"));
    if (reference.IsConstructor) {
      if (this._model.Candidate.Member != MemberKind.Constructor)
        throw this.Unsupported(node, "a call of the constructor of the base class outside a constructor");

      if (reference.Owner.Forwards) {
        var (forwarded, given) = this.Forwarded(reference.Owner, node, reference.Arguments);
        return new IrCall(forwarded.Function, IrType.Void, [self, .. given]);
      }

      if (reference.Owner.IsLibrary)
        return this.LibraryConstructor(reference, node, self);

      // The call stands first in the constructor, with no statement in front of it or in its arguments (#4508).
      if (reference.Member is { } chained && types.ModelOf(chained).Parameters.Count is var taken && !Extra(reference.Arguments, taken) && this.Surplus(reference.Arguments, taken).Count > 0)
        throw this.Unsupported(node, $"a call of the constructor of {reference.Owner.Name} with an argument past its {taken} parameters that has an effect or may throw");

      return new IrCall(reference.Owner.Creator!.Function, IrType.Void, [self, .. this.Arguments(node, reference.Arguments, reference.Member)]);
    }

    if (reference.Member is not { } method)
      throw this.Unsupported(node, $"the method {reference.Key} of {reference.Owner.Name}, which it does not have");

    var called = ClassModel.MethodOf(method);
    return this.InFront(this.Unplaced(reference.Arguments, method), new IrMethodCall(types.ModelOf(method).ReturnType, called, self, this.Arguments(node, reference.Arguments, method)) {
      Kind = called.IsVirtual ? IrMethodCallKind.Base : IrMethodCallKind.Direct
    });
  }

  /// <summary>
  /// <c>super.m(…)</c> as a statement where no class of the file above has <c>m</c> (#3691): <c>super.m</c> is <c>undefined</c>, so
  /// the call evaluates its arguments, in order, and then throws node's TypeError (ECMA-262 §13.3.7.1, §13.3.6.2). The throw is
  /// a call of a function of the module, as no target sees a statement behind it it would call unreachable. Where node may find
  /// something under the key it is refused as before (<see cref="MayInherit"/>).
  /// </summary>
  private bool MissingSuper(CallExpression call, List<IrStmt> into) {
    if (call.Callee is not MemberExpression { Object: Super, Computed: false }
        || Inheritance.Of(call, this._model.Candidate.Class, types.Names.ClassNamed) is not { Member: null, IsConstructor: false, Receiver: null } reference
        || MayInherit(reference.Owner, reference.Key, this._model.Candidate.IsStatic))
      return false;

    // An argument that does nothing - a constant, a function, a read - is left out. An assignment and a call are statements of their
    // own; the value of anything else goes into a variable, as not every target takes an operator or a ?: as a statement.
    foreach (var argument in call.Arguments.Where(argument => argument is not (Acornima.Ast.Literal or FunctionExpression or ArrowFunctionExpression or ThisExpression) && types.Names.Callee(argument) is null)) {
      if (argument is AssignmentExpression or UpdateExpression) {
        this.Effect(argument, into);
        continue;
      }

      var effect = this.Expression(argument);
      if (effect is IrCall or IrMethodCall)
        into.Add(new IrExprStmt(effect));
      else if (effect is not (IrNull or IrStrConst) && !IrPurity.IsPure(effect))
        this.Once(effect, into);
    }

    var name = $"$notFunction_{reference.Key}";
    if (this._notFunctions.Add(name))
      this.Callbacks.Add(new IrFunction(name, false, IrType.Void, [], [], new IrBlock([
        new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1),
          [new IrStrConst($"(intermediate value).{reference.Key} is not a function")]))])));

    into.Add(new IrExprStmt(new IrCall(name, IrType.Void, [])));
    return true;
  }

  /// <summary>
  /// Whether <c>super.key</c> may be something although no class above declares the method: a class of the library has members of
  /// its own, a class handed to other code may have been given some, an accessor runs, a static field may hold a function, and
  /// every prototype ends at <c>Object.prototype</c>, every class at <c>Function.prototype</c>.
  /// </summary>
  private static bool MayInherit(ClassModel above, string key, bool isStatic)
    => _prototypeNames.Contains(key) || isStatic && _functionNames.Contains(key)
      || above.Lineage.Any(type => type.IsLibrary || type.IsHandedOn || isStatic && type.Statics.ContainsKey(key) || type.Members.Any(member => member.Key == key && member.IsStatic == isStatic));

  /// <summary>The names of <c>Function.prototype</c> whose read gives a function or throws an error of its own.</summary>
  private static readonly string[] _functionNames = ["call", "apply", "bind", "caller", "arguments"];

  /// <summary>The functions that throw the TypeError of a call of a method no class above has, by name (#3691).</summary>
  private readonly HashSet<string> _notFunctions = [];

  /// <summary>
  /// <c>C.prototype.m.call(o, …)</c> (#2616): the method of C itself, not an override, runs on an object of C or of a class below it.
  /// That is the call of the method of the object where every class the object may be of has C's method - the object is made there
  /// by <c>new C(…)</c>, or no class below its own replaces the method - and is refused elsewhere, as is an object of another class.
  /// </summary>
  private IrMethodCall Explicit(BaseReference reference, Expression receiver, Node node) {
    if (reference.Member is not { } method)
      throw this.Unsupported(node, $"the method {reference.Key} of {reference.Owner.Name}, which it does not have");

    if (types.Of(receiver).Class is not { } held || !held.Lineage.Contains(reference.Owner))
      throw this.Unsupported(receiver, $"{types.Text(receiver)}, which is no object of {reference.Owner.Name}, as the object of a method of its prototype");

    var made = receiver is NewExpression creation && types.Names.ClassNamed(creation.Callee) == held;
    if (!(made ? held.Member(MemberKind.Method, reference.Key) == method
        : types.Names.Classes.Values.Where(type => type.Lineage.Contains(held)).All(type => type.Member(MemberKind.Method, reference.Key) == method)))
      throw this.Unsupported(node, $"the method {reference.Key} of {reference.Owner.Name} on an object whose class may replace it");

    var called = ClassModel.MethodOf(method);
    return this.Site(new IrMethodCall(types.ModelOf(method).ReturnType, called, this.Before(this.Expression(receiver), this.Unplaced(reference.Arguments, method)), this.Arguments(node, reference.Arguments, method)) { Kind = Dispatch(called) }, node);
  }

  /// <summary><c>++</c> and <c>--</c> of a static field or of a field of an object, as statements, in doubles; says whether it was one.</summary>
  private bool ObjectStep(UpdateExpression step, List<IrStmt> into) {
    if (step.Argument is not MemberExpression member)
      return false;

    var one = new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1));
    var op = step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract;
    if (this._model.Bindings.GetValueOrDefault(member) is Variable global) {
      into.Add(Write(global, new IrBinary(op, Read(global), one)));
      return true;
    }

    if (types.Of(member.Object).Class is not { } owner)
      return false;

    if (Binder.KeyOf(member) is not { } key || owner.Field(key) is not { IsVirtual: false } field)
      throw this.Unsupported(step, $"{(step.Operator == Operator.Increment ? "++" : "--")} of {types.Text(member)}, which is no field");

    var target = this.Once(this.Expression(member.Object), into);
    var current = new IrFieldLoad(target, field.Ir!);
    var type = field.Ir!.Type;
    // A field that may still be undefined or null steps the number ToNumber makes of it, NaN or 0, and holds a number after (#2658).
    // A field of BigInts is stepped by 1n, as ++ of a BigInt adds 1n (#2678).
    var stepped = type == IrType.F64 ? new IrBinary(op, current, one)
      : type.IsBigInt ? new IrBinary(op, current, new IrBigConst(1))
      : type is { IsOptional: true, Underlying: var underlying } && underlying == IrType.F64
        ? this.To(new Typed(new IrBinary(op, this.Present(new Typed(current, field.Variable.Type), member).Expr, one), JsType.F64), type, step)
        : throw this.Unsupported(step, $"{(step.Operator == Operator.Increment ? "++" : "--")} of the field {key} of the type {type}");
    into.Add(new IrFieldStore(target, field.Ir!, stepped));
    Restored(target, field, into);
    return true;
  }

  /// <summary><c>===</c> and <c>!==</c> of references: identity; <c>null</c> takes the type of the other side.</summary>
  private IrExpr Identity(Operator op, Node left, Node right, Node whole) {
    // A member of a frozen object is made anew where it is read: its identity is not kept (#1371).
    if (new[] { left, right }.Select(node => types.Of(node)).FirstOrDefault(type => type.Class?.Frozen is not null) is { } frozen)
      throw this.Unsupported(whole, $"a comparison of members of the frozen object {frozen.Class!.Name} by identity");

    if (this.IsBytesOver(left) || this.IsBytesOver(right))
      throw this.Unsupported(whole, "a comparison of a typed array over an ArrayBuffer by identity");

    var first = this.Expression(left);
    var second = this.Expression(right);
    // The inference compares a reference only with a reference or null, never null with null.
    var type = first is IrNull { Type.Kind: IrTypeKind.Void } ? second.Type : first.Type;
    IrExpr Typed(IrExpr value) => value is IrNull { Type.Kind: IrTypeKind.Void } ? new IrNull(type) : value;
    var same = new IrReferenceEquals(Typed(first), Typed(second));
    return op is Operator.StrictEquality or Operator.Equality ? same : new IrUnary(IrUnaryOp.LogicalNot, same);
  }

}
