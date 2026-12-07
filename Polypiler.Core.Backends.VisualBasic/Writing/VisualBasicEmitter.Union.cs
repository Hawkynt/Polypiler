using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.VisualBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic;

public static partial class VisualBasicEmitter {

  private sealed partial class Writer {

    /// <summary>The unions the module names, in the order first named, with the names of their helpers.</summary>
    private readonly Dictionary<IrUnionType, UnionHelpers> _unions = [];

    /// <summary>The helpers of one union: the tag and the equality, each named once it is used.</summary>
    private sealed class UnionHelpers(int number) {

      public int Number { get; } = number;

      public string? Tag { get; set; }

      public string? Equality { get; set; }

    }

    /// <summary>
    /// The subtype a <c>Variant</c> holds a member of a union in, as <c>VarType</c> reports it: the
    /// Visual Basic type of the member, which its conversion function gives the <c>Variant</c>;
    /// <see langword="null"/> for a member a <c>Variant</c> does not carry as a value of its own.
    /// </summary>
    private static int? VarTypeOf(IrType member) => member.Kind switch {
      IrTypeKind.Bool => 11,
      IrTypeKind.U8 => 17,
      IrTypeKind.I8 or IrTypeKind.I16 => 2,
      IrTypeKind.U16 or IrTypeKind.I32 or IrTypeKind.U32 => 3,
      IrTypeKind.I64 or IrTypeKind.U64 => 20,
      IrTypeKind.F32 => 4,
      IrTypeKind.F64 => 5,
      IrTypeKind.String => 8,
      _ => null
    };

    /// <summary>
    /// The helpers of a union; the union is checked the first time it is named: every member is a
    /// number, a Boolean or a string, and no two are held in one subtype of a <c>Variant</c>.
    /// </summary>
    private UnionHelpers UnionOf(IrUnionType union) {
      if (this._unions.TryGetValue(union, out var known))
        return known;

      if (!this.Has(VisualBasicCapabilities.UnionVariant)) {
        this.Refuse(TypeUnsupportedDescriptor, $"the union '{union}' has no Visual Basic representation in profile '{profile.Name}'");
      } else {
        foreach (var member in union.Members.Where(member => VarTypeOf(member) is null))
          this.Refuse(TypeUnsupportedDescriptor, $"the member '{member}' of the union '{union}' is not a value a Visual Basic Variant holds in profile '{profile.Name}'");
        foreach (var member in union.Members)
          this.TypeName(member);
        var subtypes = union.Members.Select(VarTypeOf).OfType<int>().ToList();
        if (subtypes.Distinct().Count() < subtypes.Count)
          this.Refuse(TypeUnsupportedDescriptor, $"the union '{union}' has members a Visual Basic Variant holds in one subtype in profile '{profile.Name}'");
      }

      return this._unions[union] = new(this._unions.Count + 1);
    }

    /// <summary>A node of a union: a value made of a member, its tag or a payload.</summary>
    private VbExpression Union(IrExpr expression) {
      switch (expression) {
        case IrUnionOf made:
          this.UnionOf(made.Union.UnionType!);
          var value = this.Expression(made.Value);
          return made.Value.Type.IsString ? value : Call(this.Conversion(made.Value.Type) ?? "CVar", value);
        case IrUnionTagOf tag:
          return new VbCall(new VbName(this.TagHelper(tag.Value.Type.UnionType!)), [this.Expression(tag.Value)]);
        default:
          var payload = (IrUnionValue)expression;
          var union = payload.Value.Type.UnionType!;
          this.UnionOf(union);
          var variant = this.Expression(payload.Value);
          if (!payload.IsTested && VarTypeOf(union.Members[payload.Member]) is { } subtype) {
            // Another member is Visual Basic's invalid cast: run-time error 13, type mismatch.
            variant = this.Variable(payload.Value, variant);
            var raise = new VbCallStatement(new VbMember(new VbName("Err"), "Raise"), [new VbInteger(ErrorNumbers[IrTrap.InvalidCast])]);
            this._out.Add(new VbIf([new(new VbBinary(Call("VarType", variant), "<>", new VbInteger(subtype)), [raise])], null));
          }

          return Call(this.Conversion(payload.Type) ?? "CVar", variant);
      }
    }

    /// <summary><c>=</c> or <c>&lt;&gt;</c> of two values of a union, through the equality helper of the union.</summary>
    private VbExpression UnionEquality(IrBinary binary, VbExpression left, VbExpression right) {
      var union = binary.Left.Type.UnionType!;
      var helpers = this.UnionOf(union);
      helpers.Equality ??= this.Take($"PlyUnionEquals{helpers.Number}");
      var equal = new VbCall(new VbName(helpers.Equality), [left, right]);
      return binary.Op == IrBinaryOp.Equal ? equal : new VbUnary("Not", equal);
    }

    private string TagHelper(IrUnionType union) {
      var helpers = this.UnionOf(union);
      return helpers.Tag ??= this.Take($"PlyUnionTag{helpers.Number}");
    }

    /// <summary>
    /// The helpers of every union the module named. The tag is the member whose subtype
    /// <c>VarType</c> reports, the last member for any other. Two values are equal when they hold one
    /// subtype and Visual Basic's <c>=</c> finds them equal: numbers by value, strings by their
    /// characters under the module's <c>Option Compare Binary</c>; a test of the subtypes first, as
    /// <c>=</c> of a string and a number would raise error 13 where the IR finds them unequal.
    /// </summary>
    private IEnumerable<VbProcedure> UnionProcedures() {
      foreach (var (union, helpers) in this._unions) {
        if (helpers.Tag is { } tag) {
          var cases = union.Members.SkipLast(1).Select((member, index) => new VbCase([new(new VbInteger(VarTypeOf(member) ?? 0))], [new VbAssign(new VbName(tag), new VbInteger(index))])).ToList();
          var select = new VbSelect(Call("VarType", new VbName("v")), cases, [new VbAssign(new VbName(tag), new VbInteger(union.Members.Count - 1))]);
          yield return new VbProcedure(false, tag, [new(true, "v", new("Variant"))], new("Long"), [select]) { IsHelper = true };
        }

        if (helpers.Equality is { } equality) {
          var (a, b) = (new VbName("a"), new VbName("b"));
          var same = new VbIf([new(new VbBinary(Call("VarType", a), "=", Call("VarType", b)), [new VbAssign(new VbName(equality), new VbBinary(a, "=", b))])], null);
          yield return new VbProcedure(false, equality, [new(true, "a", new("Variant")), new(true, "b", new("Variant"))], new("Boolean"), [same]) { IsHelper = true };
        }
      }
    }

  }

}
