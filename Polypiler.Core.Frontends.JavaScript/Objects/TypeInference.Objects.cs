using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

internal sealed partial class TypeInference {

  /// <summary>
  /// Lets a value reach a member of an object, which the class of the object decides: a field takes
  /// what is stored or stepped into it, a setter's parameter what is assigned to the property, a
  /// method's parameters what is passed. A view stored into a field escapes, and so does the view in the
  /// variable it is read or cut from: both are memories. Says whether a type changed.
  /// </summary>
  /// <summary>
  /// The field a store adds to the objects of a class outside its constructor, <c>tests[i].key = k</c> (#2378): a
  /// field that holds undefined from the constructor on, as the objects that never get the property read it.
  /// The field belongs to the nearest class of the lineage with a constructor, which starts it. <see langword="null"/>
  /// for a compound store, where the key is a member, private, of a frozen object or a typedef, or no class of the
  /// lineage has a constructor.
  /// </summary>
  private ClassField? Added(ClassModel owner, string key, AssignmentExpression store) {
    // __proto__ is no property of its own: a store into it changes the prototype.
    if (Binder.Compound(store.Operator) is not null || key.StartsWith('#') || key == "__proto__" || owner.HasInstanceMember(key) || owner.Frozen is not null || owner.IsTypedef)
      return null;

    if (owner.Lineage.FirstOrDefault(type => type.Constructor is not null) is not { } starting)
      return null;

    // The name an error gives itself, this.name = '…', is dropped, as every backend names the class it writes.
    if (key == "name" && store.Right is StringLiteral && owner.Lineage.Any(type => type.IsLibrary))
      return null;

    var field = new ClassField(key, new Variable(ClassModel.IrName(key), store.Left, false), null) {
      Undefined = new Identifier("undefined") { Range = store.Range, Location = store.Location },
      IsLate = true
    };
    starting.Fields.Add(field);
    this.Reach(field.Variable, JsType.UndefinedValue, store);
    // A class made for literals or for copied keys below it that has a field of the key already - a literal that has the key, a
    // copy that found the class without it - has that one field from now on, which holds what the own field held.
    foreach (var below in this.Shapes.Classes.Below(starting).Where(below => below != starting && below.OwnField(key) is not null)) {
      var own = below.OwnField(key)!;
      below.Fields.Remove(own);
      this.Reach(field.Variable, own.Variable.Type, store);
    }

    // A derived class whose getter and setter of the key no base class has makes the field a virtual property, as at
    // a field its constructor starts (#1402): the store runs the setter of the object's class (#2412).
    foreach (var derived in this.Classes.Values.Distinct().Where(type => type.Base?.Lineage.Contains(starting) == true)) {
      var accessors = derived.Members.Where(member => member.Key == key && !member.IsStatic && member.Member is MemberKind.Getter or MemberKind.Setter && member.Overrides is null).ToList();
      if (accessors.Count == 0)
        continue;

      if (accessors.Count != 2 || accessors[0].Member == accessors[1].Member) {
        derived.Problem ??= accessors[0].Member == MemberKind.Getter ? $"a getter of {key} without a setter over a field of its base class" : $"a setter of {key} without a getter over a field of its base class";
        continue;
      }

      foreach (var accessor in accessors) {
        accessor.OverridesField = field;
        field.Accessors.Add(accessor);
      }
    }

    this._known.Clear();
    return field;
  }

  /// <summary>
  /// <c>delete o.k</c> (#3834): the field of the key, of the class of <c>o</c> or of a class made below it for literals or copied
  /// keys, may lack the key and holds undefined from then on. Says whether a type changed.
  /// </summary>
  private bool Deleted(Flow flow) {
    if (this.Of(flow.Source!).Class is not { } owner || Binder.DeletedKey((MemberExpression)((UnaryExpression)flow.Node).Argument) is not { } key)
      return false;

    var changed = false;
    foreach (var field in this.Removable(owner, key).Where(field => !field.Deletable)) {
      field.Deletable = true;
      changed = true;
    }

    foreach (var field in this.Removable(owner, key))
      changed |= this.Reach(field.Variable, JsType.UndefinedValue, flow.Node);

    if (changed)
      this._known.Clear();

    return changed;
  }

