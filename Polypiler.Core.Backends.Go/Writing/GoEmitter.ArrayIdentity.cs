using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The text of the panic where Go cannot tell whether two arrays without elements are one.</summary>
    private const string UndecidedIdentity = "identity of two empty arrays";

    /// <summary>The types of the arrays the module compares by identity (#3001).</summary>
    private readonly HashSet<IrType> _comparedArrays = [];

    /// <summary>The name of the generated comparison of the arrays of a type.</summary>
    private readonly Dictionary<IrType, string> _arrayIdentities = [];

    /// <summary>Finds the types of the arrays the module compares, by themselves or as fields of a record or a struct, and whether it compares objects; a test for <c>null</c> is none.</summary>
    private void FindComparedArrays(IrModule module) {
      foreach (var node in module.Functions.SelectMany(function => IrTree.Nodes(function.Body)))
        if (node is IrReferenceEquals { Left: not IrNull, Right: not IrNull, Left.Type: { IsArray: true } type })
          this._comparedArrays.Add(type);
        else if (node is IrStructEquals { Left: not IrNull, Right: not IrNull } equality)
          this.FindComparedFields(equality.Left.Type);
        else if (node is IrGenericEquals { Left: not IrNull, Right: not IrNull } values)
          this.FindCompared(values.Left.Type, true);
        else if (node is IrCollection { Op: IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict or IrCollectionOp.ListIncludesSameValueZero, Arguments: [{ Type.Element: { } element }, not IrNull] } search)
          this.FindCompared(element, ComparesByEquals(search));
    }

    /// <summary>Whether a value of a type has no address of its own: a struct that holds no field but such structs.</summary>
    private static bool HasNoAddress(IrType type) => type.Declaration is IrStructType structure && !Fields(structure).Any(field => field.Type.Declaration is not IrStructType);

    /// <summary>
    /// The identity of two arrays: Go compares a slice with <c>nil</c> alone, but two arrays are one where
    /// their first elements have one address. An element without a size has no address of its own.
    /// </summary>
    private GoExpr ArrayIdentity(IrReferenceEquals identity) {
      var type = identity.Left.Type;
      if (HasNoAddress(type.Element!))
        return this.Inexpressible($"identity of two {type}");

      return new GoCall(Name(this.ArrayIdentityOf(type)), this.Operands(identity.Left, identity.Right)) { Type = IrType.Bool };
    }

    /// <summary>
    /// The name of the comparison of two arrays of a type, made the first time it is needed. An array the
    /// package makes has room for an element (<see cref="ArrayMade"/>), so one without any was given by a
    /// caller and is no array of the package; of two of those Go tells nothing.
    /// </summary>
    private string ArrayIdentityOf(IrType type) {
      if (this._arrayIdentities.TryGetValue(type, out var name))
        return name;

      name = this.TakeHelper($"plySame{ReadableName(type.Element!)}s");
      this._arrayIdentities[type] = name;
      static GoExpr Room(string array) => Call(Name("cap"), Name(array));
      static GoExpr First(string array) => new GoUnary("&", new GoIndex(new GoSliceExpr(Name(array), null, new GoInt(1)), new GoInt(0)));
      static GoExpr IsNil(string array) => new GoBinary(Name(array), "==", Name("nil"));
      static GoExpr All(params GoExpr[] tests) => tests.Aggregate((all, test) => new GoBinary(all, "&&", test));
      static GoExpr IsEmpty(string array) => new GoBinary(Room(array), "==", new GoInt(0));
      this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["a", "b"], this.TypeOf(type))], [new GoField([], Name("bool"))]), new GoBlock([
        new GoIf(null, All(new GoBinary(Room("a"), ">", new GoInt(0)), new GoBinary(Room("b"), ">", new GoInt(0))), new GoBlock([new GoReturn([new GoBinary(First("a"), "==", First("b"))])]), null),
        new GoIf(null, All(IsEmpty("a"), IsEmpty("b"), new GoBinary(Name("a"), "!=", Name("nil")), new GoBinary(Name("b"), "!=", Name("nil"))),
          new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(UndecidedIdentity)))]), null),
        new GoReturn([All(IsNil("a"), IsNil("b"))])
      ])) { IsHelper = true });
      return name;
    }

    /// <summary>
    /// A new array: <c>make([]T, n)</c>. Go gives every array without elements one address, so where the
    /// module compares arrays of the type each has room for one: <c>make([]T, n, max(n, 1))</c>.
    /// </summary>
    private GoExpr ArrayMade(IrNewArray creation) {
      // The elements of a new array of strings are empty, not null (GoStringArrays).
      if (this.ArrayType(creation) == _nullableStrings)
        return this.CallHelper(GoHelpers.EmptyTexts, creation.Type, this.Expression(creation.Length));

      // A new element of a union is its first member's zero (#3015), which an interface's nil is not;
      // converted to the union's type, so that the helper is instantiated with it rather than the member's.
      if (IrUnions.Fresh(creation.Type.Element!) is { } fresh)
        return this.CallHelper(GoHelpers.Filled, creation.Type, this.Expression(creation.Length), new GoCall(this.TypeOf(creation.Type.Element!), [this.Expression(fresh)]));

      var (type, length) = (creation.Type, this.Expression(creation.Length));
      if (!this._comparedArrays.Contains(type) || creation.Length is IrConst { Value: not 0 }) {
        // Go makes room for any integer, so the length of another array or list needs no conversion.
        var count = length is GoCall { Arguments: [GoCall { Callee: GoIdent { Name: "len" } } measured] } ? measured : length;
        return new GoCall(Name("make"), [this.TypeOf(type), count]) { Type = type };
      }

      if (creation.Length is IrConst)
        return this.EmptyArray(type);

      length = this.Settled(length, creation.Length.Type);
      GoExpr room = this.Has(GoCapabilities.MinMax)
        ? new GoCall(Name("max"), [length, new GoInt(1)])
        : this.CallHelper(GoHelpers.Bound(false, creation.Length.Type), creation.Length.Type, length, new GoInt(1));
      return new GoCall(Name("make"), [this.TypeOf(type), length, room]) { Type = type };
    }

    /// <summary>An array without elements: <c>[]T{}</c>, with room for one where the module compares arrays of the type.</summary>
    private GoExpr EmptyArray(IrType type) => this._comparedArrays.Contains(type)
      ? new GoCall(Name("make"), [this.TypeOf(type), new GoInt(0), new GoInt(1)]) { Type = type }
      : new GoComposite(this.TypeOf(type), []) { Type = type };

  }

}
