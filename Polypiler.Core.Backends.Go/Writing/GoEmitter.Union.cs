using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  /// <summary>The text of the panic of an untested payload of another member of a union of scalars, the IR's <c>InvalidCast</c>.</summary>
  public const string InvalidCast = "invalid cast";

  private sealed partial class Writer {

    /// <summary>The Go name of every union type the module uses, in the order of first use.</summary>
    private readonly Dictionary<IrUnionType, string> _unions = [];

    /// <summary>The Go types of the members of every union written as an interface.</summary>
    private readonly Dictionary<IrUnionType, string[]> _unionMembers = [];

    /// <summary>The unions whose equality a generated function writes, by the name of the function.</summary>
    private readonly Dictionary<IrUnionType, string> _unionEqualities = [];

    /// <summary>
    /// Whether a union is written as a struct of its tag and one field per member: every member is a
    /// number or a truth value, so the struct is small, copied as a value and compared by Go's <c>==</c>
    /// as the IR compares the union. Any other union is an interface.
    /// </summary>
    private static bool IsTaggedStruct(IrUnionType union) => union.Members.All(IsScalar);

    /// <summary>A number of fixed width or a truth value.</summary>
    private static bool IsScalar(IrType type) => (type.IsNumeric && !type.IsBigInt) || type.Representation == IrType.Bool;

    /// <summary>Names every union the module uses, in the order of first use: the members' names joined by <c>Or</c>.</summary>
    private void NameUnions(IrModule module) {
      IEnumerable<IrType> Types(IrFunction function) => function.Parameters.Concat(function.Locals).Select(local => local.Type).Append(function.ReturnType)
        .Concat(IrTree.Nodes(function.Body).OfType<IrExpr>().Select(expression => expression.Type));

      var types = module.Globals.Select(global => global.Type).Concat(module.Functions.SelectMany(Types));
      foreach (var union in types.Select(type => type.UnionType).OfType<IrUnionType>())
        if (!this._unions.ContainsKey(union)) {
          var name = this.Take(string.Join("Or", union.Members.Select(ReadableName)));
          this._unions[union] = name;
          if (!IsTaggedStruct(union))
            this._unionMembers[union] = [.. union.Members.Select(member => this.Take(name + ReadableName(member)))];
        }
    }

    /// <summary>The name of a member type in the name of a union: <c>Int32</c>, <c>String</c>, <c>OptionalInt32</c>, the name of a struct or class.</summary>
    private static string ReadableName(IrType type) => type switch {
      { IsOptional: true, Underlying: { } held } => "Optional" + ReadableName(held),
      { Declaration: { } declaration } => GoNaming.Mixed(declaration.Name, true),
      { IsString: true } => "String",
      { Kind: IrTypeKind.Bool } => "Bool",
      { IsBigInt: true } => "BigInt",
      { IsArray: true, Element: { } element } => "ArrayOf" + ReadableName(element),
      { IsList: true, Element: { } element } => "ListOf" + ReadableName(element),
      { Kind: IrTypeKind.Map } => $"MapOf{ReadableName(type.Key!)}To{ReadableName(type.Element!)}",
      { Kind: IrTypeKind.Set } => "SetOf" + ReadableName(type.Element!),
      { IsNumeric: true } => GoNaming.Mixed(GoHelpers.GoName(type), true),
      // A type Go may not have, a variant (#4230): its kind, so that the refusal of the type names it.
      _ => type.Kind.ToString()
    };

    /// <summary>The type of a member of a union written as an interface: the union's name and the member's, <c>Int32OrStringString</c>.</summary>
    private string MemberType(IrUnionType union, int member) => this._unionMembers[union][member];

    /// <summary>The unexported method of the interface of a union, which marks its members' types and returns the tag: <c>int32OrStringTag</c>.</summary>
    private string TagMethod(IrUnionType union) => GoNaming.Mixed(this._unions[union], false) + "Tag";

    /// <summary>
    /// The declarations of every union: a struct <c>{Tag uint8; Value0 …; Value1 …}</c> with a checked
    /// accessor <c>As&lt;i&gt;</c> per member for a union of scalars; otherwise an interface with the
    /// unexported method that gives the tag, and per member a struct <c>{Value T}</c> that has it.
    /// </summary>
    private IEnumerable<GoDecl> UnionDeclarations() {
      this._function = "";
      foreach (var (union, name) in this._unions) {
        this._function = name;
        if (IsTaggedStruct(union)) {
          var fields = union.Members.Select((member, index) => new GoField([$"Value{index}"], this.TypeOf(member))).Prepend(new GoField(["Tag"], Name("uint8")));
          yield return new GoTypeDecl(name, new GoStructType([.. fields])) {
            Leading = new(1, [$"{name} is a closed union of {string.Join(", ", union.Members)}: the member Tag names holds its value."])
          };
          for (var index = 0; index < union.Members.Count; ++index) {
            var value = new GoSelector(Name("u"), $"Value{index}");
            var wrong = new GoBinary(new GoSelector(Name("u"), "Tag"), "!=", new GoInt(index));
            yield return new GoFuncDecl($"As{index}", new GoFuncType([], [new GoField([], this.TypeOf(union.Members[index]))]), new GoBlock([
              new GoIf(null, wrong, new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(InvalidCast)))]), null),
              new GoReturn([value])
            ])) { Receiver = new GoField(["u"], Name(name)) };
          }

          continue;
        }

        var tag = this.TagMethod(union);
        yield return new GoTypeDecl(name, new GoInterfaceType([new GoField([tag], new GoFuncType([], [new GoField([], Name("int32"))]))])) {
          Leading = new(1, [$"{name} is a closed union of {string.Join(", ", union.Members)}, one type per member."])
        };
        for (var index = 0; index < union.Members.Count; ++index) {
          var member = this.MemberType(union, index);
          yield return new GoTypeDecl(member, new GoStructType([new GoField(["Value"], this.TypeOf(union.Members[index]))]));
          yield return new GoFuncDecl(tag, new GoFuncType([], [new GoField([], Name("int32"))]), new GoBlock([new GoReturn([new GoInt(index)])])) {
            Receiver = new GoField([], Name(member))
          };
        }
      }

      this._function = "";
    }

    /// <summary>The Go type of a union: its struct or its interface.</summary>
    private GoExpr UnionTypeOf(IrUnionType union) {
      if (this._unions.TryGetValue(union, out var name))
        return Name(name);

      this.Refuse(TypeUnsupportedDescriptor, $"type '{IrType.Union([.. union.Members])}' has no Go representation in profile '{profile.Name}'");
      return Name("any");
    }

    /// <summary>The nodes of the closed tagged unions; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Union(IrExpr expression) {
      switch (expression) {
        case IrUnionOf made: {
          var union = made.Union.UnionType!;
          var value = this.Expression(this.As(made.Value, union.Members[made.Member]));
          if (IsTaggedStruct(union))
            return new GoComposite(Name(this._unions[union]), [new GoKeyValue(Name("Tag"), new GoInt(made.Member)), new GoKeyValue(Name($"Value{made.Member}"), value)]) { Type = made.Type };

          return new GoComposite(Name(this.MemberType(union, made.Member)), [new GoKeyValue(Name("Value"), value)]) { Type = made.Type };
        }
        case IrUnionTagOf tag: {
          var union = tag.Value.Type.UnionType!;
          var value = this.UnionOperand(tag.Value);
          return IsTaggedStruct(union)
            ? this.Conversion(IrType.I32, new GoSelector(value, "Tag"))
            : new GoCall(new GoSelector(value, this.TagMethod(union)), []) { Type = IrType.I32 };
        }
        case IrUnionValue read: {
          var union = read.Value.Type.UnionType!;
          var value = this.UnionOperand(read.Value);
          if (!IsTaggedStruct(union))
            return new GoSelector(new GoTypeAssert(value, Name(this.MemberType(union, read.Member))), "Value") { Type = read.Type };

          return read.IsTested
            ? new GoSelector(value, $"Value{read.Member}") { Type = read.Type }
            : new GoCall(new GoSelector(value, $"As{read.Member}"), []) { Type = read.Type };
        }
        default:
          return null;
      }
    }

    /// <summary>A union as the operand of a tag read, a type assertion or a comparison: a value made in place is converted to the interface first, which a type assertion needs.</summary>
    private GoExpr UnionOperand(IrExpr union) {
      var value = this.Expression(union);
      return union is IrUnionOf && !IsTaggedStruct(union.Type.UnionType!) ? this.Conversion(union.Type, value) : value;
    }

    /// <summary>
    /// <c>==</c> and <c>!=</c> of two unions: Go's own where it compares as the IR does - a struct of
    /// scalars, an interface whose members' values Go compares by value or identity - a generated function
    /// where a member is an optional number, truth value or string, whose pointer Go would compare; a union
    /// with a struct member is refused, as every backend refuses it, and so is one of a member Go cannot compare.
    /// </summary>
    private GoExpr UnionEquality(IrBinary binary) {
      var union = binary.Left.Type.UnionType!;
      if (union.Members.Any(member => member.IsStruct || (member.IsOptional && member.Underlying is { } held && !(held.IsString || held.IsObject || IsScalar(held)))))
        return this.Inexpressible($"== of {binary.Left.Type}");

      var (left, right) = (this.UnionOperand(binary.Left), this.UnionOperand(binary.Right));
      GoExpr equal = union.Members.Any(NeedsDereference)
        ? new GoCall(Name(this.UnionEqualityOf(union)), [left, right]) { Type = IrType.Bool }
        : new GoBinary(left, "==", right) { Type = IrType.Bool };
      return binary.Op == IrBinaryOp.Equal ? equal : equal is GoBinary comparison ? comparison with { Op = "!=" } : new GoUnary("!", equal) { Type = IrType.Bool };
    }

    /// <summary>Whether a member is held through a pointer that two equal values do not share: an optional number, truth value or string.</summary>
    private static bool NeedsDereference(IrType member) => member.IsOptional && member.Underlying is { } held && (held.IsString || IsScalar(held));

    /// <summary>
    /// The generated equality of a union with an optional member held through a pointer: the tags first,
    /// then, for such a member, both none or both a value and the values equal, else Go's <c>==</c>.
    /// </summary>
    private string UnionEqualityOf(IrUnionType union) {
      if (this._unionEqualities.TryGetValue(union, out var name))
        return name;

      name = this.TakeHelper("plyEqual" + this._unions[union]);
      this._unionEqualities[union] = name;
      var tag = this.TagMethod(union);
      var body = new List<GoStmt> {
        new GoIf(null, new GoBinary(Call(new GoSelector(Name("a"), tag)), "!=", Call(new GoSelector(Name("b"), tag))), new GoBlock([new GoReturn([Name("false")])]), null)
      };
      for (var index = 0; index < union.Members.Count; ++index) {
        if (!NeedsDereference(union.Members[index]))
          continue;

        var member = Name(this.MemberType(union, index));
        var (x, y) = (Name("x"), Name("y"));
        var none = new GoBinary(new GoBinary(x, "==", Name("nil")), "&&", new GoBinary(y, "==", Name("nil")));
        var some = new GoBinary(new GoBinary(new GoBinary(x, "!=", Name("nil")), "&&", new GoBinary(y, "!=", Name("nil"))), "&&", new GoBinary(new GoStar(x), "==", new GoStar(y)));
        body.Add(new GoIf(null, new GoBinary(Call(new GoSelector(Name("a"), tag)), "==", new GoInt(index)), new GoBlock([
          new GoAssign([x, y], ":=", [new GoSelector(new GoTypeAssert(Name("a"), member), "Value"), new GoSelector(new GoTypeAssert(Name("b"), member), "Value")]),
          new GoReturn([new GoBinary(none, "||", some)])
        ]), null));
      }

      body.Add(new GoReturn([new GoBinary(Name("a"), "==", Name("b"))]));
      var type = Name(this._unions[union]);
      this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["a", "b"], type)], [new GoField([], Name("bool"))]), new GoBlock(body)) { IsHelper = true });
      return name;
    }

  }

}