  /// <summary>The fields of a key that an object of a class may have: the class's own, or those of the classes made below it.</summary>
  public IReadOnlyList<ClassField> Removable(ClassModel owner, string key)
    => owner.Field(key) is { } field ? [field] : [.. this.Shapes.Classes.Below(owner).Select(below => below.OwnField(key)).OfType<ClassField>()];

  /// <summary>Every value a function of the file stores into a field, and the value of its declaration (#2482).</summary>
  private readonly Dictionary<ClassField, HashSet<Node>> _made = new(ReferenceEqualityComparer.Instance);

  private HashSet<Node> Made(ClassField field) {
    if (!this._made.TryGetValue(field, out var made)) {
      this._made[field] = made = new(ReferenceEqualityComparer.Instance);
      if (field.Initializer is { } initializer)
        made.Add(initializer);
    }

    return made;
  }

  /// <summary>
  /// Whether a store into an element of the Array a field holds stays inside its length (#2482): proven as for an Array a function
  /// makes, over every value the file stores into the field; the length a loop runs to is the field's own where it reads the field.
  /// A field written past its length is a list, as a variable is. The length is the field's own only where the loop reads it of
  /// the object the store writes: <c>this</c>, or the same variable. A field the file only ever makes with elements is filled in
  /// place - a table <c>new Array(256)</c> whose entries a key schedule swaps - and stays an array where an index nothing bounds
  /// writes it; a literal index past every length it is made with, or any write of a field once made empty, grows it.
  /// </summary>
  private bool Inside(FunctionModel model, ClassField field, AssignmentExpression store, MemberExpression held)
    => (!this.Made(field).Any(Empty) && store.Left is MemberExpression { Property: not NumericLiteral })
      || Bounds.Inside(model, [.. this.Made(field)], store, measured => measured is MemberExpression { Computed: false } read && Binder.KeyOf(read) == field.Key
      && (read.Object, held.Object) switch {
        (ThisExpression, ThisExpression) => true,
        (Identifier reader, Identifier holder) => model.Bindings.GetValueOrDefault(reader) is Variable variable && model.Bindings.GetValueOrDefault(holder) == variable,
        _ => false
      });

  /// <summary>
  /// What a value stored into a field is made as: where it is a local of the function, every value the local is given, so that
  /// <c>const a = []; this.v = a</c> makes the field empty as <c>this.v = []</c> does (#2634); any other value as it stands.
  /// </summary>
  private static IEnumerable<Node> Making(FunctionModel model, Expression value)
    => value is Identifier name && model.Bindings.GetValueOrDefault(name) is Variable { IsParameter: false } local
      && model.Flows.Where(flow => flow.Kind == FlowKind.Assign && flow.Target == local).Select(flow => flow.Node).ToList() is { Count: > 0 } given
      ? given : [value];

  /// <summary>Whether an expression makes an Array of no elements: <c>[]</c>, <c>new Array()</c> or <c>new Array(0)</c>.</summary>
  private static bool Empty(Node made)
    => made is ArrayExpression { Elements.Count: 0 } or NewExpression { Callee: Identifier { Name: "Array" }, Arguments: [] or [NumericLiteral { Value: 0 }] };

