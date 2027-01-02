using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  /// <summary>
  /// The dynamic type (#4378): <c>PlyVariant</c>, a struct over the <c>std::variant</c> of the kinds the module uses
  /// (<see cref="CppVariants"/>), whose numbers are constants of it.
  /// </summary>
  private sealed partial class Writer {

    private CppVariants _variants = null!;

    /// <summary>The alternatives of <c>PlyVariant</c>, once something needs it.</summary>
    private string? _alternatives;

    private static string KindOf(IrVariantTag tag) => $"{CppHelpers.PlyVariant}::{tag}";

    private string VariantType(bool inHeader) {
      this.UseTypeHelper(CppHelpers.PlyVariant, inHeader);
      if (this._alternatives is null) {
        // The payload of a sequence names the type itself.
        this._alternatives = "";
        this._alternatives = string.Join(", ", this._variants.Kinds.Select(tag => this.HeldPayload(tag, this._headerHelpers.Contains(CppHelpers.PlyVariant))));
      }

      return CppHelpers.PlyVariant;
    }

    /// <summary>What an alternative holds: a function behind a pointer, so that two variants may hold the same one.</summary>
    private string HeldPayload(IrVariantTag tag, bool inHeader) {
      if (IrVariants.PayloadType(tag) is not { } type)
        return "std::monostate";

      var held = this.CppType(type, inHeader, this._forms.Payload(tag));
      if (tag != IrVariantTag.Function)
        return held;

      (inHeader ? this._headerIncludes : this._sourceIncludes).Add("<memory>");
      return $"std::shared_ptr<{held}>";
    }

    private string VariantCode() => $$"""
      /// A value whose kind is known when the program runs: tag() is the kind, as<kind>() what it holds.
      struct PlyVariant {
        static constexpr std::int32_t {{string.Join(", ", this._variants.Kinds.Select(tag => string.Create(CultureInfo.InvariantCulture, $"{tag} = {(int)tag}")))}};
        static constexpr std::array<std::int32_t, {{this._variants.Kinds.Count.ToString(CultureInfo.InvariantCulture)}}> kinds{{{string.Join(", ", this._variants.Kinds)}}};

        std::variant<{{this._alternatives}}> held{};

        PlyVariant() = default;
        PlyVariant(const PlyVariant&) = default;
        PlyVariant(PlyVariant&&) = default;

        /// The value may be an element of the sequence that is held: it is copied before that one is let go.
        PlyVariant& operator=(PlyVariant value) {
          held = std::move(value.held);
          return *this;
        }

        std::int32_t tag() const { return kinds[held.index()]; }

        template <std::int32_t Kind, typename... T>
        static PlyVariant of(T&&... value) {
          PlyVariant made;
          made.held.template emplace<at<Kind>()>(std::forward<T>(value)...);
          return made;
        }

        template <std::int32_t Kind>
        const auto& as() const& {
          const auto* value = std::get_if<at<Kind>()>(&held);
          if (value == nullptr)
            throw std::bad_cast();
          return *value;
        }

        template <std::int32_t Kind>
        auto as() && {
          return static_cast<const PlyVariant&>(*this).as<Kind>();
        }

       private:
        template <std::int32_t Kind>
        static constexpr std::size_t at() {
          std::size_t index = 0;
          while (kinds[index] != Kind)
            ++index;
          return index;
        }
      };
      """;

    private string EmitVariantOf(IrVariantOf made) {
      this.VariantType(inHeader: false);
      var of = $"{CppHelpers.PlyVariant}::of<{KindOf(made.Tag)}>";
      if (made.Value is not { } value)
        return made.Tag == IrVariantTag.Empty ? $"{CppHelpers.PlyVariant}{{}}" : $"{of}()";

      switch (made.Tag) {
        case IrVariantTag.Function:
          this._sourceIncludes.Add("<memory>");
          return $"{of}(std::make_shared<{this.CppType(value.Type, inHeader: false, this._forms.Payload(made.Tag))}>({this.EmitAlone(value)}))";
        case IrVariantTag.Object when value is not IrNull && value.Type != IrVariants.RootObjectType:
          this.UseHelper(CppHelpers.AnyObject);
          return $"{of}({CppHelpers.AnyObject}({this.EmitAlone(value)}))";
        default:
          return $"{of}({this.EmitAlone(value)})";
      }
    }

    private string EmitVariantTag(IrVariantTagOf tag) => CppText.Member(this.EmitExpr(tag.Value), "tag()");

    private string EmitVariantValue(IrVariantValue value) {
      var held = this.EmitVariantHeld(value);
      return value.Tag == IrVariantTag.Function ? $"(*{held})" : held;
    }

    private string EmitVariantHeld(IrVariantValue value) => CppText.Member(this.OfItsType(value.Value, this.EmitExpr(value.Value)), $"as<{KindOf(value.Tag)}>()");

    /// <summary>A comparison of a tag with the name of a kind; <see langword="null"/> for any other one.</summary>
    private string? EmitKindTest(IrBinary comparison) => this._variants.Compared(comparison) is { } kind
      ? $"({this.EmitExpr(comparison.Left)} {(comparison.Op == IrBinaryOp.Equal ? "==" : "!=")} {KindOf(kind)})"
      : null;

    /// <summary>Whether two functions are one: only what variants hold can tell.</summary>
    private string EmitSameFunction(IrReferenceEquals same)
      => same is { Left: IrVariantValue left, Right: IrVariantValue right } && !this._variants.LosesFunctions
        ? $"({this.EmitVariantHeld(left)} == {this.EmitVariantHeld(right)})"
        : this.ReportUnsupportedConstruct("a comparison of two functions");

    /// <summary>Refuses to ask a reference of any class for its own one: the classes of the C++ have no common base.</summary>
    private string? RefuseRoot(IrExpr value) => value.Type == IrVariants.RootObjectType ? this.ReportUnsupportedConstruct("the class of a reference of any class") : null;

  }

}
