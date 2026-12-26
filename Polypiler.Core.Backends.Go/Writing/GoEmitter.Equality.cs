using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The equality by value (#3614). Go's `==` compares two structs field by field, which is what the IR says of
  // every field but a floating-point one, whose NaN equals a NaN, an array, which is compared by identity and in
  // Go not at all, an optional, which is a pointer, and a record, which is one as well. A generated function
  // compares those. A record is held through a pointer, so two of them always go through a function, which
  // tests for nil.
  private sealed partial class Writer {

    /// <summary>The structs and records whose fields the module compares.</summary>
    private readonly HashSet<IrTypeDeclaration> _comparedFields = new(ReferenceEqualityComparer.Instance);

    /// <summary>Finds what the equality of a struct or a record compares by identity: arrays, and objects of a class that is no record.</summary>
    private void FindComparedFields(IrType type) {
      if (!(type.IsStruct || type.ClassType is { IsRecord: true }) || !this._comparedFields.Add(type.Declaration!))
        return;

      foreach (var field in type.Declaration!.Fields)
        this.FindCompared(field.Type, true);
    }

    /// <summary>Finds what the comparison of two values of a type compares by identity: themselves, or what they hold.</summary>
    private void FindCompared(IrType type, bool byEquals) {
      if (type.IsArray)
        this._comparedArrays.Add(type);

      var isIdentity = type.IsObject && !(byEquals && type.ClassType is { IsRecord: true });
      this._comparesObjects |= isIdentity;
      if (!isIdentity)
        this.FindComparedFields(type);
    }

    /// <summary>The equality of two structs, Go's <c>==</c> where it compares as the IR does, or of two records, which tests them for <c>nil</c> first.</summary>
    private GoExpr StructEquals(IrStructEquals equality) {
      if (equality is { Left: IrNull, Right: IrNull })
        return Name("true") with { Type = IrType.Bool };

      if (equality.Left is IrNull || equality.Right is IrNull)
        return this.Identity(equality.Left, equality.Right, "==");

      var type = equality.Left.Type;
      var operands = this.Operands(equality.Left, equality.Right);
      return type.IsStruct && this.IsComparable(type)
        ? new GoBinary(operands[0], "==", operands[1]) { Type = IrType.Bool }
        : new GoCall(Name(this.Equality(type)), operands) { Type = IrType.Bool };
    }

    /// <summary>Whether Go's <c>==</c> compares two values of the type of a field as the IR does.</summary>
    private bool IsComparable(IrType type) => type.IsStruct
      ? type.Declaration!.Fields.All(field => this.IsComparable(field.Type))
      : type.IsObject
        ? !this.MayBeRecord(type) && !IsError(type)
        : !(type.IsFloat || type.IsArray || type.IsOptional);

    /// <summary>The name of the generated equality of a struct or a record, made the first time it is needed.</summary>
    private string Equality(IrType type) {
      var declaration = type.Declaration!;
      if (this._equalities.TryGetValue(declaration, out var name))
        return name;

      var written = this._types[declaration];
      name = this.TakeHelper("plyEqual" + written);
      this._equalities[declaration] = name;
      var (a, b) = (Name("a"), Name("b"));
      var tests = new List<GoExpr>();
      if (type.IsObject) {
        // The IR says nothing of an object of a derived class, nor whether the fields of the base count.
        if (type.ClassType!.Base is not null || this._bases.Contains(declaration))
          this.Inexpressible($"StructEquals of {type}, a record in a hierarchy,");

        tests.AddRange([Differs(a, Name("nil")), Differs(b, Name("nil"))]);
      }

      if (type.IsObject && type.Declaration!.Fields.All(field => this.IsComparable(field.Type)))
        tests.Add(Same(new GoStar(a), new GoStar(b)));
      else
        tests.AddRange(type.Declaration!.Fields.Select(field => this.FieldEquals(field, new GoSelector(a, this._fields[field]), new GoSelector(b, this._fields[field]))));

      var equal = tests.Aggregate((all, test) => new GoBinary(all, "&&", test));
      this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["a", "b"], this.TypeOf(type))], [new GoField([], Name("bool"))]),
        new GoBlock([new GoReturn([type.IsObject ? new GoBinary(Same(a, b), "||", equal) : equal])])) { IsHelper = true });
      return name;
    }

    /// <summary>The comparison of one field of two structs.</summary>
    private GoExpr FieldEquals(IrField field, GoExpr left, GoExpr right)
      => this.ValueEquals(field.Type, left, right) ?? this.Inexpressible($"StructEquals of the field '{field.Name}' of the type {field.Type}");

    /// <summary>The equality of two values, each written as often as it takes: names, or fields of names; <see langword="null"/> for a type that has none in Go.</summary>
    private GoExpr? ValueEquals(IrType type, GoExpr left, GoExpr right) {
      if (this.IsComparable(type))
        return Same(left, right);

      if (type.IsFloat)
        return SameNumber(left, right);

      if (type.IsArray)
        return Call(Name(this.ArrayIdentityOf(type)), left, right);

      if (type is { IsOptional: true, Underlying: { } held } && IsScalar(held)) {
        var (some, other) = (new GoStar(left), new GoStar(right));
        return SameOptional(Same(left, right), left, right, held.IsFloat ? SameNumber(some, other) : Same(some, other));
      }

      return type.IsStruct || type.ClassType is { IsRecord: true } ? Call(Name(this.Equality(type)), left, right) : null;
    }

    /// <summary>Every field of a struct and of the structs it holds, depth first.</summary>
    private static IEnumerable<IrField> Fields(IrStructType structure)
      => structure.Fields.SelectMany(field => field.Type.Declaration is IrStructType inner ? Fields(inner).Prepend(field) : [field]);

    private static GoBinary Same(GoExpr left, GoExpr right) => new(left, "==", right);

    private static GoBinary Differs(GoExpr left, GoExpr right) => new(left, "!=", right);

    /// <summary>The equality of two optional values, which are pointers: what tells that without reading them, or two values that are equal.</summary>
    private static GoBinary SameOptional(GoExpr alike, GoExpr left, GoExpr right, GoExpr values)
      => new(alike, "||", new GoBinary(new GoBinary(Differs(left, Name("nil")), "&&", Differs(right, Name("nil"))), "&&", values));

    /// <summary>The equality of two floating-point numbers, where a NaN equals a NaN and the zeros are one.</summary>
    private static GoBinary SameNumber(GoExpr left, GoExpr right) => new(Same(left, right), "||", new GoBinary(Differs(left, left), "&&", Differs(right, right)));

  }

}
