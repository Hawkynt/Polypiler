using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  /// <summary>The Rust type of the IR's dynamic type: an enum of the kinds the module uses (#4757).</summary>
  public const string VariantType = "PlyVariant";

  private sealed partial class Writer {

    private VariantKinds _variants = new(new IrModule("module", []));

    /// <summary>Whether the crate carries <see cref="VariantType"/>.</summary>
    private bool _carriesVariants;

    /// <summary>The kinds the crate reads the payload of, each through a method of its own.</summary>
    private readonly SortedSet<IrVariantTag> _variantReads = [];

    /// <summary>Whether the crate asks a value for the number of its kind.</summary>
    private bool _variantTags;

    /// <summary>The enum's name, which brings it into the crate.</summary>
    private string Dynamic() {
      if (this._carriesVariants)
        return VariantType;

      this._carriesVariants = true;
      // The payload of a BigInt brings that struct too.
      foreach (var type in this._variants.Kinds.Select(IrVariants.PayloadType).OfType<IrType>())
        this.Type(type);
      return VariantType;
    }

    /// <summary>A kind as the variant of the enum, <c>PlyVariant::F64</c>.</summary>
    private string Kind(IrVariantTag tag) => $"{this.Dynamic()}::{tag}";

    /// <summary>The type of what a variant holds: a string may be null where the module makes a value of one that is.</summary>
    private string HeldType(IrType type) => type.IsString && this._stringNulls.VariantsMayHoldNull ? NullableString : this.Type(type);

    private static string Accessor(IrVariantTag tag) => "as_" + RustNames.Snake(tag.ToString(), 2018);

    /// <summary>The enum and its methods, where the crate carries the type.</summary>
    private IEnumerable<RsItem> VariantItems() {
      if (!this._carriesVariants)
        yield break;

      var kinds = this._variants.Kinds;
      static bool Holds(IrVariantTag tag) => !IrVariants.IsMissing(tag);
      yield return new RsEnum(VariantType, "pub", [.. kinds.Select(tag => new RsVariant(tag.ToString(), null) { Payload = IrVariants.PayloadType(tag) is { } type ? this.HeldType(type) : null })]) {
        Docs = ["A value whose kind is known when the program runs."],
        Attributes = ["derive(Clone, Debug, PartialEq)"]
      };

      var methods = new List<RsItem>();
      var self = new RsPath("self");
      if (this._variantTags)
        methods.Add(new RsFunction("tag", "pub", [new RsParameter("&self", "")], "i32", new RsBlock([], new RsMatch(self,
          [.. kinds.Select(tag => new RsMatchArm([$"{VariantType}::{tag}{(Holds(tag) ? "(_)" : "")}"], new RsLiteral(((int)tag).ToString(CultureInfo.InvariantCulture))))]))) {
          Docs = ["The number of the kind."]
        });

      foreach (var tag in this._variantReads) {
        var type = IrVariants.PayloadType(tag)!;
        var held = type.IsString ? this._stringNulls.VariantsMayHoldNull ? "&" + NullableString : BorrowedString : type.IsBigInt ? "&" + this.Type(type) : this.Type(type);
        methods.Add(new RsFunction(Accessor(tag), "pub", [new RsParameter("&self", "")], $"Option<{held}>", new RsBlock([], new RsMatch(self, [
          new RsMatchArm([$"{VariantType}::{tag}(value)"], new RsCall(new RsPath("Some"), [IsValue(type) ? new RsUnary("*", new RsPath("value")) : new RsPath("value")])),
          new RsMatchArm(["_"], new RsPath("None"))
        ]))) {
          Docs = [$"What a value of the kind `{tag}` holds."]
        });
      }

      if (methods.Count > 0)
        yield return new RsImpl(null, VariantType, methods);
    }

    /// <summary>Whether a variable of the function being written is a parameter that borrows its value, <c>&amp;PlyVariant</c>.</summary>
    private bool IsBorrowedVariant(IrLocal local)
      => !this._owned.Contains(local) && this._function.Parameters.ToList().IndexOf(local) is >= 0 and var index && this._variants.IsBorrowed(this._function.Name, index);

    private string VariantParameterType(IrFunction function, int index) => (this._variants.IsBorrowed(function.Name, index) ? "&" : "") + this.Dynamic();

    /// <summary>Refuses a value of a kind without a form by its tag, wherever the function makes or reads one.</summary>
    private void RefuseUnwrittenKinds(IrFunction function) {
      foreach (var node in IrTree.Nodes(function.Body))
        if ((node is IrVariantOf made ? made.Tag : node is IrVariantValue read ? read.Tag : IrVariantTag.Empty) is var tag && !VariantKinds.IsWritten(tag))
          this.Refuse($"a dynamic value of the tag {tag}");
    }

    /// <summary>A value of the dynamic type made of a payload: <c>PlyVariant::F64(x)</c>, <c>PlyVariant::Null</c>.</summary>
    private RsExpression VariantOf(IrVariantOf made) {
      if (!VariantKinds.IsWritten(made.Tag))
        return this.Refuse($"a dynamic value of the tag {made.Tag}");

      var kind = new RsPath(this.Kind(made.Tag)) { Type = IrType.Variant };
      if (made.Value is not { } value)
        return kind;

      return new RsCall(kind, [!value.Type.IsString ? this.Expression(value) : this._stringNulls.VariantsMayHoldNull ? this.NullableStringValue(value) : this.StringValue(value)]) { Type = IrType.Variant };
    }

    /// <summary>A dynamic value in place, where it is only asked: a variable, an element, anything else as it is made.</summary>
    private RsExpression VariantPlace(IrExpr value) => value switch {
      IrLocalRef reference => new RsPath(this._locals[reference.Local]) { Type = IrType.Variant },
      IrArrayLoad load when this.Expression(load) is RsMethodCall { Name: "clone", Arguments: [] } held => held.Receiver,
      _ => this.Operand(this.Expression(value), 15)
    };

    /// <summary>A dynamic value as the argument of a call of the module: lent to a parameter that only reads it, moved or cloned into any other.</summary>
    private RsExpression VariantArgument(string function, int index, IrExpr argument) {
      if (!this._variants.IsBorrowed(function, index))
        return this.Expression(argument);
      if (argument is IrLocalRef { Local: var local } && this.IsBorrowedVariant(local))
        return this.VariantPlace(argument);

      return new RsReference(false, this.VariantPlace(argument)) { Type = IrType.Variant };
    }

    /// <summary>The number of a value's kind, <c>v.tag()</c>.</summary>
    private RsExpression VariantTag(IrVariantTagOf tag) {
      this.Dynamic();
      this._variantTags = true;
      return new RsMethodCall(this.VariantPlace(tag.Value), "tag", []) { Type = IrType.I32 };
    }

    /// <summary>A comparison of a value's tag with a kind, <c>matches!(v, PlyVariant::F64(_))</c>; <see langword="null"/> for any other, and before Rust 1.42, which brought the macro.</summary>
    private RsExpression? KindTest(IrBinary comparison) {
      if (comparison is not { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: IrVariantTagOf asked, Right: IrConst { Value: var number } } || !this.Has(RustCapabilities.Matches)
          || (IrVariantTag)number is var tag && !this._variants.Kinds.Contains(tag))
        return null;

      RsExpression kind = new RsPath(this.Kind(tag));
      var test = new RsMacro("matches", [this.VariantPlace(asked.Value), IrVariants.IsMissing(tag) ? kind : new RsCall(kind, [new RsPath("_")])]) { Type = IrType.Bool };
      return comparison.Op == IrBinaryOp.Equal ? test : new RsUnary("!", test) { Type = IrType.Bool };
    }

    /// <summary>
    /// What a value of a kind holds, <c>v.as_f64().expect("InvalidCast")</c>, the trap of another kind as the trap policy
    /// writes it: a number or a truth value itself, a string or a BigInt borrowed from the value.
    /// </summary>
    private RsExpression VariantHeld(IrVariantValue read) {
      if (!VariantKinds.IsWritten(read.Tag))
        return this.Refuse($"a dynamic value of the tag {read.Tag}");

      this.Dynamic();
      this._variantReads.Add(read.Tag);
      return this.Checked(new RsMethodCall(this.VariantPlace(read.Value), Accessor(read.Tag), []) { Type = read.Type }, IrTrap.InvalidCast);
    }

    /// <summary>What a value of a kind holds as a value of its own: a string or a BigInt copied out of it.</summary>
    private RsExpression VariantValue(IrVariantValue read) {
      var held = this.VariantHeld(read);
      return read.Type.IsString ? new RsMethodCall(this.Operand(held, 15), this._stringNulls.VariantsMayHoldNull ? "clone" : "to_vec", []) { Type = read.Type }
        : read.Type.IsBigInt ? new RsMethodCall(this.Operand(held, 15), "clone", []) { Type = read.Type }
        : held;
    }

    /// <summary>Whether a variable of the dynamic type is declared without a value and read before it is given one: it starts as <c>PlyVariant::Empty</c>.</summary>
    private bool StartsEmpty(IrDeclare declare) {
      if (declare is not { Local.Type.IsVariant: true, Initializer: null })
        return false;

      var block = IrClosures.Within(new IrBlock([this._function.Body])).OfType<IrBlock>().First(block => block.Statements.Any(statement => ReferenceEquals(statement, declare)));
      return !VariantKinds.IsGivenBeforeRead(declare.Local, block.Statements.SkipWhile(statement => !ReferenceEquals(statement, declare)).Skip(1));
    }

  }

}
