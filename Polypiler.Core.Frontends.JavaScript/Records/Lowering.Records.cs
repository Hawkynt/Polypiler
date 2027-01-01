using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// Object literals as value records. A literal of names and values that are numbers, truth values
/// or such literals is a struct, as long as nothing in the file can tell a value from a reference:
/// the object is never written after it is built, never given a new property, never compared by
/// identity, and never handed to anything but a function of the file. Every construct that would
/// break one of those conditions is refused by name, so what is imported is exactly what a copy
/// would compute.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>An object literal as the value of a struct type: its values in the order of its keys, which is the order of the fields.</summary>
  private IrExpr ObjectLiteral(ObjectExpression literal, IrType type) {
    var values = new List<(string Key, Node Value)>();
    foreach (var property in literal.Properties) {
      if (TypeInference.Plain(property) is not { } entry)
        throw this.Unsupported(property, Describe(property, "an object literal"));

      if (values.Exists(value => value.Key == entry.Key))
        throw this.Unsupported(property, $"the key {entry.Key} twice in an object literal");

      var kind = types.Of(entry.Value);
      if (kind.Kind is not (JsKind.Number or JsKind.Boolean or JsKind.Record or JsKind.Unknown))
        throw this.Unsupported(entry.Value, $"an object literal with a {kind.Describe()} value");

      values.Add(entry);
    }

    // The record may be one of more keys, of literals that reach the same place: a key this literal lacks is undefined (#2385).
    var fields = type.StructType!.Fields;
    return new IrStructNew(type, [.. fields.Select(field => values.FindIndex(value => value.Key == field.Name) is var index and >= 0
      ? this.Value(values[index].Value, field.Type)
      : this.To(new Typed(AbsentValue, JsType.UndefinedValue), field.Type, literal))]);
  }

  /// <summary>
  /// An object literal whose shape meets objects of a class (#1388): a new object of the class made for
  /// it, by its constructor, which runs none of the lineage; the values in the literal's order, then
  /// <c>undefined</c> for each field the literal lacks.
  /// </summary>
  private IrExpr RecordObject(ObjectExpression literal, ClassModel made) {
    var values = literal.Properties.Select(property => TypeInference.Plain(property)!.Value).ToDictionary(entry => entry.Key, entry => entry.Value);
    var undefined = new Typed(new IrNull(IrType.Void), JsType.UndefinedValue);
    return this.KindedRecord(new IrNew(IrType.Object(made.Ir), made.Creator!, [.. Classes.RecordFields(made).Select(field => values.TryGetValue(field.Key, out var value)
      ? this.Value(value, field.Ir!.Type)
      : this.To(undefined, field.Ir!.Type, literal))]), literal, made);
  }

  /// <summary>
  /// An object literal where a typedef is stated (#1409): a new object of its class, each field the
  /// value of its key converted to the field's type, and none - <c>undefined</c> - for an optional key the
  /// literal leaves out. The values are evaluated in the order of the literal, as JavaScript does, before
  /// the object is made. A key the typedef requires that the literal leaves out, and a key it does not
  /// have, are refused by name, as are keys in another order than the fields whose values have an effect.
  /// </summary>
  private IrExpr TypedefLiteral(ObjectExpression literal, ClassModel typedef) {
    var given = new Dictionary<string, Node>();
    foreach (var property in literal.Properties) {
      if (TypeInference.Plain(property) is not { } entry)
        throw this.Unsupported(property, Describe(property, "an object literal"));

      if (!given.TryAdd(entry.Key, entry.Value))
        throw this.Unsupported(property, $"the key {entry.Key} twice in an object literal");

      if (typedef.OwnField(entry.Key) is null)
        throw this.Refuse(property, JavaScriptFrontend.MixedKindsDescriptor, $"'{types.Text(literal)}' is no {typedef.Name}: it has the key {entry.Key}, which {typedef.Name} does not");
    }

    // The object is made of its values in the order of the fields: of keys in another order, values with an effect would run in another order.
    var ordered = typedef.Fields.Select(field => field.Key).Where(given.ContainsKey);
    if (!ordered.SequenceEqual(given.Keys) && given.Values.Any(value => Contains(value, node => node is CallExpression or NewExpression or UpdateExpression or AssignmentExpression)))
      throw this.Unsupported(literal, $"an object literal of {typedef.Name} whose keys are in another order than its @property tags and whose values have an effect");

    var values = new Dictionary<string, IrExpr>();
    foreach (var (key, value) in given)
      values[key] = this.Value(value, typedef.OwnField(key)!.Ir!.Type);

    var arguments = new List<IrExpr>();
    foreach (var field in typedef.Fields) {
      var type = field.Ir!.Type;
      if (values.TryGetValue(field.Key, out var value))
        arguments.Add(value);
      else if (field.Variable.Type.IsAbsent)
        arguments.Add(type.IsOptional ? None(type, true) : new IrNull(type));
      else
        throw this.Refuse(literal, JavaScriptFrontend.MixedKindsDescriptor, $"'{types.Text(literal)}' is no {typedef.Name}: it leaves out {field.Key}, which {typedef.Name} requires");
    }

    return new IrNew(IrType.Object(typedef.Ir), typedef.Creator!, arguments);
  }

  /// <summary>What a property of an object literal or of a pattern is that the subset does not take.</summary>
  private static string Describe(Node property, string where) => property switch {
    SpreadElement or RestElement => $"a spread in {where} (...)",
    Property { Computed: true } => $"a computed key in {where}",
    Property { Kind: PropertyKind.Get } => $"a getter in {where}",
    Property { Kind: PropertyKind.Set } => $"a setter in {where}",
    Property { Method: true } => $"a method in {where}",
    Property { Key: not Identifier } => $"a key that is no name in {where}",
    _ => $"a default value or a nested pattern in {where}"
  };

  /// <summary>A key of a record read: the field of the struct.</summary>
  private IrExpr FieldOf(MemberExpression member, RecordShape shape) {
    var target = this.Expression(member.Object);
    var key = ((Identifier)member.Property).Name;
    return target.Type.StructType!.Field(key) is { } field
      ? new IrFieldLoad(target, field)
      : throw this.Unsupported(member, $"the property {key}, which {shape} does not have");
  }

  /// <summary>
  /// A write to a property of a record, which would make the object a value that can change - and
  /// then two names of it could be told from two copies.
  /// </summary>
  private Refusal Written(MemberExpression member, RecordShape shape, Node node)
    => this.Unsupported(node, shape.TypeOf(((Identifier)member.Property).Name) is null
      ? $"a new property of an object literal ({types.Text(member)})"
      : $"an object literal written after it is built ({types.Text(member)})");

  /// <summary>
  /// <c>const { x, y } = p</c>: every name a local with the value of its key. The record is
  /// evaluated once - into a temporary unless it is a variable already - and every key is read from it.
  /// </summary>
  private void Destructure(VariableDeclarator declarator, ObjectPattern pattern, List<IrStmt> into) {
    var parts = new List<(string Key, Identifier Name)>();
    foreach (var property in pattern.Properties) {
      if (TypeInference.Plain(property) is not { Value: Identifier name } entry)
        throw this.Unsupported(property, Describe(property, "a destructuring declaration"));

      parts.Add((entry.Key, name));
    }

    var record = this.Evaluate(declarator.Init!);
    if (record.Type.Shape is not { } shape)
      throw this.Unsupported(declarator.Init!, $"a destructuring of {record.Type.Describe()}");

    var source = this.Once(record.Expr, into);
    foreach (var (key, name) in parts) {
      if (name.Name.Contains('$'))
        throw this.Unsupported(name, $"the name {name.Name}");

      if (this._model.Refused.TryGetValue(name, out var refused))
        throw this.Unsupported(name, refused);

      var field = source.Type.StructType!.Field(key) ?? throw this.Unsupported(name, $"the property {key}, which {shape} does not have");
      var variable = (Variable)this._model.Bindings[name];
      var local = new IrLocal(LocalName(variable), this.Storable(variable.Type, name));
      variable.Local = local;
      this._locals.Add(local);
      into.Add(new IrDeclare(local, this.To(new Typed(new IrFieldLoad(source, field), shape.TypeOf(key)!), local.Type, name)));
    }
  }

  /// <summary>
  /// <c>const [a, , b] = s</c> and <c>[a, b] = s</c> (#2524): every name a local - or a variable - with the element at its place,
  /// read as <c>s[i]</c> reads it, past the end too. The array is evaluated once, into a temporary unless it is a variable
  /// already. An array is all it takes apart: a string is taken apart by code points, which no
  /// element read gives.
  /// </summary>
  private void Destructure(ArrayPattern pattern, Expression source, List<IrStmt> into, bool declares) {
    foreach (var element in pattern.Elements)
      if (element is not (null or Identifier))
        throw this.Unsupported(element, element switch {
          AssignmentPattern => "a default in a destructuring",
          RestElement => "a rest element in a destructuring",
          _ => "a nested destructuring"
        });

    if (types.Of(source).Kind != JsKind.Array)
      throw this.Unsupported(source, $"a destructuring of {types.Of(source).Describe()}");

    // An array is evaluated once. [s, t] = s cannot assign the array itself: s would hold an array and its element. It is made as
    // the type its elements are read as: [b, a] of two lists is a list of them, never an array of the IR (#2758).
    var names = pattern.Elements.OfType<Identifier>().ToList();
    var held = new List<Node>();
    if (source is ArrayExpression literal && literal.Elements.Count >= pattern.Elements.Count && literal.Elements.All(item => item is not (null or SpreadElement))
      && types.Of(source).Element?.Ir is { } each) {
      // A literal needs no array: each element is evaluated in order into a temporary before any name is assigned, as JavaScript
      // makes the array first, so [a, b] = [b, a] swaps.
      for (var at = 0; at < literal.Elements.Count; ++at) {
        var value = this.Value(literal.Elements[at]!, each);
        var read = at < pattern.Elements.Count && pattern.Elements[at] is Identifier name ? this._model.Elements.GetValueOrDefault(name) : null;
        // An element no name takes is evaluated for its effects only.
        if (read is null && IrPurity.IsPure(value))
          continue;

        var temporary = new IrLocal($"$t{this._locals.Count}", each);
        this._locals.Add(temporary);
        into.Add(new IrDeclare(temporary, value));
        if (read is not null) {
          this._substitutes[read] = new IrLocalRef(temporary);
          held.Add(read);
        }
      }
    } else {
      this._substitutes[source] = this.Once(types.Of(source).Ir is { } made ? this.Value(source, made) : this.Expression(source), into);
      held.Add(source);
    }

    try {
      foreach (var name in names) {
        // A name the scoping rules refuse has no read of its own: its refusal comes first.
        if (declares) {
          this.Declared(name, this._model.Elements.GetValueOrDefault(name), into);
          continue;
        }

        if (this._model.Bindings.GetValueOrDefault(name) is not Variable { IsConstant: false } variable)
          throw this.Unsupported(name, this._model.Bindings.ContainsKey(name) ? $"an assignment to the constant {name.Name}" : $"an assignment to {name.Name}, which is not declared");

        var value = this.Value(this._model.Elements[name], Read(variable).Type);
        this._assigned = [.. this._assigned, variable];
        into.Add(Write(variable, value));
      }
    } finally {
      foreach (var node in held)
        this._substitutes.Remove(node);
    }
  }

  /// <summary>
  /// A record as the value of a struct of the same keys whose values have other types - a literal
  /// that holds an integer where the place holds a double: a new value of the place's struct, each
  /// value converted as a number is. The record is read once per key, so it has to be a new value
  /// or a variable.
  /// </summary>
  private IrExpr? Reshaped(Typed value, IrType type, Node node) {
    // A value of a shape whose keys the struct has, each, takes them; a key it lacks is undefined (#2385).
    if (value.Type.Shape is not { } shape || type.StructType is not { } target || !shape.Keys.All(key => target.Fields.Any(field => field.Name == key)))
      return null;

    var from = value.Expr.Type.StructType!;
    IrExpr Read(int index) => value.Expr is IrStructNew creation ? creation.Arguments[index] : new IrFieldLoad(value.Expr, from.Fields[index]);
    if (value.Expr is not (IrStructNew or IrLocalRef))
      return null;

    return new IrStructNew(type, [.. target.Fields.Select(field => shape.Keys.ToList().IndexOf(field.Name) is var index and >= 0
      ? this.To(new Typed(Read(index), shape.Types[index]), field.Type, node)
      : this.To(new Typed(AbsentValue, JsType.UndefinedValue), field.Type, node))]);
  }

  /// <summary>The structs the functions of a module use, in the order they were made: every type of a variable, a result or a node, and the fields of those.</summary>
  public IReadOnlyList<IrTypeDeclaration> Structs(IEnumerable<IrFunction> functions, Shapes shapes) {
    var used = new HashSet<IrStructType>(ReferenceEqualityComparer.Instance);
    void Use(IrType type) {
      if ((type.Element ?? type).StructType is { } declared && used.Add(declared))
        foreach (var field in declared.Fields)
          Use(field.Type);
    }

    foreach (var function in functions) {
      Use(function.ReturnType);
      foreach (var local in function.Parameters.Concat(function.Locals))
        Use(local.Type);

      foreach (var expression in IrTree.Nodes(function.Body))
        Use(expression.Type);
    }

    return [.. shapes.Declared.Where(used.Contains)];
  }

}