  private bool ApplyMember(FunctionModel model, Flow flow) {
    switch (flow.Kind) {
      case FlowKind.FieldStore:
        var store = (AssignmentExpression)flow.Node;
        var target = (MemberExpression)store.Left;
        if (this.Of(target.Object).Class is not { } owner || Binder.KeyOf(target) is not { } key)
          return false;

        var value = Binder.Compound(store.Operator) is null ? this.Of(store.Right) : this.Combined(store);
        if ((owner.Field(key) ?? Added(owner, key, store)) is { } field) {
          value = Fresh(field.Variable.Type, store.Right, value);
          if (Binder.Compound(store.Operator) is null)
            this.Made(field).UnionWith(Making(model, store.Right));


          var origin = value.IsView && Origin(store.Right) is Identifier read && model.Bindings.GetValueOrDefault(read) is Variable { Type.IsView: true } source
            && this.Reach(source, value.Stored(), store.Right);
          // An array stored into a field that is a list is that list where it comes from as well (#2372).
          return this.Reach(field.Variable, value.Stored(), store.Right) | origin | this.Fit(model, store.Right, field.Variable.Type)
            | this.Alias(model, store.Right, field.Variable.Type);
        }

        return owner.Member(MemberKind.Setter, key) is { } setter && this.ModelOf(setter).Parameters.ElementAtOrDefault(0) is { } parameter
          && ((parameter.Declared is null ? this.Pass(parameter, value, store.Right) : parameter.Declared.IsStated && this.Shape(parameter, value, store.Right))
            | (parameter.Declared is { Kind: JsKind.Array, IsStated: false } && this.NullArray(parameter, value))
            // An object of a class above the one a setter states is stored as it is, as a method takes it (#4156).
            | (parameter.Declared is { Kind: JsKind.Object or JsKind.Array } && this.Generalized(parameter, value))
            | this.Nulled(parameter, value) | this.Alias(model, store.Right, parameter.Type));
      case FlowKind.FieldStep:
        var step = (UpdateExpression)flow.Node;
        var stepped = (MemberExpression)step.Argument;
        return this.Of(stepped.Object).Class?.Field(Binder.KeyOf(stepped)!) is { } counter && this.Reach(counter.Variable, Stepped(counter.Variable.Type), step);
      default:
        var call = (CallExpression)flow.Source!;
        var callee = (MemberExpression)call.Callee;
        // The parameters a call of a method leaves out take undefined, as those of a function do (#2495, #2521).
        if (flow.Missing)
          return this.Of(callee.Object).Class is { } receiver && Binder.KeyOf(callee) is { } called && this.MethodOf(receiver, called, call) is { } omitting
            && this.ModelOf(omitting).Parameters.Skip(flow.Index).Where(parameter => parameter.Default is null || !IsLiteral(parameter.Default))
              .Aggregate(false, (changed, parameter) => changed | (parameter.Declared is null ? this.Pass(parameter, JsType.UndefinedValue, flow.Node)
                : !this.ModelOf(omitting).IsPublic && this.Absent(parameter)));

        if (this.CallbackCall(call) is not null || this.LengthFrom(call) is not null)
          return this.Callback(call, flow.Index);

        return this.Of(callee.Object).Class is { } type && Binder.KeyOf(callee) is { } name && this.MethodOf(type, name, call) is { } method
          && this.ModelOf(method).Parameters.ElementAtOrDefault(flow.Index) is { } argument
          && ((argument.Declared is null ? this.Pass(argument, this.Of(flow.Node), flow.Node) : argument.Declared.IsStated && this.Shape(argument, this.Of(flow.Node), flow.Node))
            | (argument.Declared is not null && this.Hint(argument, this.Of(flow.Node)))
            | this.Nulled(argument, this.Of(flow.Node))
            | (argument.Declared is { Kind: JsKind.Array, IsStated: false } && this.Listed(argument, this.Of(flow.Node)))
            | (argument.Declared is { Kind: JsKind.Array, IsStated: false } && this.NullArray(argument, this.Of(flow.Node)))
            // An object of a class above the one a method states holds the class above, as one passed to a function does (#2753, #2824).
            | (argument.Declared is { Kind: JsKind.Object or JsKind.Array } && this.Generalized(argument, this.Of(flow.Node)))
            | this.Alias(model, flow.Node, argument.Type)
            | (argument.Type is { IsView: true, IsMemory: true } && this.Kept(model, flow.Node)));
    }
  }

