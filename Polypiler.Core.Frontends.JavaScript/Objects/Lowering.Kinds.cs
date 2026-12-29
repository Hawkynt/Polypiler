using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

internal sealed partial class Lowering {

  /// <summary>The functions that set the kind a field of Arrays and typed arrays holds on a new object, by its type and the field.</summary>
  private readonly Dictionary<(IrType Type, IrField Kind), string> _kinds = [];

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

    throw this.Unsupported(value, $"a value stored into {field.Key}, which Array.isArray tests, that may be an Array or a typed array or absent");
  }

  /// <summary>
  /// The initializer of a constant, where it reads nothing but names and their members and the statements between it and the
  /// statement of <paramref name="use"/>, in one block, only declare constants of such values; <see langword="null"/> otherwise.
  /// </summary>
  private Expression? Unchanged(Variable local, Node use) {
    var body = this._model.Candidate.Function.Body;
    var block = Nodes(body).OfType<BlockStatement>().FirstOrDefault(block => block.Body.Any(statement => statement is VariableDeclaration declaration
      && declaration.Declarations.Any(declarator => declarator.Id == local.Declaration)));
    if (block is null)
      return null;

    var at = block.Body.ToList().FindIndex(statement => statement is VariableDeclaration declaration && declaration.Declarations.Any(declarator => declarator.Id == local.Declaration));
    var declared = (VariableDeclaration)block.Body[at];
    if (declared.Declarations.First(declarator => declarator.Id == local.Declaration).Init is not { } initializer || !this.Pure(initializer))
      return null;

    foreach (var statement in block.Body.Skip(at + 1)) {
      if (Contains(statement, node => node == use))
        return initializer;
      if (statement is not VariableDeclaration { Kind: VariableDeclarationKind.Const } between || !between.Declarations.All(declarator => declarator.Init is null || this.Pure(declarator.Init)))
        return null;
    }

    return null;
  }

  /// <summary>
  /// Whether reading an expression again gives what it gave: literals, names and members of them that are no getter, and operators
  /// of those.
  /// </summary>
  private bool Pure(Node node) => node switch {
    Acornima.Ast.Literal or Identifier or ThisExpression or TemplateElement => true,
    ArrayExpression { Elements.Count: 0 } => true,
    MemberExpression { Optional: false } member => this.Pure(member.Object) && (!member.Computed || member.Property is Acornima.Ast.Literal or Identifier)
      && !(Binder.KeyOf(member) is { } key && types.Of(member.Object).Class is { } owner && owner.Lineage.Concat(types.Classes.Values.Where(type => type.Lineage.Contains(owner)))
        .Any(type => type.Member(MemberKind.Getter, key) is not null)),
    BinaryExpression binary => this.Pure(binary.Left) && this.Pure(binary.Right),
    UnaryExpression { Operator: not Operator.Delete } unary => this.Pure(unary.Argument),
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
  /// <c>new</c> says which kind its field holds. An argument left out is <c>undefined</c>, which is no Array.
  /// </summary>
  private IrExpr Kinded(IrExpr made, ClassModel created, IReadOnlyList<Node> arguments) {
    foreach (var (field, index) in types.Kinds.SourcesOf(created.Initial))
      if (field.Kind is { } kind && index < arguments.Count)
        made = this.Kinded(made, kind, this.Kind(arguments[index], field));

    return made;
  }

  /// <summary>An object with the field that says the kind of a field's value set to a kind, after it is made.</summary>
  private IrExpr Kinded(IrExpr made, IrField kind, IrExpr tag) {
    var type = made.Type;
    if (!this._kinds.TryGetValue((type, kind), out var name)) {
      name = $"$kind{this._kinds.Count}";
      this._kinds[(type, kind)] = name;
      var (target, given) = (new IrLocal("o", type), new IrLocal("isArray", IrType.Bool));
      this.Callbacks.Add(new IrFunction(name, false, type, [target, given], [], new IrBlock([
        new IrFieldStore(new IrLocalRef(target), kind, new IrLocalRef(given)),
        new IrReturn(new IrLocalRef(target))
      ])));
    }

    return new IrCall(name, type, [made, tag]);
  }

  /// <summary>A literal of a class made for its keys with the kind set of each key of it that a tagged field holds (#2792).</summary>
  private IrExpr KindedRecord(IrExpr made, ObjectExpression literal, ClassModel record) {
    foreach (var (key, value) in literal.Properties.Select(TypeInference.Plain).OfType<(string Key, Node Value)>())
      if (record.Field(key) is { Kind: { } kind } field)
        made = this.Kinded(made, kind, this.Kind(value, field));

    return made;
  }

}
