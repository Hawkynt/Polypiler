using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

internal sealed partial class TypeInference {

  /// <summary>The <c>@typedef {Object}</c> records of the file (#1409).</summary>
  public required Typedefs Typedefs { get; init; }

  /// <summary>The class a JSDoc type names: a class of the file, else the class of a typedef; <see langword="null"/> for neither.</summary>
  public ClassModel? Named(string key) => this.Classes.GetValueOrDefault(key) is { IsLibrary: false } owner ? owner : this.Typedefs.Resolve(key, this.Named);

  /// <summary>
  /// The branch of <c>x === undefined ? d : x</c> - or of <c>x !== undefined ? x : d</c>, <c>==</c>,
  /// <c>!=</c> and <c>null</c> alike - that reads the value its test proves present, where <c>x</c> is a
  /// variable or a chain of keys of one that nothing between the test and the branch changes, and the
  /// test rules out every absent value that reaches it: of that branch the value is present (#1409).
  /// <see langword="null"/> for any other conditional.
  /// </summary>
  public Node? PresentBranch(ConditionalExpression choice) {
    if (choice.Test is not BinaryExpression { Operator: Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality } compared)
      return null;

    var names = this.Names;
    var (literal, tested) = names.IsAbsentLiteral(compared.Right) ? (compared.Right, compared.Left) : names.IsAbsentLiteral(compared.Left) ? (compared.Left, compared.Right) : (null, null);
    if (literal is null || !IsPlace(tested!))
      return null;

    var type = this.Of(tested!);
    var strict = compared.Operator is Operator.StrictEquality or Operator.StrictInequality;
    if (!type.IsAbsent || strict && (literal is NullLiteral ? type.MayBeUndefined : type.MayBeNull))
      return null;

    var branch = compared.Operator is Operator.Equality or Operator.StrictEquality ? choice.Alternate : choice.Consequent;
    return IsPlace(branch) && this.Text(branch) == this.Text(tested!) ? branch : null;
  }

  /// <summary>Whether reading an expression twice reads one value: a name, <c>this</c>, or a key of such an expression.</summary>
  private static bool IsPlace(Node node) => node switch {
    Identifier or ThisExpression => true,
    MemberExpression { Computed: false, Property: Identifier } member => IsPlace(member.Object),
    _ => false
  };

  /// <summary>
  /// The type of <c>a || b</c> whose operands join to no type, where JavaScript yields the left one:
  /// an object that is never absent counts as true, so the right operand is never evaluated; of an
  /// object of a typedef that may be absent, an object literal the typedef takes on the right (#1409).
  /// <see langword="null"/> for any other.
  /// </summary>
  public JsType? Leftmost(LogicalExpression logical) {
    var left = this.Of(logical.Left);
    if (logical.Operator != Operator.LogicalOr || left.Kind != JsKind.Object || JsType.Join(left.Present, this.Of(logical.Right)).Kind != JsKind.Conflict)
      return null;

    return !left.IsAbsent ? left : left.Class!.IsTypedef && logical.Right is ObjectExpression ? left.Present : null;
  }

  /// <summary>
  /// The type of an object literal: a record of its keys in source order and the types of their
  /// values. A literal the subset does not take - a computed or repeated key, a key that is no name,
  /// a spread, a method, a getter or a setter - has no type, and the lowering names what it is.
  /// </summary>
  private JsType Record(ObjectExpression literal) {
    var keys = new List<string>();
    var types = new List<JsType>();
    foreach (var node in literal.Properties) {
      if (Plain(node) is not { } property || keys.Contains(property.Key))
        return JsType.Unknown;

      keys.Add(property.Key);
      types.Add(this.Of(property.Value));
    }

    // A literal whose shape has met objects of a class is an object of the class made for it (#1388).
    if (!this._literals.Exists(seen => seen.Literal == literal))
      this._literals.Add((this._scope, literal));

    if (this.Shapes.Classes.RecordOf(keys) is { } made)
      return JsType.Object(made);

    var shape = new RecordShape(this.Shapes, keys, types) { Origin = literal };
    if (types.Exists(type => type.Kind == JsKind.String) && !this.ReadByKey(literal))
      this._stringRecords[literal] = shape;

    return JsType.Record(shape);
  }

  /// <summary>
  /// Whether a literal is the value of a variable some member expression reads or writes at a computed key, by name in the
  /// function: such an object is a table (#2825) or none the subset takes, never a record of its keys (#4162).
  /// </summary>
  private bool ReadByKey(ObjectExpression literal) {
    if (this._scope?.Candidate.Function is not { Body: { } body })
      return false;

    string? name = null;
    var computed = new HashSet<string>(StringComparer.Ordinal);
    void Walk(Node node) {
      if (node is VariableDeclarator { Id: Identifier id } declarator && declarator.Init == literal)
        name = id.Name;
      else if (node is MemberExpression { Computed: true, Object: Identifier target })
        computed.Add(target.Name);

      foreach (var child in node.ChildNodes)
        Walk(child);
    }

    Walk(body);
    return name is not null && computed.Contains(name);
  }

  /// <summary>The shape of each object literal with a string value, which a struct cannot hold (#4162).</summary>
  private readonly Dictionary<ObjectExpression, RecordShape> _stringRecords = [];

  /// <summary>
  /// Makes the literals with a string value that met no class objects of the class made for their keys once nothing else changes
  /// (#4162, block/ff.js's vectors <c>{ n: 'Sample #1', r: 10, p: '0123456789' }</c>): a struct holds no string, and a literal that meets
  /// objects of a class is one of the class made for it (#1388) before. Says whether one was made.
  /// </summary>
  private bool StringRecords() {
    var made = false;
    foreach (var shape in this._stringRecords.Values.Where(shape => this.Shapes.Classes.RecordOf(shape.Keys) is null).ToList())
      made |= this.Shapes.Classes.Alone(shape) is not null;

    this._stringRecords.Clear();
    if (made)
      this._known.Clear();

    return made;
  }

