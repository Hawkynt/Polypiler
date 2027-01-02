using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  /// <summary>Builds the syntax trees of one module; what Go cannot carry is collected in <see cref="Problems"/>.</summary>
  private sealed partial class Writer(GoProfile profile, GoCapabilities capabilities, FloatMode mode, string package) {

    private readonly List<Diagnostic> _problems = [];
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    private readonly HashSet<string> _helpers = new(StringComparer.Ordinal);
    private readonly List<GoDecl> _generated = [];
    private readonly Dictionary<string, string> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IrFunction> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _constants = new(StringComparer.Ordinal);
    private readonly Dictionary<IrGlobal, string> _globals = [];
    private readonly Dictionary<IrTypeDeclaration, string> _types = [];
    private readonly Dictionary<IrField, string> _fields = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrTypeDeclaration, string> _equalities = [];

    /// <summary>Every name at the level of the package: functions, constants, globals, types and helpers, which no local takes.</summary>
    private readonly HashSet<string> _packageNames = new(StringComparer.Ordinal);

    private IrModule _module = new("", []);
    private string _function = "";

    /// <summary>What the profile cannot express of the module written; empty when it can express all of it.</summary>
    public IReadOnlyList<Diagnostic> Problems => this._problems;

    /// <summary>Whether a call that makes a word of consecutive bytes is written as the load of the word (<see cref="GoWordCalls"/>).</summary>
    public bool ReadsWords { get; init; }

    /// <summary>Whether a division (#3856) or a checked operation (#3920) the ranges show not to overflow is Go's own.</summary>
    public bool KnowsRanges { get; init; }

    /// <summary>Whether an index that is a remainder of whole numbers is one of integers (#4168).</summary>
    public bool NarrowsRemainders { get; init; }

    /// <summary>The divisions and checked operations that never overflow, with whether they never trap: a divisor may be 0.</summary>
    private Dictionary<IrExpr, bool> _fitting = [];

    /// <summary>The parts of arrays and views that lie in them, each with its positions (#4066).</summary>
    private readonly Dictionary<IrExpr, GoPart> _parts = new(ReferenceEqualityComparer.Instance);

    /// <summary>The helpers and library functions the package carries, their texts still empty; none before <see cref="Module"/> ran.</summary>
    public IReadOnlyList<HelperText> HelperTexts { get; private set; } = [];

    /// <summary>Whether the profile has a construct.</summary>
    private bool Has(string capability) => capabilities.Has(capability, profile);

    /// <summary>Reports a construct the profile cannot express, once per construct and function.</summary>
    private void Refuse(DiagnosticDescriptor descriptor, string message) {
      var located = this._function.Length == 0 ? message : $"{message} (function '{this._function}')";
      if (this._refused.Add(descriptor.Code + located))
        this._problems.Add(descriptor.At(located));
    }

    /// <summary>Reports an operation the profile cannot express and stands in for it.</summary>
    private GoExpr Inexpressible(string what) {
      this.Refuse(InexpressibleDescriptor, $"operation '{what}' cannot be emitted as Go in profile '{profile.Name}'");
      return new GoIdent("nil");
    }

    /// <summary>Requests a helper of the backend; the package declares every one requested.</summary>
    private GoIdent Helper(string name) {
      this._helpers.Add(name);
      return new GoIdent(name);
    }

    /// <summary>The call of a helper of the backend.</summary>
    private GoCall CallHelper(string name, IrType result, params GoExpr[] arguments) => new(this.Helper(name), arguments) { Type = result };

    /// <summary>The name of an IR node's kind, without its <c>Ir</c> prefix.</summary>
    private static string KindOf(object node) => node.GetType().Name[2..];

    /// <summary>The package of a module as one file: its declarations in source order, the helpers after them, which the emitter puts into a file of their own.</summary>
    public GoFile Module(IrModule module) {
      this._streams = module.StandardStreams;
      module = GoUnreadLocals.Separate(GoStringArrays.Restore(GoBlockValues.Restore(module)));
      // In front of the word calls and the indexes, which read the integers.
      module = module with { Functions = WithoutFloats(module) };
      foreach (var function in module.Functions)
        this._byName[function.Name] = function;

      this.FindClasses(module);
      var stores = new GoListStores(this._byName, this.Reached);
      module = module with { Functions = [.. module.Functions.Select(stores.Settle)] };
      // Behind the stores, which learn from the read of a byte that its index is inside.
      if (this.ReadsWords)
        module = module with { Functions = GoWordCalls.Run(module) };

      foreach (var function in module.Functions)
        this._byName[function.Name] = function;

      var makers = GoPrivateLists.Makers(module);
      foreach (var function in module.Functions)
        GoPrivateLists.Changes(function, makers, this._ownChanges);

      this._apart = new(module, makers);
      this._handed = new(module, this._apart.Calls);

      this._module = module;
      this.Reserve(module);
      this._nulls = GoNullness.Of(module);
      if (this.KnowsRanges)
        this._fitting = GoKnownBounds.Fitting(module, this._nulls, this._parts);

      this.FindComparedArrays(module);
      this.FindMaps(module);
      this.FindKinds(module);
      this.FindLibraryClasses(module);
      this.FindListIndexes(module);
      this.FindInnerExceptions(module);
      this.NameTypes(module);
      this.NameFunctions(module);
      this.NameMakers(module);
      this.NameUnions(module);
      this.NameKinds();
      foreach (var constant in module.Constants)
        this._constants[constant.Name] = this.Take(GoNaming.Mixed(constant.Name, false));

      foreach (var global in module.Globals)
        this._globals[global] = this.Take(GoNaming.Mixed(global.Name, false));

      this.Unsupported(module);
      var declarations = new List<GoDecl>();
      declarations.AddRange(this.TypeDeclarations(module));
      declarations.AddRange(this.UnionDeclarations());
      declarations.AddRange(this.KindDeclarations());
      declarations.AddRange(module.Constants.Select(this.Constant));
      this._function = GoNullness.Package;
      declarations.AddRange(module.Globals.Select(this.Global));
      var copied = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
      var helpers = new List<GoDecl>();
      foreach (var function in module.Functions.Where(function => !this._contractMethods.ContainsKey(function.Name))) {
        if (this._members.TryGetValue(function.Name, out var member)) {
          declarations.AddRange(this.MemberDeclarations(function, member));
          continue;
        }

        var written = this.Function(function);
        if (copied.Contains(function.Name))
          helpers.Add(written with { IsHelper = true });
        else
          declarations.Add(written);
      }

      this.WriteKeyFunctions();
      declarations.AddRange(this._patternDeclarations);
      declarations.AddRange(this.StartDeclaration());
      declarations.AddRange(this._bigDeclarations);
      var texts = new List<HelperText>();
      foreach (var name in this._helpers.Order(StringComparer.Ordinal)) {
        helpers.AddRange(GoHelpers.Declarations(name));
        texts.Add(new(name, name, EmittedHelper.OwnLicence, EmittedHelper.OriginOf(GoHelpers.Folder), ""));
      }

      helpers.AddRange(this._generated);
      texts.AddRange(module.Implementations.Select(pair => ImplementationSources.Helper(this._functions[pair.Function], pair.Implementation, "")));
      this.HelperTexts = texts;

      var header = new List<string> {
        "Code generated by polypiler. DO NOT EDIT.",
        "",
        $"{module.Name}: change the source, not this file.",
        $"Go profile: {profile.Name}."
      };
      if (EmittedHelper.HeaderLine(texts.Select(helper => helper.Licence)) is { } licences)
        header.Add(licences);

      header.AddRange(FloatManifest.Lines(module, mode, Runtime));
      header.AddRange(ImplementationSources.Notices(module.Implementations.Select(pair => pair.Implementation).Concat(module.Inlined)));
      return new GoFile(header, package, [.. this._hasStreams ? [StreamPackage] : Array.Empty<string>(), .. this._hasDigests ? _packagesOfDigests : []], this.TypedNulls([.. declarations, .. helpers]));
    }

    /// <summary>
    /// The packages of the standard library a file names, through the selectors it uses. Two are called <c>rand</c>:
    /// a helper reads bytes from <c>crypto/rand</c>, the package itself draws numbers from <c>math/rand/v2</c>, and no file does both.
    /// The packages the tree names already are imported by a file that uses them: <c>io</c> in a module with streams, <c>hash</c> and those of the algorithms in one with digests.
    /// </summary>
    public static IReadOnlyList<string> Imports(GoFile file) {
      var used = GoSyntaxRewriter.DescendantsAndSelf(file).OfType<GoSelector>().Where(selector => selector.Target is GoIdent).Select(selector => (Package: ((GoIdent)selector.Target).Name, selector.Name)).ToHashSet();
      var names = used.Select(member => member.Package).ToHashSet(StringComparer.Ordinal);
      return [.. _packages.Where(pair => names.Contains(pair.Name)).Select(pair => pair.Path)
        .Concat(_packagesOfFiles.Where(pair => names.Contains(pair.Name) && GoHelpers.HasFiles(file)).Select(pair => pair.Path))
        .Concat(GoHelpers.XmlPackages.Where(pair => names.Contains(pair.Name) && GoHelpers.HasXml(file)).Select(pair => pair.Path))
        .Concat(file.Imports.Where(path => names.Contains(path[(path.LastIndexOf('/') + 1)..])))
        .Concat(names.Contains("rand") ? [used.Contains(("rand", "Read")) ? "crypto/rand" : "math/rand/v2"] : []).Order(StringComparer.Ordinal)];
    }

    private static readonly (string Name, string Path)[] _packages = [("big", "math/big"), ("binary", "encoding/binary"), ("bits", "math/bits"), ("cmp", "cmp"), ("errors", "errors"), ("fmt", "fmt"), ("iter", "iter"), ("math", "math"), ("os", "os"), ("regexp", "regexp"), ("runtime", "runtime"), ("slices", "slices"), ("strconv", "strconv"), ("strings", "strings"), ("sync", "sync"), ("time", "time"), ("unicode", "unicode"), ("utf16", "unicode/utf16"), ("utf8", "unicode/utf8")];

    /// <summary>The packages only the helpers of the files import (#4583): their names are taken in a module with files alone, so that no other loses a variable called <c>bytes</c>.</summary>
    private static readonly (string Name, string Path)[] _packagesOfFiles = [("bytes", "bytes"), ("filepath", "path/filepath"), ("fs", "io/fs"), ("sort", "sort"), ("syscall", "syscall")];

    /// <summary>The Go name of every function, by its name in the IR.</summary>
    public IReadOnlyDictionary<string, string> Names(IrModule module) {
      module = GoStringArrays.Restore(module);
      foreach (var function in module.Functions)
        this._byName[function.Name] = function;

      this.Reserve(module);
      this.FindClasses(module);
      this.FindInnerExceptions(module);
      this.NameTypes(module);
      this.NameFunctions(module);
      return this._functions;
    }

    /// <summary>The function Go runs once when the package is loaded, after the variables have their values: the initializer of the module.</summary>
    private const string Initializer = "init";

    /// <summary>Takes the names of the helpers and of what the package imports, and <see cref="Initializer"/>, which nothing else of the package may have.</summary>
    private void Reserve(IrModule module) {
      if (module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrHost operation && IrHostOperations.IsFile(operation.Op)))
        this._packageNames.UnionWith(_packagesOfFiles.Select(pair => pair.Name));

      this._hasStreams = HasStreams(module);
      if (this._hasStreams)
        this._packageNames.UnionWith([StreamPackage, .. _packagesOfFiles.Select(pair => pair.Name)]);

      this._hasDigests = HasDigests(module);
      if (this._hasDigests)
        this._packageNames.UnionWith(_packagesOfDigests.Select(path => path[(path.LastIndexOf('/') + 1)..]));

      if (module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrIntrinsic operation && IrXml.IsXml(operation.Op)))
        this._packageNames.UnionWith(GoHelpers.XmlPackages.Select(pair => pair.Name));

      this._packageNames.UnionWith(GoNaming.Keywords);
      this._packageNames.UnionWith(GoNaming.Reserved);
      this._packageNames.Add(package);
      this._packageNames.Add(Initializer);
    }

    /// <summary>A name at the level of the package that no other name there has.</summary>
    private string Take(string wanted) {
      var name = GoNaming.Free(Unhelper(wanted), this._packageNames.Contains);
      this._packageNames.Add(name);
      return name;
    }

    /// <summary>A name of the package's own for a helper the writer generates, which starts with <c>ply</c>.</summary>
    private string TakeHelper(string wanted) {
      var name = GoNaming.Free(wanted, taken => this._packageNames.Contains(taken) || GoHelpers.Has(taken));
      this._packageNames.Add(name);
      return name;
    }

    /// <summary>A name of the source that starts as the helpers do, <c>ply</c>, behind an <c>x</c>, so that no helper can take it.</summary>
    private static string Unhelper(string name) => name.StartsWith("ply", StringComparison.Ordinal) ? "x" + char.ToUpperInvariant(name[0]) + name[1..] : name;

    /// <summary>
    /// The Go name of every function. Exported functions keep their MixedCaps name. Of several with one
    /// name the function the source calls so keeps it, and the others take the next free ones once all
    /// exported names are given (#3096). Of names that differ in the underscores at their end alone, which a frontend
    /// puts there to tell its functions apart, the shortest is the one of the source; where else none is called so, nothing tells a caller which one has
    /// the name (<see cref="NameCollision"/>): Go has no overloading. An unexported one takes the
    /// next free name, the initializer of the module, which nothing calls, Go's own.
    /// </summary>
    private void NameFunctions(IrModule module) {
      var numbered = new List<(IrFunction Function, string Wanted)>();
      foreach (var group in module.Functions.Where(function => function.IsPublic && !this.IsMethod(function)).GroupBy(function => GoNaming.Function(function.Name, true), StringComparer.Ordinal)) {
        var functions = group.ToList();
        var plain = functions.MinBy(function => function.Name.Length)!;
        var first = functions.Find(function => function.Name == group.Key) ?? plain;
        if (functions.Count > 1 && first.Name != group.Key && functions.Exists(function => function.Name.TrimEnd('_') != plain.Name.TrimEnd('_')))
          this.Refuse(NameCollisionDescriptor, $"functions '{first.Name}' and '{functions[1].Name}' collide as '{group.Key}'");

        numbered.AddRange(functions.Where(function => function != first).Select(function => (function, group.Key)));
        var name = this._packageNames.Contains(group.Key) ? this.Take(group.Key) : Unhelper(group.Key);
        this._functions[first.Name] = name;
        this._packageNames.Add(name);
      }

      foreach (var (function, wanted) in numbered)
        this._functions[function.Name] = this.Take(wanted);

      foreach (var function in module.Functions.Where(function => !function.IsPublic && !this.IsMethod(function)))
        this._functions[function.Name] = function.Name == module.Initializer ? Initializer : this.Take(GoNaming.Function(function.Name, false));
    }

    /// <summary>Whether a function is the body of a method with a receiver or the signature of one of an interface, which are named with the members of their types.</summary>
    private bool IsMethod(IrFunction function) => this._contractMethods.ContainsKey(function.Name) || (this._members.TryGetValue(function.Name, out var member) && member.Method is { IsStatic: false });

    /// <summary>The names of the struct types and their fields: exported, as a caller builds and reads the values.</summary>
    private void NameTypes(IrModule module) {
      foreach (var declaration in module.Types) {
        var wanted = GoNaming.Mixed(declaration.Name, true);
        // A struct that embeds one called Error has a field of the name, which would hide the method.
        if (wanted == ErrorMethod && this._bases.Contains(declaration) && declaration is IrClassType known && IrExceptionClass.IsException(known))
          wanted = GoNaming.Free(wanted, name => name == ErrorMethod || this._packageNames.Contains(name));

        this._types[declaration] = this.Take(wanted);
        var fields = declaration switch {
          IrStructType { IsDefined: true } structure => structure.Fields,
          IrClassType type when this.IsBare(type) => type.Fields,
          _ => null
        };
        if (fields is null)
          continue;

        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields) {
          var name = GoNaming.Free(GoNaming.Mixed(field.Name, true), taken.Contains);
          taken.Add(name);
          this._fields[field] = name;
        }
      }

      this.NameMembers();
    }

    /// <summary>Refuses what the package has outside the subset: foreign functions, classes that derive from one of the library that is no exception, generic declarations.</summary>
    private void Unsupported(IrModule module) {
      if (module.ForeignFunctions.Count > 0)
        this.Refuse(FunctionUnsupportedDescriptor, $"function feature 'foreign function {module.ForeignFunctions[0].Name}' cannot be emitted as Go");

      foreach (var declaration in module.Types.Where(declaration => declaration is not IrStructType and not IrEnumType and not IrInterfaceType && !IsClass(declaration)))
        this.Refuse(TypeUnsupportedDescriptor, $"type '{declaration.Name}' ({KindOf(declaration)}) has no Go representation in profile '{profile.Name}'");
    }

    /// <summary>
    /// The type declarations: a struct for every struct type and every class, whose
    /// objects are pointers to it, with the methods that select an override; an interface for an interface; nothing for an enum, whose values are those of its underlying type.
    /// </summary>
    private IEnumerable<GoDecl> TypeDeclarations(IrModule module) {
      foreach (var declaration in module.Types) {
        var fields = declaration switch {
          IrStructType { IsDefined: true } structure => structure.Fields,
          IrClassType type when this.IsBare(type) => type.Fields,
          _ => null
        };
        this._function = declaration.Name;
        if (fields is not null)
          yield return new GoTypeDecl(this._types[declaration], new GoStructType(this.Sized([.. fields.Select(field => new GoField([this._fields[field]], this.TypeOf(this.PlaceType(field))))], declaration)));
        else if (declaration is IrClassType type && this._classes.Contains(type))
          foreach (var written in this.ClassDeclarations(type))
            yield return written;
        else if (declaration is IrInterfaceType contract)
          yield return this.InterfaceDeclaration(contract);
      }

      this._function = "";
    }

    /// <summary>The Go type of an IR type; <c>any</c> after reporting a type Go cannot carry.</summary>
    private GoExpr TypeOf(IrType type) {
      switch (type) {
        case { Kind: IrTypeKind.Bool }:
          return new GoIdent("bool");
        case { IsInteger: true } or { IsFloat: true }:
          return new GoIdent(GoHelpers.GoName(type));
        case { IsString: true }:
          return new GoIdent("string");
        case { IsBigInt: true }:
          return new GoStar(BigType);
        case { Element: { } element } when IsSlice(type):
          return new GoArrayType(null, this.TypeOf(element));
        case { IsList: true, Element: { } element }:
          return this.ListTypeOf(element);
        case var _ when IsMap(type):
          return this.MapTypeOf(type);
        case { IsFunction: true, Signature: { } signature }:
          return new GoFuncType([.. signature.Parameters.Select((_, index) => new GoField([], this.TypeOf(this.ParameterType(type, index))))],
            signature.Result == IrType.Void ? [] : [new GoField([], this.TypeOf(this.ResultType(type)))]);
        case { IsOptional: true, Underlying: { } held } when IsOptionalReference(type):
          return this.OptionalTypeOf(held);
        case { IsStruct: true, Declaration: { } declaration } when this._types.TryGetValue(declaration, out var name):
          return new GoIdent(name);
        case { IsVariant: true }:
        case { IsObject: true } when IsRoot(type):
          return new GoIdent("any");
        case { IsObject: true } when IsError(type):
          return new GoIdent("error");
        case { IsObject: true } when IrHostFiles.IsFile(type):
          return this.FileType(type);
        case { IsObject: true } when type == IrHostDigests.DigestType:
          return Member("hash", "Hash");
        case { IsObject: true } when IsXml(type):
          return this.XmlType(type);
        case { IsObject: true, Declaration: { } declaration } when IsClass(declaration) && this._types.TryGetValue(declaration, out var name):
          return new GoStar(new GoIdent(name));
        case { InterfaceType: { } contract }:
          return new GoIdent(this._types[contract]);
        case { UnionType: { } union }:
          return this.UnionTypeOf(union);
        case { IsLazySequence: true, Element: { } produced }:
          return this.SequenceTypeOf(produced);
        case { IsStream: true } when type.Element == IrType.U8:
          return StreamType(type);
        case { IsCursor: true, Element: { } stepped }:
          return new GoStar(new GoInstance(this.Helper(GoHelpers.Cursor), [this.TypeOf(stepped)]));
        default:
          this.Refuse(TypeUnsupportedDescriptor, $"type '{type}' has no Go representation in profile '{profile.Name}'");
          return new GoIdent("any");
      }
    }

    /// <summary>A constant of the package: <c>const</c> for a value, an unexported <c>var</c> slice for a table, eight elements to a line.</summary>
    private GoDecl Constant(IrModuleConst constant) {
      this._function = constant.Name;
      var name = this._constants[constant.Name];
      GoDecl declaration;
      if (constant.Type.IsString) {
        declaration = new GoConstDecl(new GoValueSpec([name], null, [this.Text(constant.Strings.Count > 0 ? constant.Strings[0] : "")]));
      } else if (constant.Type.IsArray && constant.Values.Count + constant.Strings.Count == 0) {
        declaration = new GoVarDecl(new GoValueSpec([name], null, [this.EmptyArray(constant.Type)]));
      } else if (constant.Type.Element is { IsString: true }) {
        declaration = new GoVarDecl(new GoValueSpec([name], null, [new GoComposite(this.TypeOf(constant.Type), [.. constant.Strings.Select(this.Text)]) { PerLine = 4 }]));
      } else if (constant.Type.Element is not { } element) {
        declaration = new GoConstDecl(new GoValueSpec([name], this.TypeOf(constant.Type), [this.Literal(constant.Type, constant.Values.Count > 0 ? constant.Values[0] : 0)]));
      } else {
        declaration = new GoVarDecl(new GoValueSpec([name], null, [new GoComposite(this.TypeOf(constant.Type), [.. constant.Values.Select(value => this.Literal(element, value))]) { PerLine = 8 }]));
      }

      this._function = "";
      return declaration;
    }

    /// <summary>
    /// A global of the package: a <c>var</c> with its initializer, which Go runs before any function
    /// of the package; the initializer is static (<see cref="IrGlobal"/>), so the order Go chooses cannot be observed.
    /// A value that needs statements is the result of a function literal called there (#3095): Go counts
    /// what the literal names for the order, so a global that reads this one finds the finished value.
    /// </summary>
    private GoDecl Global(IrGlobal global) {
      this.BeginFunction(null);
      var name = this._globals[global];
      if (global.Initializer is not { } initializer)
        return global.Type.IsBigInt ? new GoVarDecl(new GoValueSpec([name], null, [this.Zero(global.Type)])) : new GoVarDecl(new GoValueSpec([name], this.TypeOf(this.PlaceType(global)), []));

      var value = this.Expression(this.As(initializer, this.PlaceType(global)));
      if (this._prelude.Count > 0)
        value = Call(new GoFuncLit(new GoFuncType([], [new GoField([], this.TypeOf(this.PlaceType(global)))]), new GoBlock([.. this._prelude, new GoReturn([value])])));

      return new GoVarDecl(new GoValueSpec([name], this.TypeOf(this.PlaceType(global)), [value]));
    }

  }

}
