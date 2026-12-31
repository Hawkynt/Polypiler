using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

internal sealed partial class Lowering {

  /// <summary>The functions that set the kind a field of Arrays and typed arrays holds on a new object, by its type, the field and whether the kind is given first.</summary>
  private readonly Dictionary<(IrType Type, IrField Kind, bool First), string> _kinds = [];

  /// <summary>
  /// The kind of a value stored into a field that carries it (#2792): <see langword="true"/> for an Array, <see langword="false"/>
  /// for a typed array and for a value that is no array, the kind a field that carries it holds for its value. Anything else is
  /// refused by name, as nothing else says which kind it is.
  /// </summary>
  private IrExpr Kind(Node value, ClassField field) {
    var type = types.Of(value);
    if (type.Kind != JsKind.Array)
      return new IrConst(IrType.Bool, 0);

    if (!type.IsMixed && !type.IsAbsent)
      return new IrConst(IrType.Bool, type.IsPlain ? 1 : 0);

    if (type.IsMixed && value is MemberExpression { Object: Identifier or ThisExpression } read && KindTags.FieldOf(types, read) is { Kind: { } kind })
      return new IrFieldLoad(this.Expression(read.Object), kind);

    // A choice is of the kind of the side it takes, test.expected !== undefined ? test.expected : [], where testing again changes nothing (#2850).
    if (value is ConditionalExpression choice && this.Pure(choice.Test))
      return new IrConditional(this.Condition(choice.Test), this.Kind(choice.Consequent, field), this.Kind(choice.Alternate, field));

    // A constant is of the kind of its initializer, where nothing between them can change what the initializer reads (#2850).
    if (value is Identifier && this._model.Bindings.GetValueOrDefault(value) is Variable { IsConstant: true } local && this.Unchanged(local, value) is { } initializer)
      return this.Kind(initializer, field);

    throw this.Untold(value, field);
  }

  private Refusal Untold(Node value, ClassField field)
    => this.Unsupported(value, $"a value stored into {field.Key}, which Array.isArray tests, that may be an Array or a typed array or absent");

  /// <summary>
  /// The initializer of a constant, where it reads nothing but names and their members and nothing evaluated between it and
  /// <paramref name="use"/> can change those: the statements between, in one block, only declare variables of such values, and so
  /// does what the statement of the use evaluates before it; <see langword="null"/> otherwise.
  /// </summary>
  private Expression? Unchanged(Variable local, Node use) {
    var body = this._model.Candidate.Function.Body;
    var block = Nodes(body).OfType<BlockStatement>().FirstOrDefault(block => block.Body.Any(statement => statement is VariableDeclaration declaration
      && declaration.Declarations.Any(declarator => declarator.Id == local.Declaration)));
    if (block is null)
      return null;

    var at = block.Body.ToList().FindIndex(statement => statement is VariableDeclaration declaration && declaration.Declarations.Any(declarator => declarator.Id == local.Declaration));
    var declared = ((VariableDeclaration)block.Body[at]).Declarations.SkipWhile(declarator => declarator.Id != local.Declaration).ToList();
    if (declared[0].Init is not { } initializer || !this.Pure(initializer))
      return null;

    foreach (var node in declared.Skip(1).Concat<Node>(block.Body.Skip(at + 1))) {
      if (Contains(node, inner => inner == use))
        return this.Reaches(node, use) ? initializer : null;
      if (!this.Quiet(node))
        return null;
    }

    return null;
  }

  /// <summary>
  /// Whether all that a node evaluates before a use inside it is <see cref="Quiet"/>. A loop, which comes back to the use, and a
  /// function, which runs at another time, are not entered.
  /// </summary>
  private bool Reaches(Node node, Node use) {
    if (node == use)
      return true;

    if (node is IfStatement choice && !Contains(choice.Test, inner => inner == use))
      return this.Pure(choice.Test) && this.Reaches(Contains(choice.Consequent, inner => inner == use) ? choice.Consequent : choice.Alternate!, use);

    if (node is not (VariableDeclaration or VariableDeclarator or ExpressionStatement or ReturnStatement or BlockStatement or IfStatement
        or NewExpression or CallExpression or ConditionalExpression or AssignmentExpression { Operator: Operator.Assignment }))
      return false;

    foreach (var child in node.ChildNodes) {
      if (Contains(child, inner => inner == use))
        return this.Reaches(child, use);
      if (!this.Quiet(child))
        return false;
    }

    return false;
  }

