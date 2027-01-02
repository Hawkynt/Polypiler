using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

public static partial class CSharpEmitter {

  private const string ReadOnlyCollectionType = "global::System.Collections.ObjectModel.ReadOnlyCollection";

  /// <summary>
  /// Whether the C# of a profile gives every frozen Array the module lets out a read-only type at the boundary (#3754): each marked
  /// field and static field a class makes public, each exported table and variable and the result of each public function and method the frozen
  /// boundary marks (<see cref="IrModule.FrozenBoundary"/>). What C# keeps private is no boundary, as no code outside the file names
  /// it. A profile with <c>IReadOnlyList&lt;T&gt;</c> (.NET Framework 4.5 on) types every level of nested rows; one before it has
  /// <c>ReadOnlyCollection&lt;T&gt;</c>, which types one level without a copy. A place neither form covers - nested rows before 4.5,
  /// a field of a struct or of a positional record, a virtual method - leaves the boundary untyped: the writes made on its promise stay
  /// warnings.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="profile">The profile.</param>
  /// <param name="capabilities">The capability table, or <see langword="null"/> for <see cref="CSharpCapabilities.Default"/>.</param>
  /// <returns>Whether every marked place C# makes public prints read-only.</returns>
  public static bool TypesFrozenBoundary(IrModule module, CSharpProfile profile, CSharpCapabilities? capabilities = null) {
    var faces = BoundaryFaces.Of(module);
    var table = capabilities ?? CSharpCapabilities.Default;
    return faces is not null && faces.Types.All(face => HasReadOnlyForm(face.Type, face.Once, profile, table));
  }

  /// <summary>
  /// Whether a type that holds an Array has a read-only form in a profile: <c>IReadOnlyList&lt;T&gt;</c> at every level, which an
  /// Array and a <c>List&lt;T&gt;</c> of any level convert to as they are, or <c>ReadOnlyCollection&lt;T&gt;</c> around one level.
  /// That wrapper is made where the value is read, so a value read once - a result - is not tested for null, which it may be only
  /// where its type is optional.
  /// </summary>
  private static bool HasReadOnlyForm(IrType type, bool once, CSharpProfile profile, CSharpCapabilities table)
    => table.HasApi("IReadOnlyList<T>", profile) || !IrFrozenBoundary.Holds((type.Underlying ?? type).Element!) && !(once && type.IsOptional);

  /// <summary>
  /// The members of a module through which a frozen Array leaves the C# file: public fields and static fields of classes, exported
  /// tables and variables (#3783), public functions and public methods. A marked field is the one the mark names; where a pass after the frontend gave it
  /// a new record of the same name, every field of that name is marked - one more read-only face is never wrong.
  /// </summary>
  private sealed class BoundaryFaces {

    public List<(IrClassType Owner, IrField Field)> Fields { get; } = [];

    public List<(IrClassType Owner, IrGlobal Global)> Statics { get; } = [];

    public List<IrModuleConst> Constants { get; } = [];

    public List<IrGlobal> Globals { get; } = [];

    public List<IrFunction> Functions { get; } = [];

    public List<(IrClassType Owner, IrMethod Method, IrFunction Function)> Methods { get; } = [];

    /// <summary>The type of each face, and whether its value is read once.</summary>
    public IEnumerable<(IrType Type, bool Once)> Types => this.Fields.Select(face => (face.Field.Type, false))
      .Concat(this.Statics.Select(face => (face.Global.Type, false)))
      .Concat(this.Constants.Select(constant => (constant.Type, false)))
      .Concat(this.Globals.Select(global => (global.Type, false)))
      .Concat(this.Functions.Concat(this.Methods.Select(face => face.Function)).Select(function => (function.ReturnType, true)));