  /// <summary>Every object literal of the file the subset takes, with the function it stands in.</summary>
  private readonly List<(FunctionModel? Scope, ObjectExpression Literal)> _literals = [];

  /// <summary>
  /// Lets the values of the literals of a record class reach its fields (#1388): a key the class it
  /// derives from lacks is a field of its own, made in the order of the keys; a key it has is the
  /// inherited field, which the value joins; an inherited field the literal lacks holds undefined.
  /// Says whether a type changed - a class made or moved by a join among them.
  /// </summary>
  private bool RecordFields() {
    var changed = false;
    if (this.Shapes.Classes.TakeChanged()) {
      this._known.Clear();
      changed = true;
    }

    var scope = this._scope;
    foreach (var (model, literal) in this._literals.ToList()) {
      var properties = literal.Properties.Select(Plain).OfType<(string Key, Node Value)>().ToList();
      if (this.Shapes.Classes.RecordOf([.. properties.Select(property => property.Key)]) is not { } made)
        continue;

      this._scope = model;
      foreach (var (key, value) in properties) {
        var field = made.Field(key);
        if (field is null) {
          field = new ClassField(key, new Variable(key, value, false), null);
          made.Fields.Add(field);
        }

        changed |= this.Reach(field.Variable, this.Of(value).Stored(), value);
      }

      foreach (var lacking in (made.Base?.Lineage ?? []).SelectMany(type => type.Fields).Where(field => !field.IsPrivate && properties.TrueForAll(property => property.Key != field.Key)))
        changed |= this.Reach(lacking.Variable, JsType.UndefinedValue, literal);
    }

    this._scope = scope;
    return changed;
  }

  /// <summary>
  /// <c>r[key] = v</c> in a loop over the keys of <c>o</c> (#1388): where <c>r</c> holds the one object
  /// a <c>new C(…)</c> made, a key of any class <c>o</c> may be of that <c>C</c> lacks is a field of the
  /// class synthesized for that <c>new</c>; the value is <c>o[key]</c>'s field of that class, or what
  /// <c>v</c> is. Says whether a type changed.
  /// </summary>
  private bool KeyedStore(Flow flow) {
    var kept = this.KeepsItsOwn(flow);
    if (flow.Target!.Creation is not { } creation || this.Names.ClassNamed(creation.Callee) is not { IsValue: false, IsLibrary: false } created
        || this.Of(flow.Source!) is not { Kind: JsKind.Object, IsAbsent: false, Class: { } source })
      return kept;

    var store = (AssignmentExpression)flow.Node;
    var copied = store.Right is MemberExpression { Computed: true, Object: Identifier read, Property: Identifier } && flow.Source is Identifier origin && read.Name == origin.Name;
    var changed = kept;
    foreach (var type in this.Shapes.Classes.Below(source)) {
      var lacking = type.Keys.Where(key => created.Field(key) is null && !created.HasInstanceMember(key)).ToList();
      if (lacking.Count == 0) {
        this.Shapes.Classes.Unextend(creation, type);
        continue;
      }

      var extension = this.Shapes.Classes.Extend(creation, created, flow.Source!, type, lacking);
      foreach (var key in lacking) {
        var field = extension.OwnField(key);
        if (field is null) {
          field = new ClassField(key, new Variable(key, store, false), null);
          extension.Fields.Add(field);
        }

        // The copy lacks the key where the object it is taken from does (#3832).
        field.IsLate |= type.Field(key) is { IsLate: true };

        // A key a delete may remove from the object it comes from may be missing from the copy as well (#3834).
        if (copied && type.Field(key) is { Deletable: true } && !field.Deletable) {
          field.Deletable = true;
          changed = true;
        }

        // Where a copy of the copy asks whether it has the key, the object it comes from has to say so first (#3834).
        if (copied && field.Deletable && type.Field(key) is { IsLate: true, Deletable: false } late) {
          late.Deletable = true;
          changed = true;
        }

        var value = copied ? type.Field(key)?.Variable.Type ?? JsType.Unknown : this.Of(store.Right);
        changed |= this.Reach(field.Variable, value.Stored(), store.Right);
      }
    }

    return changed;
  }

  /// <summary>
  /// A copy of the keys into an object whose class has one a store adds to some of the objects it comes from (#3834): the object
  /// keeps its own value where the source lacks the key, so the source says whether it has it. A class without the key reads the
  /// undefined the copy takes as the key it lacks, and needs no such field. Says whether a field changed.
  /// </summary>
  private bool KeepsItsOwn(Flow flow) {
    if (flow.Target!.Type.Class is not { } target || this.Of(flow.Source!).Class is not { } source)
      return false;

    var asked = this.Shapes.Classes.Below(source).SelectMany(type => type.Keys.Select(type.Field)).OfType<ClassField>()
      .Where(field => field is { IsLate: true, Deletable: false } && target.Field(field.Key) is not null).ToList();
    foreach (var field in asked)
      field.Deletable = true;

    return asked.Count > 0;
  }

  /// <summary>A property of an object literal or a pattern that is a name and a value, or <see langword="null"/>.</summary>
  public static (string Key, Node Value)? Plain(Node node) => node is Property { Kind: PropertyKind.Init, Computed: false, Method: false, Key: Identifier { Name: var key }, Value: var value }
    ? (key, value)
    : null;

}