  /// <summary>Whether a node changes nothing another expression reads: a <see cref="Pure"/> one, or the declaration of new variables of such values.</summary>
  private bool Quiet(Node node) => node switch {
    VariableDeclaration { Kind: not VariableDeclarationKind.Var } declaration => declaration.Declarations.All(this.Quiet),
    VariableDeclarator { Id: Identifier } declarator => declarator.Init is null || this.Pure(declarator.Init),
    _ => this.Pure(node)
  };

  /// <summary>
  /// Whether reading an expression again gives what it gave: literals, names and members of them that are no getter, and operators
  /// of those.
  /// </summary>
  private bool Pure(Node node) => node switch {
    Acornima.Ast.Literal or Identifier or ThisExpression or TemplateElement => true,
    ArrayExpression array => array.Elements.All(element => element is null || this.Pure(element)),
    MemberExpression { Optional: false } member => this.Pure(member.Object) && (!member.Computed || member.Property is Acornima.Ast.Literal or Identifier) && types.Names.StaticGetter(member) is null
      && !(Binder.KeyOf(member) is { } key && types.Of(member.Object).Class is { } owner && owner.Lineage.Concat(types.Classes.Values.Where(type => type.Lineage.Contains(owner)))
        .Any(type => type.Member(MemberKind.Getter, key) is not null)),
    BinaryExpression binary => this.Pure(binary.Left) && this.Pure(binary.Right),
    UnaryExpression { Operator: not Operator.Delete } unary and not UpdateExpression => this.Pure(unary.Argument),
    ConditionalExpression choice => this.Pure(choice.Test) && this.Pure(choice.Consequent) && this.Pure(choice.Alternate),
    TemplateLiteral template => template.Expressions.All(this.Pure),
    _ => false
  };

  /// <summary>The nodes of a tree, in no particular order.</summary>
  private static IEnumerable<Node> Nodes(Node root) {
    var pending = new Stack<Node>([root]);
    while (pending.TryPop(out var node)) {
      yield return node;
      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }
  }

  /// <summary>
  /// A new object with the kinds set that its constructor takes from its arguments (#2792): the value of each such argument of the
  /// <c>new</c> says which kind its field holds. An argument left out is <c>undefined</c>, which is no Array. The kind of a choice
  /// tests again what the argument tests, so it is evaluated before the object is made, whose constructor may change that (#2850).
  /// </summary>
  private IrExpr Kinded(IrExpr made, ClassModel created, IReadOnlyList<Node> arguments) {
    foreach (var (field, index) in types.Kinds.SourcesOf(created.Initial))
      if (field.Kind is { } kind && index < arguments.Count)
        made = this.Kinded(made, kind, arguments[index], field, arguments.Take(index));

    return made;
  }

  /// <summary>An object with the kind of a value given to it, which is evaluated after the values <paramref name="before"/> it.</summary>
  private IrExpr Kinded(IrExpr made, IrField kind, Node value, ClassField field, IEnumerable<Node> before) {
    var tag = this.Kind(value, field);
    if (tag is IrConst or IrFieldLoad && value is not Identifier)
      return this.Kinded(made, kind, tag, false);

    return before.All(this.Pure) ? this.Kinded(made, kind, tag, tag is not IrConst) : throw this.Untold(value, field);
  }

  /// <summary>An object with the field that says the kind of a field's value set to a kind, after it is made; the kind is evaluated before the object is made where <paramref name="first"/> is set.</summary>
  private IrExpr Kinded(IrExpr made, IrField kind, IrExpr tag, bool first) {
    var type = made.Type;
    if (!this._kinds.TryGetValue((type, kind, first), out var name)) {
      name = $"$kind{this._kinds.Count}";
      this._kinds[(type, kind, first)] = name;
      var (target, given) = (new IrLocal("o", type), new IrLocal("isArray", IrType.Bool));
      this.Callbacks.Add(new IrFunction(name, false, type, first ? [given, target] : [target, given], [], new IrBlock([
        new IrFieldStore(new IrLocalRef(target), kind, new IrLocalRef(given)),
        new IrReturn(new IrLocalRef(target))
      ])));
    }

    return new IrCall(name, type, first ? [tag, made] : [made, tag]);
  }

  /// <summary>A literal of a class made for its keys with the kind set of each key of it that a tagged field holds (#2792).</summary>
  private IrExpr KindedRecord(IrExpr made, ObjectExpression literal, ClassModel record) {
    var before = new List<Node>();
    foreach (var (key, value) in literal.Properties.Select(TypeInference.Plain).OfType<(string Key, Node Value)>()) {
      if (record.Field(key) is { Kind: { } kind } field)
        made = this.Kinded(made, kind, value, field, before);
      before.Add(value);
    }

    return made;
  }

}