    /// <summary>The faces of a module, or <see langword="null"/> where a marked place is public in a form this backend does not type.</summary>
    public static BoundaryFaces? Of(IrModule module) {
      var boundary = module.FrozenBoundary;
      var faces = new BoundaryFaces();
      if (boundary.IsEmpty)
        return faces;

      var declared = module.Types.Where(type => type.IsDefined).SelectMany(type => type.Fields).ToHashSet(ReferenceEqualityComparer.Instance);
      var named = boundary.Fields.Where(field => !declared.Contains(field)).Select(field => field.Name).ToHashSet(System.StringComparer.Ordinal);
      bool Marked(IrField field) => boundary.Marks(field) || named.Contains(field.Name);
      var globals = boundary.Globals.Select(global => global.Name).ToHashSet(System.StringComparer.Ordinal);
      var constants = boundary.Constants.Select(constant => constant.Name).ToHashSet(System.StringComparer.Ordinal);
      var results = boundary.Results.ToHashSet(System.StringComparer.Ordinal);
      var functions = module.Functions.ToDictionary(function => function.Name, System.StringComparer.Ordinal);
      var methods = new HashSet<string>(System.StringComparer.Ordinal);
      foreach (var type in module.Types.Where(type => type.IsDefined)) {
        foreach (var field in type.Fields.Where(field => Marked(field) && IrFrozenBoundary.Holds(field.Type) && field.Visibility != IrVisibility.Private))
          if (type is IrClassType { IsLibrary: false, IsRecord: false } owner && owner.PropertyOf(field) is null)
            faces.Fields.Add((owner, field));
          else
            return null;

        if (type is not IrClassType { IsLibrary: false } owning)
          continue;

        foreach (var global in owning.StaticFields.Where(global => globals.Contains(global.Name) && IrFrozenBoundary.Holds(global.Type) && global.Visibility != IrVisibility.Private))
          faces.Statics.Add((owning, global));

        foreach (var method in owning.Methods.Where(method => results.Contains(method.Function) && functions.ContainsKey(method.Function))) {
          methods.Add(method.Function);
          var function = functions[method.Function];
          if (method.Visibility == IrVisibility.Private || !IrFrozenBoundary.Holds(function.ReturnType))
            continue;

          if (method.Kind != IrMethodKind.Method || method.IsVirtual || method.Implements.Count > 0 || method.IsSpecialisation || !Forwardable(function))
            return null;

          faces.Methods.Add((owning, method, function));
        }
      }

      faces.Constants.AddRange(module.Constants.Where(constant => constant.IsPublic && constants.Contains(constant.Name)));
      var owned = module.Types.OfType<IrClassType>().Where(type => type.IsDefined).SelectMany(type => type.StaticFields).Select(global => global.Name).ToHashSet(System.StringComparer.Ordinal);
      faces.Globals.AddRange(module.Globals.Where(global => global.IsPublic && globals.Contains(global.Name) && !owned.Contains(global.Name) && IrFrozenBoundary.Holds(global.Type)));
      foreach (var function in module.Functions.Where(function => function.IsPublic && results.Contains(function.Name) && !methods.Contains(function.Name) && IrFrozenBoundary.Holds(function.ReturnType)))
        if (Forwardable(function))
          faces.Functions.Add(function);
        else
          return null;

      return faces;
    }

    /// <summary>
    /// Whether a public function can be written as a forwarder that calls its body under another name: one of its own, with no value
    /// left out, no generics and no parameter passed by reference. An async function gives no Array, so it is never marked.
    /// </summary>
    private static bool Forwardable(IrFunction function)
      => function.Defaults.Count == 0 && function.OverloadOf is null && function.Origin is null && !function.Parameters.Any(parameter => parameter.IsReference);

  }

  private sealed partial class Writer {

    private BoundaryFaces? _faces;

    /// <summary>The public name of each member whose read-only face the class prints, by the member; its own name is that of the writable member behind it.</summary>
    private readonly Dictionary<object, string> _faceNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>The public name of each table, variable and function of the module whose read-only face the class prints, by its name in the module.</summary>
    private readonly Dictionary<string, string> _moduleFaceNames = new(System.StringComparer.Ordinal);

    /// <summary>The faces of the frozen boundary this class prints: none where the profile does not type every one of them.</summary>
    private BoundaryFaces Faces => this._faces ??= TypesFrozenBoundary(this._module, this._profile, this._table) ? BoundaryFaces.Of(this._module)! : new BoundaryFaces();

    /// <summary>
    /// The read-only type of a value that holds an Array: <c>IReadOnlyList&lt;T&gt;</c> of the read-only type of each level that holds
    /// one where the profile has it, else <c>ReadOnlyCollection&lt;T&gt;</c>.
    /// </summary>
    private string ReadOnlyTypeName(IrType type) {
      var held = type.Underlying ?? type;
      var element = held.Element!;
      if (!this._table.HasApi("IReadOnlyList<T>", this._profile))
        return $"{ReadOnlyCollectionType}<{this.TypeName(element)}>";

      return $"{CollectionsNamespace}IReadOnlyList<{(IrFrozenBoundary.Holds(element) ? this.ReadOnlyTypeName(element) : this.TypeName(element))}>";
    }

    /// <summary>
    /// A value as its read-only type: the value itself where the type is <c>IReadOnlyList&lt;T&gt;</c>, which an Array and a list
    /// convert to, a <c>ReadOnlyCollection&lt;T&gt;</c> around it otherwise - null where it is null, unless it is read once.
    /// </summary>
    private CsExpression ReadOnly(IrType type, CsExpression value, bool once) {
      if (this._table.HasApi("IReadOnlyList<T>", this._profile))
        return value;

      var wrapped = new CsObjectCreation(new CsType(this.ReadOnlyTypeName(type)), [value]);
      return once ? wrapped : new CsConditional(new CsBinary(value, "==", new CsNullLiteral()), new CsNullLiteral(), wrapped);
    }

