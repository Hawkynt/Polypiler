using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The dynamic type of the IR (#4392) is `any`: a value holds its payload as Go writes the type of it, and a type
  // switch tells the kind. Go has no type of its own for a value known to be missing, JavaScript's undefined, a
  // currency, a date and a decimal, so the package has one of each its module uses, exported, as a caller makes and
  // reads the values. An object is held as the pointer to its own class, as in an interface, and a reference that names
  // none as a nil *struct{}: a nil `any` is the value nothing was given to.
  private sealed partial class Writer {

    /// <summary>The text of the panic where Go cannot tell whether two functions are one.</summary>
    private const string UndecidedFunctions = "identity of two functions";

    /// <summary>The kinds Go has no type for, in the order the package declares them.</summary>
    private static readonly (IrVariantTag Kind, string Name, string Meaning)[] _ownKinds = [
      (IrVariantTag.Null, "Null", "is a value known to be missing."),
      (IrVariantTag.Undefined, "Undefined", "is the undefined of JavaScript, which is no Null."),
      (IrVariantTag.Currency, "Currency", "is an amount of money in ten thousandths."),
      (IrVariantTag.Date, "Date", "is a point in time as the days since 1899-12-30."),
      (IrVariantTag.Decimal, "Decimal", "is a decimal number as .NET lays it out: the low, middle and high word of its coefficient, then its scale in bits 16 to 23 and its sign in bit 31.")
    ];

    /// <summary>The kinds every package with such values knows: those Go has a type for that needs no other declaration.</summary>
    private static readonly IrVariantTag[] _plainKinds = [IrVariantTag.I16, IrVariantTag.I32, IrVariantTag.F32, IrVariantTag.F64, IrVariantTag.String, IrVariantTag.Bool, IrVariantTag.U8, IrVariantTag.I64, IrVariantTag.U64];

    /// <summary>The kinds the module makes, reads or compares the kind of a value with.</summary>
    private readonly HashSet<IrVariantTag> _kinds = [];

    /// <summary>Whether the module makes a function a value of the dynamic type.</summary>
    private bool _boxesFunctions;

    /// <summary>The names of the types the package declares for kinds.</summary>
    private readonly Dictionary<IrVariantTag, string> _kindTypes = [];

    /// <summary>The names of the generated functions of the dynamic type, by what they do.</summary>
    private readonly Dictionary<string, string> _variantHelpers = new(StringComparer.Ordinal);

    /// <summary>Whether a type is the reference to an object of any class, the payload of an object the dynamic type holds.</summary>
    private static bool IsRoot(IrType type) => ReferenceEquals(type.Declaration, IrVariants.RootObject);

    /// <summary>Finds the kinds of values the module uses.</summary>
    private void FindKinds(IrModule module) {
      foreach (var body in module.Functions.Select(function => function.Body).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().Select(value => new IrBlock([new IrExprStmt(value)])))) {
        var statements = StatementsWithLambdas(body).ToList();
        var tags = statements.Select(statement => statement switch {
          IrDeclare { Initializer: IrVariantTagOf } declaration => declaration.Local,
          IrAssign { Value: IrVariantTagOf } assignment => assignment.Local,
          _ => null
        }).OfType<IrLocal>().ToHashSet();
        bool IsKind(IrExpr value) => value is IrVariantTagOf || (value is IrLocalRef { Local: var local } && tags.Contains(local));
        foreach (var node in IrTree.Nodes(body))
          switch (node) {
            case IrVariantOf made:
              this._kinds.Add(made.Tag);
              this._boxesFunctions |= made.Tag == IrVariantTag.Function;
              break;
            case IrVariantValue read:
              this._kinds.Add(read.Tag);
              break;
            case IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: var left, Right: IrConst number } when IsKind(left):
              this._kinds.Add((IrVariantTag)number.Value);
              break;
          }

        foreach (var choice in statements.OfType<IrSwitch>().Where(choice => IsKind(choice.Value)))
          this._kinds.UnionWith(choice.Sections.SelectMany(section => section.Labels).Select(label => (IrVariantTag)label));
      }
    }

    /// <summary>Names the types of the kinds Go has none for.</summary>
    private void NameKinds() {
      foreach (var (kind, name, _) in _ownKinds)
        if (this._kinds.Contains(kind))
          this._kindTypes[kind] = this.Take(name);
    }

    /// <summary>The declarations of the types of the kinds: <c>type Null struct{}</c>, <c>type Date float64</c>.</summary>
    private IEnumerable<GoDecl> KindDeclarations() {
      foreach (var (kind, _, meaning) in _ownKinds)
        if (this._kindTypes.TryGetValue(kind, out var name))
          yield return new GoTypeDecl(name, IrVariants.PayloadType(kind) is { } payload ? this.TypeOf(payload) : _nothing) { Leading = new(1, [$"{name} {meaning}"]) };
    }

    /// <summary>The nodes of the dynamic type; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Variant(IrExpr expression) {
      switch (expression) {
        case IrVariantOf { Tag: IrVariantTag.Empty }:
          return Name("nil") with { Type = expression.Type };
        case IrVariantOf { Value: null } made:
          return new GoComposite(Name(this._kindTypes[made.Tag]), []) { Type = made.Type };
        case IrVariantOf { Tag: IrVariantTag.Object, Value: { } reference }:
          return this.Boxed(reference) with { Type = expression.Type };
        case IrVariantOf { Tag: IrVariantTag.String, Value: { } text } when this.MayBeNull(text):
          return new GoCall(Name(this.VariantHelper("plyTextAsAny", TextAsAny)), [this.Expression(this.Nullable(text))]) { Type = expression.Type };
        case IrVariantOf made: {
          var payload = IrVariants.PayloadType(made.Tag)!;
          var value = this.Typed(this.Expression(this.As(made.Value!, payload)), payload);
          // The type Go gives the value is what tells its kind, so a nil says which it is of.
          return this._kindTypes.TryGetValue(made.Tag, out var own) ? new GoCall(Name(own), [value]) { Type = made.Type }
            : value is GoIdent { Name: "nil" } ? new GoCall(this.TypeOf(payload), [value]) { Type = made.Type }
            : value with { Type = made.Type };
        }
        case IrVariantTagOf tag:
          return new GoCall(Name(this.VariantHelper("plyVariantTag", this.TagFunction)), [this.Expression(tag.Value)]) { Type = IrType.I32 };
        case IrVariantValue { Tag: IrVariantTag.Object } read:
          return new GoCall(Name(this.VariantHelper("plyObject", this.ObjectFunction)), [this.Expression(read.Value)]) { Type = read.Type };
        case IrVariantValue { Tag: IrVariantTag.String } read when this._nulls.HoldsNullTexts:
          return new GoCall(Name(this.VariantHelper("plyText", TextOfAny)), [this.Expression(read.Value)]) { Type = _nullableString };
        case IrVariantValue read: {
          var value = this.Expression(read.Value);
          // What is made in place has the type of its payload, and only an interface can be asked for another.
          var held = Held(read.Value) is IrVariantOf ? new GoCall(Name("any"), [value]) : value;
          return this._kindTypes.TryGetValue(read.Tag, out var own)
            ? new GoCall(this.TypeOf(read.Type), [new GoTypeAssert(held, Name(own))]) { Type = read.Type }
            : new GoTypeAssert(held, this.TypeOf(read.Type)) { Type = read.Type };
        }
        default:
          return null;
      }
    }

    /// <summary>What an expression gives in the end, behind the statements in front of it.</summary>
    private static IrExpr Held(IrExpr value) => value is IrBlockValue block ? Held(block.Value) : value;

    /// <summary>A reference to an object as a value of the dynamic type, which is an object also where the reference names none.</summary>
    private GoExpr Boxed(IrExpr reference) {
      if (reference is IrNull)
        return NoObject();

      var written = this.AsRoot(reference);
      return this.IsObject(reference) ? written : new GoCall(Name(this.VariantHelper("plyBoxed", name => new GoFuncDecl(name, new GoFuncType([new GoField(["o"], Name("any"))], [new GoField([], Name("any"))]), new GoBlock([
        new GoIf(null, new GoBinary(Name("o"), "==", Name("nil")), new GoBlock([new GoReturn([NoObject()])]), null),
        new GoReturn([Name("o")])
      ])))), [written]);
    }

    /// <summary>A text that may be <c>null</c> as a value, which is a text also then: a <c>*string</c> that is <c>nil</c>, which no other value is.</summary>
    private static GoFuncDecl TextAsAny(string name) => new(name, new GoFuncType([new GoField(["s"], new GoStar(Name("string")))], [new GoField([], Name("any"))]), new GoBlock([
      new GoIf(null, new GoBinary(Name("s"), "==", Name("nil")), new GoBlock([new GoReturn([Name("s")])]), null),
      new GoReturn([new GoStar(Name("s"))])
    ]));

    /// <summary>The text a value holds where one of the module may be <c>null</c>.</summary>
    private static GoFuncDecl TextOfAny(string name) => new(name, new GoFuncType([new GoField(["v"], Name("any"))], [new GoField([], new GoStar(Name("string")))]), new GoBlock([
      new GoIf(new GoAssign([Name("s"), Name("ok")], ":=", [new GoTypeAssert(Name("v"), new GoStar(Name("string")))]), Name("ok"), new GoBlock([new GoReturn([Name("s")])]), null),
      new GoAssign([Name("s")], ":=", [new GoTypeAssert(Name("v"), Name("string"))]),
      new GoReturn([new GoUnary("&", Name("s"))])
    ]));

    private static GoCall NoObject() => new(new GoStar(_nothing), [Name("nil")]);

    /// <summary>A reference to an object as one to an object of any class: the pointer to its own class, or <c>nil</c>.</summary>
    private GoExpr AsRoot(IrExpr reference) {
      if (IsError(reference.Type))
        return this.Inexpressible("an exception of the library as an object of any class");

      var written = this.Expression(reference);
      if (reference is IrNull || reference.Type.ClassType is not { } from || IsRoot(reference.Type))
        return written;

      GoExpr Whole(GoExpr pointer) => reference is IrNew || !this._bases.Contains(from) ? pointer : Call(new GoSelector(pointer, this._dynamicObjects[RootOf(from)]));
      return this.IsObject(reference) ? Whole(written) : this.ReferenceHelper($"ply{this._types[from]}AsAny", from, IrVariants.RootObject, pointer => [
        new GoIf(null, new GoBinary(pointer, "==", Name("nil")), new GoBlock([new GoReturn([Name("nil")])]), null),
        new GoReturn([Whole(pointer)])
      ], written);
    }

    /// <summary>The name of a generated function of the dynamic type, made the first time it is needed.</summary>
    private string VariantHelper(string wanted, Func<string, GoFuncDecl> made) {
      if (this._variantHelpers.TryGetValue(wanted, out var name))
        return name;

      name = this.TakeHelper(wanted);
      this._variantHelpers[wanted] = name;
      this._generated.Add(made(name) with { IsHelper = true });
      return name;
    }

    /// <summary>The Go type of a value of a kind that has a payload and is no object.</summary>
    private GoExpr KindType(IrVariantTag kind) => this._kindTypes.TryGetValue(kind, out var name) ? Name(name) : this.TypeOf(IrVariants.PayloadType(kind)!);

    /// <summary>The types of the objects of the module: the pointer to every class that has some.</summary>
    private IEnumerable<GoExpr> ObjectTypes() => this.ObjectClasses().Select(type => new GoStar(Name(this._types[type])));

    private IEnumerable<IrClassType> ObjectClasses() => this._module.Types.OfType<IrClassType>().Where(type => !type.IsAbstract && this.IsWritten(type));

    /// <summary>The function that tells the kind of a value, by a type switch over what the module may hold; a value of another type, which only a caller can pass, is none.</summary>
    private GoFuncDecl TagFunction(string name) {
      GoCaseClause Case(IrVariantTag kind, params GoExpr[] types) => new(types, [new GoReturn([new GoInt((int)kind)])]);
      var clauses = new List<GoCaseClause> { Case(IrVariantTag.Empty, Name("nil")) };
      foreach (var kind in IrVariants.Tags.Where(kind => kind != IrVariantTag.Empty && (this._kinds.Contains(kind) || _plainKinds.Contains(kind))))
        clauses.Add(Case(kind, kind switch {
          IrVariantTag.Object => [new GoStar(_nothing), .. this.ObjectTypes()],
          IrVariantTag.String when this._nulls.HoldsNullTexts => [this.KindType(kind), new GoStar(Name("string"))],
          _ => [this.KindType(kind)]
        }));

      return new(name, new GoFuncType([new GoField(["v"], Name("any"))], [new GoField([], Name("int32"))]), new GoBlock([
        new GoSwitch(null, new GoTypeAssert(Name("v"), Name("type")), clauses),
        new GoExprStmt(Call(Name("panic"), new GoString(InvalidCast)))
      ]));
    }

    /// <summary>The function that gives the object a value holds, <c>nil</c> for none, and panics for a value of another kind.</summary>
    private GoFuncDecl ObjectFunction(string name) {
      var clauses = new List<GoCaseClause> { new([new GoStar(_nothing)], [new GoReturn([Name("nil")])]) };
      if (this.ObjectTypes().ToList() is { Count: > 0 } types)
        clauses.Add(new(types, [new GoReturn([Name("v")])]));

      return new(name, new GoFuncType([new GoField(["v"], Name("any"))], [new GoField([], Name("any"))]), new GoBlock([
        new GoSwitch(null, new GoTypeAssert(Name("v"), Name("type")), clauses),
        new GoExprStmt(Call(Name("panic"), new GoString(InvalidCast)))
      ]));
    }

    /// <summary>
    /// The identity of two functions. Go compares a function with <c>nil</c> alone, and a function of the module that is
    /// made a value twice may be two in Go; two a caller passes nothing in Go tells apart.
    /// </summary>
    private GoExpr FunctionIdentity(IrReferenceEquals identity) {
      if (this._boxesFunctions || identity.Left.Type != IrVariants.PayloadType(IrVariantTag.Function))
        return this.Inexpressible(UndecidedFunctions);

      var name = this.VariantHelper("plySameFuncs", name => {
        GoExpr IsNil(string function) => new GoBinary(Name(function), "==", Name("nil"));
        return new GoFuncDecl(name, new GoFuncType([new GoField(["a", "b"], this.TypeOf(identity.Left.Type))], [new GoField([], Name("bool"))]), new GoBlock([
          new GoIf(null, new GoBinary(new GoBinary(Name("a"), "!=", Name("nil")), "&&", new GoBinary(Name("b"), "!=", Name("nil"))),
            new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(UndecidedFunctions)))]), null),
          new GoReturn([new GoBinary(IsNil("a"), "&&", IsNil("b"))])
        ]));
      });
      return new GoCall(Name(name), this.Operands(identity.Left, identity.Right)) { Type = IrType.Bool };
    }

  }

}