  /// <summary>
  /// A new Array a store makes, which nothing else holds, as one of the integers the place states where
  /// its own fit them (#1413, #1416); one the program grows joins the place as a list all the same. Any
  /// other value as it is.
  /// </summary>
  private static JsType Fresh(JsType? place, Node made, JsType value)
    => IsFresh(made) && value is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { Kind: JsKind.Number } given } && (given.IsInteger || given.IsWhole)
      && place is { Kind: JsKind.Array, IsView: false, Element: { AdmitsWhole: true } element } && JsType.Join(element, given) == element
      ? JsType.ArrayOf(element, true)
      // An object literal of keys a typedef declares, where JSDoc states the typedef, is an object of its class, as it is lowered (#1409).
      : place is { Kind: JsKind.Object, Class: { IsTypedef: true } typedef } && value.Kind == JsKind.Record && made is ObjectExpression literal
        && literal.Properties.All(property => property is Property { Computed: false, Key: Identifier { Name: var key } } && typedef.OwnField(key) is not null)
      ? place.Present : value;

  /// <summary>Whether an expression makes a new Array: a literal, <c>new Array(…)</c>, or the <c>fill</c> of one.</summary>
  private static bool IsFresh(Node made) => made switch {
    ArrayExpression => true,
    NewExpression { Callee: Identifier { Name: "Array" } } => true,
    CallExpression { Callee: MemberExpression { Computed: false, Object: var filled, Property: Identifier { Name: "fill" } } } => IsFresh(filled),
    _ => false
  };

  /// <summary>What a view is made of: the receiver of <c>subarray</c>, as often as it is called, and the expression itself otherwise.</summary>
  private static Expression Origin(Expression view)
    => view is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "subarray" } } part } ? Origin(part.Object) : view;

  /// <summary>
  /// The one class nearest below a class that declares a method the class does not have, or <see langword="null"/> (#2619):
  /// JavaScript calls the method of the object, <c>prf.ComputeMac(m)</c> of the instance an algorithm creates, which the class it is
  /// known as cannot name. The call reaches it through a cast, which traps where the object has no such method and JavaScript
  /// throws its TypeError.
  /// </summary>
  public ClassModel? DeclaringMethod(ClassModel owner, string key) {
    if (owner.Member(MemberKind.Method, key) is not null || owner.Field(key) is not null)
      return null;

    var declaring = this.Classes.Values.Where(type => type != owner && type.Lineage.Contains(owner) && type.OwnMember(MemberKind.Method, key) is not null).ToList();
    return declaring.Where(type => !declaring.Exists(other => other != type && type.Lineage.Contains(other))).ToList() is [var nearest] ? nearest : null;
  }

  /// <summary>The method a call of an object of a class calls: its own or an inherited one, else that of the class below it that declares it (#2619).</summary>
  public Candidate? MethodOf(ClassModel owner, string key)
    => owner.Member(MemberKind.Method, key) ?? this.DeclaringMethod(owner, key)?.Member(MemberKind.Method, key);

  /// <summary>The method a call of an object of a class calls, the specialisation of the kind of its argument (#2744) where it is one.</summary>
  public Candidate? MethodOf(ClassModel owner, string key, CallExpression call) => this.MethodOf(owner, key) is { } method ? this.Specialised(method, call) : null;

  /// <summary>
  /// Of the specialisations of one method of the source (#2744), the one a call calls: whose alternative is of the kind of the value
  /// the call passes for the parameter; the method itself where it is no specialisation or no alternative is of that kind.
  /// </summary>
  public Candidate Specialised(Candidate method, CallExpression call) {
    if (method.Alternatives is not { } alternatives)
      return method;

    var position = method.Function.Params.ToList().FindIndex(declared => declared is Identifier { Name: var name } && alternatives.ContainsKey(name));
    if (call.Arguments.ElementAtOrDefault(position) is not Expression argument)
      return method;

    var given = this.Of(argument);
    var kind = given.Kind != JsKind.Null && given.IsAbsent ? given.Present.Kind : given.Kind;
    return method.Class!.Members.FirstOrDefault(other => other.Key == method.Key && other.Member == method.Member && other.IsStatic == method.IsStatic && other.Alternatives is not null
      && this.ModelOf(other).Parameters.ElementAtOrDefault(position)?.Declared?.Kind == kind) ?? method;
  }

  /// <summary>
  /// The class below a class that declares a property the class itself lacks (#2437): the nearest one, from which every other class
  /// that declares it derives; <see langword="null"/> where none does or two unrelated ones do. An object of the class read
  /// for the property is one of that class - <c>this.algorithm.LC</c> of the instance of an algorithm whose field states
  /// the framework's base class - and an object of no such class, which JavaScript reads undefined of, traps.
  /// </summary>
  public ClassModel? Declaring(ClassModel owner, string key) => this.Declarings(owner, key) is [var nearest] ? nearest : null;

  /// <summary>
  /// Every class below a class that declares a property the class itself lacks, nearest first (#3556): those no other declaring
  /// class is above, in the order the file declares them - deoxys-ii's two algorithm classes, which each declare
  /// <c>SupportedKeySizes</c> below the framework's <c>AeadAlgorithm</c>. Empty where none does.
  /// </summary>
  public List<ClassModel> Declarings(ClassModel owner, string key) {
    var declaring = this.Classes.Values.Where(type => type != owner && type.Lineage.Contains(owner)
      && (type.Field(key) is not null || type.Member(MemberKind.Getter, key) is not null)).ToList();
    return [.. declaring.Where(type => !declaring.Exists(other => other != type && type.Lineage.Contains(other)))];
  }

  /// <summary>
  /// The fields a read of a property may reach, which what is stored into the Array it reads widens or grows (#3556): the field of
  /// the class the object is of, else that of every nearest class below that declares it. Empty where it reads no field.
  /// </summary>
  private List<ClassField> FieldsOf(MemberExpression read) {
    if (this.Of(read.Object).Class is not { } owner || Binder.KeyOf(read) is not { } key)
      return [];

    if (owner.Field(key) is { } own)
      return [own];

    return [.. this.Declarings(owner, key).Select(type => type.Field(key)).OfType<ClassField>()];
  }

  /// <summary>
  /// Whether an object of a class has a method of a key, as <c>if (cipherInstance.Dispose)</c> asks (#2823): true where the class
  /// has the method, own or inherited, and neither it nor a class below has a field or an accessor of the key, which could make
  /// the property something else; false where no class from it down has anything of the key; <see langword="null"/> where only
  /// the class of the object could tell.
  /// </summary>
  public bool? HasMethod(ClassModel owner, string key) {
    bool Other(ClassModel type) => type.Field(key) is not null || type.Member(MemberKind.Getter, key) is not null || type.Member(MemberKind.Setter, key) is not null;
    var below = this.Classes.Values.Where(type => type.Lineage.Contains(owner)).Append(owner).ToList();
    if (below.Exists(Other))
      return null;
    if (owner.Member(MemberKind.Method, key) is not null)
      return true;

    return below.Exists(type => type.Member(MemberKind.Method, key) is not null) ? null : false;
  }

  /// <summary>The type of a property read of an object: a field, or the result of a getter; nothing for anything else.</summary>
  private JsType MemberType(ClassModel owner, MemberExpression member) {
    if (Binder.KeyOf(member) is not { } key)
      return JsType.Unknown;

    if (owner.Field(key) is { } field)
      return field.Variable.Type;

    if (owner.Member(MemberKind.Getter, key) is { } getter)
      return this.ResultOf(this.ModelOf(getter));

    // The name of an error no store names is the native error's own (#3703).
    if (key == "name" && owner.Lineage.Any(ancestor => ancestor.IsLibrary))
      return JsType.String;

    if (this.Declaring(owner, key) is { } below) {
      // An object of a class above the one that declares the property reads it as undefined, as JavaScript does (#2931).
      var type = this.MemberType(below, member);
      return this.MadeAbove(owner, below) ? JsType.Join(type, JsType.UndefinedValue) : type;
    }

    // One that unrelated classes below declare is what they declare, joined: the lowering reads it as the class the object is (#3556);
    // an object of none of them reads undefined, as one of a class above does (#2931).
    if (this.Declarings(owner, key) is not { Count: > 1 } siblings)
      return JsType.Unknown;

    var joined = siblings.Select(type => this.MemberType(type, member)).Aggregate(JsType.Join);
    return this.MadeOutside(owner, siblings) ? JsType.Join(joined, JsType.UndefinedValue) : joined;
  }

  /// <summary>
  /// Whether the file makes an object of a class that is the class or derives from it but not from the class below (#2931): such an
  /// object may be where a property only the class below has is read, and JavaScript reads undefined of it.
  /// </summary>
  public bool MadeAbove(ClassModel owner, ClassModel below) => this.MadeOutside(owner, [below]);

  /// <summary>
  /// Whether the file makes an object of the class, or of one derived from it, that derives from none of the classes below (#3556):
  /// such an object reads a property only those classes have as undefined.
  /// </summary>
  public bool MadeOutside(ClassModel owner, IReadOnlyCollection<ClassModel> below)
    => this._models.Values.Append(this.Initializers).Any(model => model?.Made.Any(made => made.Lineage.Contains(owner) && !below.Any(made.Lineage.Contains)) == true);

  /// <summary>
  /// The type of a call of a constructor or a method of a base class - nothing, or the method's
  /// result - of a getter of a base class read through <c>super</c>, and of <c>instanceof</c>; <see langword="null"/> for any other node.
  /// </summary>
  private JsType? Inherited(Node node) {
    var current = this._scope!.Candidate.Class;
    if (Inheritance.Of(node, current, this.Names.ClassNamed) is { } reference)
      return reference.IsConstructor ? JsType.Undefined : reference.Member is { } method ? this.ResultOf(this.ModelOf(method)) : JsType.Unknown;

    return node switch {
      MemberExpression { Object: Super } member when current?.Base is { } @base => this.MemberType(@base, member),
      BinaryExpression { Operator: Operator.InstanceOf } test when this.Names.ClassNamed(test.Right) is not null => JsType.Boolean,
      _ => null
    };
  }

  private List<List<Candidate>>? _slots;

  /// <summary>
  /// Gives the methods of each slot of a hierarchy - a method and its overrides - one signature:
  /// the join of their results and of their parameters, since a call through the base class reaches
  /// any of them. Says whether a type changed.
  /// </summary>
  private bool Unify() {
    var changed = this.UnifyShapes();
    if ((this._slots ??= Inheritance.Slots(this.Classes.Values)).Exists(this.Apart)) {
      this._slots = Inheritance.Slots(this.Classes.Values);
      changed = true;
    }

    foreach (var slot in this._slots) {
      var models = slot.Select(this.ModelOf).ToList();
      // A method that states no result returns what the one it overrides, or one that overrides it, states (#1413).
      if (models.Select(model => model.StatedResult).FirstOrDefault(stated => stated is not null) is { } statedResult)
        foreach (var model in models.Where(model => model.StatedResult is null)) {
          model.StatedResult = statedResult;
          changed = true;
        }

      // The type JSDoc states for the result is that of the whole slot too: the one the highest method states that states one (#2858).
      if (models.Select(model => model.DeclaredResult).FirstOrDefault(declared => declared is not null) is { } declaredResult)
        foreach (var model in models)
          model.DeclaredResult = declaredResult;

      var result = models.Select(model => model.Result).Aggregate(JsType.Join);
      foreach (var model in models.Where(model => model.Result != result)) {
        model.ResultEvidence ??= models.Select(other => other.ResultEvidence).FirstOrDefault(evidence => evidence is not null);
        model.Result = result;
        this._known.Clear();
        changed = true;
      }

      for (var index = 0; index < models.Min(model => model.Parameters.Count); ++index) {
        var parameters = models.Select(model => model.Parameters[index]).ToList();
        var entry = parameters.Select(parameter => parameter.Entry).Aggregate(JsType.Join);
        foreach (var parameter in parameters.Where(parameter => parameter.Entry != entry))
          // A stated T[] takes the kind of array the overrides are passed, its elements staying the stated ones (#1374).
          changed |= parameter.Declared is null ? this.Pass(parameter, entry, parameter.Declaration)
            : (parameter.Declared.IsStated && this.Shape(parameter, entry, parameter.Declaration))
              // A stated class gives way to the class above that one of the methods holds, so an override keeps its signature (#2753).
              | (parameter.Declared.Kind is JsKind.Object or JsKind.Array && this.Generalized(parameter, entry));
        // A null passed for an optional parameter of one of them may reach every other one (#2936).
        if (parameters.Exists(parameter => parameter.Entry.MayBeNull))
          foreach (var parameter in parameters)
            changed |= this.Nulled(parameter, JsType.Null);
      }
    }

    return changed | this.UnifyFields();
  }

  /// <summary>
  /// Takes the getters of a slot out of it that give another type than the getter they replace (#4158, darkcrypt-cartman2x's
  /// <c>get key() { return this._hasKey ? true : null; }</c> over the key bytes): JavaScript finds the getter of the object's class
  /// first (ECMA-262 §10.1.8), so such a getter is one of its own that hides the other, of the type of its own returns, and a read
  /// through a class above that may reach it is refused where it is lowered. Every getter of the slot starts again from what its own
  /// returns give. Says whether one was taken out.
  /// </summary>
  private bool Apart(List<Candidate> slot) {
    if (slot[0].Member != MemberKind.Getter)
      return false;

    var root = this.ModelOf(slot[0]).Returned;
    var apart = slot.Skip(1).Where(getter => JsType.Join(root, this.ModelOf(getter).Returned) is { Kind: JsKind.Conflict, IsDynamic: false }).ToList();
    foreach (var getter in apart)
      (getter.Hides, getter.Overrides) = (getter.Overrides, null);

    if (apart.Count == 0)
      return false;

    foreach (var model in slot.Select(this.ModelOf))
      model.Result = model.Returned;

    this._known.Clear();
    return true;
  }

  /// <summary>
  /// Gives a field that derived classes declare accessors over one type with them (#1402): the field
  /// is the base implementation of a property whose getters return and whose setters take what any
  /// read or store of the key reaches. Says whether a type changed.
  /// </summary>
  private bool UnifyFields() {
    var changed = false;
    foreach (var field in this.Classes.Values.Distinct().SelectMany(owner => owner.Fields).Where(field => field.IsVirtual)) {
      var getters = field.Accessors.Where(member => member.Member == MemberKind.Getter).Select(this.ModelOf).ToList();
      var setters = field.Accessors.Where(member => member.Member == MemberKind.Setter).Select(member => this.ModelOf(member).Parameters.ElementAtOrDefault(0)).OfType<Variable>().ToList();
      var type = getters.Select(model => model.Result).Concat(setters.Select(parameter => parameter.Entry)).Aggregate(field.Variable.Type, JsType.Join);
      changed |= this.Reach(field.Variable, type, field.Variable.Declaration);
      foreach (var model in getters.Where(model => model.Result != type)) {
        model.Result = type;
        this._known.Clear();
        changed = true;
      }

      // The type JSDoc states for a setter's value is a hint the property's values widen (#2570), but where it is a contract.
      foreach (var parameter in setters.Where(parameter => parameter.Entry != type))
        changed |= parameter.Declared is null || (!this.Contracts && !parameter.Declared.IsStated) ? this.Pass(parameter, type, parameter.Declaration)
          : parameter.Declared.IsStated && this.Shape(parameter, type, parameter.Declaration);
    }

    return changed;
  }

  /// <summary>The type of what a call of a function yields, as its result type in the IR says once it has one.</summary>
  private JsType ResultOf(FunctionModel model)
    // A whole double stays one: its range is what the IR type of a double does not say (#1413).
    => model.Result.IsWhole && model.ReturnType == Polypiler.Core.IR.IrType.F64 ? model.Result
    // Only null returned where a reference type is stated: a value of that type, which is null (#2526).
    : model.Result.Kind == JsKind.Null && model.StatedResult is { Ir.IsNullable: true } stated ? JsType.Join(stated, model.Result)
    : model.Result.Kind is JsKind.Unknown or JsKind.Array or JsKind.Record or JsKind.Conflict or JsKind.Object or JsKind.Function or JsKind.Sequence || model.Result.Ir is null ? model.Result : JsType.Of(model.ReturnType).AbsentAs(model.Result);

}