    /// <summary>The name of the writable member behind a face, which the class's own code reads: its name with <c>Mutable</c> after it, as no other member is named.</summary>
    private static string Behind(string name, IEnumerable<string> taken) => Names([name.TrimStart('@') + "Mutable"], taken).Single().Value;

    /// <summary>Gives each face of a class a writable member behind it, and the face the public name.</summary>
    private void NameFaces(IrClassType type, Dictionary<object, string> names) {
      var members = this.Faces.Fields.Where(face => face.Owner == type).Select(face => (object)face.Field)
        .Concat(this.Faces.Statics.Where(face => face.Owner == type).Select(face => (object)face.Global))
        .Concat(this.Faces.Methods.Where(face => face.Owner == type).Select(face => (object)face.Method)).ToList();
      foreach (var member in members) {
        this._faceNames[member] = names[member];
        names[member] = Behind(names[member], [.. names.Values.Select(name => name.TrimStart('@')), this.DeclaredName(type).TrimStart('@'), .. this.ClassMemberNames]);
      }
    }

    private HashSet<string>? _classMemberNames;

    /// <summary>
    /// The name of every member of every class of the module, as it is and as C# spells it: a writable member behind a face takes none of
    /// them, as one of a class below would hide it and one of a class above would be hidden by it.
    /// </summary>
    private HashSet<string> ClassMemberNames => this._classMemberNames ??= [.. this._module.Types.OfType<IrClassType>().Where(type => type.IsDefined)
      .Select(type => Names([
        .. type.Fields.Select(member => member.Name), .. type.Properties.Select(property => property.Name), .. type.Methods.Select(method => method.Name),
        .. type.StaticFields.Select(global => global.Name[(type.Name.Length + 1)..])
      ], []))
      .SelectMany(names => names.Keys.Concat(names.Values.Select(name => name.TrimStart('@'))))];

    /// <summary>Gives each exported table, exported variable and public function that is a face a writable member behind it, and the face the public name.</summary>
    private void NameModuleFaces() {
      foreach (var name in this.Faces.Constants.Select(constant => constant.Name).Concat(this.Faces.Globals.Select(global => global.Name)).Concat(this.Faces.Functions.Select(function => function.Name))) {
        this._moduleFaceNames[name] = this._members[name];
        this._members[name] = Behind(this._members[name], [.. this._members.Values.Select(member => member.TrimStart('@')), this.ClassName]);
      }
    }

    /// <summary>Whether a member is the writable one behind a face, and the public name of that face.</summary>
    private bool IsBehindFace(object member, out string face) => member is string name ? this._moduleFaceNames.TryGetValue(name, out face!) : this._faceNames.TryGetValue(member, out face!);

    /// <summary>
    /// The face of a field, a static field, a table or a variable: a property of the read-only type with the public name, which gives the writable
    /// member behind it - internal, as the class's own code and the other classes of the file read it.
    /// </summary>
    private IEnumerable<CsMember> Faced(CsField behind, IrType type, string face, bool isStatic) {
      var modifiers = behind.Modifiers.Where(modifier => modifier is not ("public" or "protected" or "private" or "internal")).ToList();
      CsExpression read = isStatic ? new CsName(behind.Name) : new CsMemberAccess(new CsName("this"), behind.Name);
      read = this.ReadOnly(type, read, false);
      IReadOnlyList<string> visible = ["public", .. isStatic ? (string[])["static"] : []];
      var getter = this.Has(CSharpFeature.ExpressionBody)
        ? new CsProperty(visible, new CsType(this.ReadOnlyTypeName(type)), face, null, read)
        : new CsProperty(visible, new CsType(this.ReadOnlyTypeName(type)), face, [new CsAccessor("get", new CsBlock([new CsReturn(read)]), null)], null);
      return [behind with { Modifiers = ["internal", .. modifiers] }, getter];
    }

    /// <summary>
    /// The face of a function or a method: a public one of the read-only result type that calls the writable one behind it, which
    /// becomes internal, with the same parameters.
    /// </summary>
    private IEnumerable<CsMember> Faced(CsMethod behind, IrType result, string face, bool isStatic) {
      CsExpression target = isStatic ? new CsName(behind.Name) : new CsMemberAccess(new CsName("this"), behind.Name);
      var call = this.ReadOnly(result, new CsInvocation(target, [.. behind.Parameters.Select(parameter => (CsExpression)new CsName(parameter.Name))]), true);
      var forwarder = this.Has(CSharpFeature.ExpressionBody)
        ? new CsMethod(behind.Modifiers, new CsType(this.ReadOnlyTypeName(result)), face, [], behind.Parameters, null, call)
        : new CsMethod(behind.Modifiers, new CsType(this.ReadOnlyTypeName(result)), face, [], behind.Parameters, new CsBlock([new CsReturn(call)]), null);
      return [behind with { Modifiers = ["internal", .. behind.Modifiers.Where(modifier => modifier is not ("public" or "protected" or "private" or "internal"))] }, forwarder];
    }

  }

}
