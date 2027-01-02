using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.JavaScript.Passes;
using Polypiler.Core.Backends.JavaScript.Printing;
using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.JavaScript;

/// <summary>
/// Emits one file per IR module, for the JavaScript a <see cref="JavaScriptProfile"/> names. Every
/// operation is written so that JavaScript reproduces it exactly, and every construct is chosen from
/// the <see cref="JavaScriptCapabilities"/>: what the level has is written as it is, what it lacks
/// is written as its replacement.
/// <para>
/// Integers of up to 32 bits are numbers: <c>| 0</c> and <c>Math.imul</c> for <c>i32</c>,
/// <c>&gt;&gt;&gt; 0</c> for <c>u32</c>, masks and sign-extending shifts for the 8- and 16-bit types.
/// Integers of 64 bits are <c>BigInt</c>s cut to size with <c>BigInt.asIntN</c> and
/// <c>BigInt.asUintN</c>; below ECMAScript 2020 they are objects <c>{ hi, lo }</c> of two unsigned
/// 32-bit halves, computed by the library's helpers on the limbs (O0075), which never leave the
/// integers a number holds exactly. A <c>double</c> is a number as it is; every <c>float</c> operation is rounded to binary32
/// with <c>Math.fround</c> or its replacement, which is exact because a double holds the sum,
/// difference, product and quotient of two binary32 numbers precisely enough to round once. Arrays
/// are typed arrays where the profile has them and plain arrays where it has not, and the constants
/// of the module are declared in front of its functions. The operations that can trap or need more
/// than an expression go through small helper functions, of which a module carries exactly the ones
/// it uses.
/// </para>
/// </summary>
public static partial class JavaScriptEmitter {

  /// <summary>The code for an IR construct that has neither a native form nor a replacement in the chosen profile.</summary>
  public const string Inexpressible = "PLY1152";

  /// <summary>The registered diagnostic of <see cref="Inexpressible"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InexpressibleDescriptor = new(Inexpressible, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "javascript.backend.profile");

  /// <summary>
  /// Every helper a module can carry, by its name, with its licence and the source it is copied from:
  /// Polypiler's own code, released for outputs under <see cref="EmittedHelper.OwnLicence"/>. A
  /// portable floating-point implementation a module carries is looked up in <see cref="FloatOperationSources.Origin"/>.
  /// </summary>
  public static IReadOnlyDictionary<string, (string Licence, string Origin)> HelperOrigins { get; }
    = JavaScriptHelpers.Order.ToDictionary(name => name, _ => (EmittedHelper.OwnLicence, EmittedHelper.OriginOf(JavaScriptHelpers.Folder)), StringComparer.Ordinal);

  /// <summary>Emits the module as <c>&lt;name&gt;.mjs</c>, an ES module of ECMAScript 2022 exporting every public function.</summary>
  /// <param name="module">A module that <see cref="IrVerifier"/> accepts.</param>
  /// <returns>The generated file.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module) => Emit(module, JavaScriptProfile.Default);

  /// <summary>
  /// Emits the module for a profile: as <c>&lt;name&gt;.mjs</c>, <c>&lt;name&gt;.cjs</c> or
  /// <c>&lt;name&gt;.js</c> by its module format, holding every public function.
  /// </summary>
  /// <param name="module">A module that <see cref="Check"/> accepts for the profile.</param>
  /// <param name="profile">The JavaScript to write.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <returns>The generated file.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be expressed in the profile.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module, JavaScriptProfile profile, JavaScriptCapabilities? capabilities = null)
    => Emit(module, profile, FloatMode.Accurate, capabilities);

  /// <summary>
  /// Emits the module for a profile and a floating-point mode. The header names the profile and, where
  /// the module calls a native function with an <c>ulp(n)</c> contract, each such function with the
  /// comparison bound of ADR 0005; in <see cref="FloatMode.Strict"/> it says that the results are the
  /// same bits on every target. The tree is printed as the emitter built it, without the target
  /// passes; the overload that takes <see cref="TargetPassOptions"/> runs them, as <c>translate</c> does.
  /// </summary>
  /// <param name="module">A module, legalized for the profile and the mode, that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The JavaScript to write.</param>
  /// <param name="mode">The floating-point mode.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <returns>The generated file.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be expressed in the profile.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module, JavaScriptProfile profile, FloatMode mode, JavaScriptCapabilities? capabilities = null)
    => Emit(module, profile, mode, capabilities, TargetPassOptions.None).Files;

  /// <summary>
  /// Emits the module for a profile and a floating-point mode: builds its syntax tree, runs the target
  /// passes the options let run (<see cref="JavaScriptTargetPasses.Pipeline"/>) and prints the tree.
  /// </summary>
  /// <param name="module">A module, legalized for the profile and the mode, that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The JavaScript to write.</param>
  /// <param name="mode">The floating-point mode.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <param name="passes">Which target passes run.</param>
  /// <returns>The generated file and what the passes changed.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be expressed in the profile.</exception>
  public static TargetEmission Emit(IrModule module, JavaScriptProfile profile, FloatMode mode, JavaScriptCapabilities? capabilities, TargetPassOptions passes) {
    var ((program, applications), helpers) = Built(module, profile, mode, capabilities, passes);
    return new([new GeneratedFile(module.Name + profile.Extension, JavaScriptPrinter.Print(program, profile)) { Helpers = Measured(program, helpers) }], applications);
  }

  /// <summary>
  /// The syntax tree of the module for a profile and a floating-point mode, after the target passes
  /// the options let run: what <see cref="Emit(IrModule, JavaScriptProfile, FloatMode, JavaScriptCapabilities?, TargetPassOptions)"/> prints.
  /// </summary>
  /// <param name="module">A module, legalized for the profile and the mode, that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The JavaScript to write.</param>
  /// <param name="mode">The floating-point mode.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <param name="passes">Which target passes run.</param>
  /// <returns>The tree and what the passes changed.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be expressed in the profile.</exception>
  public static TargetPipelineResult<JsProgram> Build(IrModule module, JavaScriptProfile profile, FloatMode mode, JavaScriptCapabilities? capabilities, TargetPassOptions passes)
    => Built(module, profile, mode, capabilities, passes).Result;

  /// <summary>What <see cref="Build"/> gives, with the helpers the module carried before the target passes, their texts still empty.</summary>
  private static (TargetPipelineResult<JsProgram> Result, IReadOnlyList<HelperText> Helpers) Built(IrModule module, JavaScriptProfile profile, FloatMode mode, JavaScriptCapabilities? capabilities, TargetPassOptions passes) {
    ArgumentNullException.ThrowIfNull(passes);
    var table = capabilities ?? JavaScriptCapabilities.Standard;
    module = SequenceFusion.Run(module);
    var problems = IrVerifier.Verify(module);
    if (problems.Count == 0)
      module = ReferenceLegalization.Exported(module);

    var writer = new Writer(profile, table, mode) { Naming = problems.Count > 0 ? new([], new HashSet<string>(), true) : Named(module, profile, table, mode) };
    var program = problems.Count > 0 ? null : writer.Module(module);
    if (problems.Concat(writer.Problems).FirstOrDefault() is { } problem)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {problem.Message}.", nameof(module));

    return (JavaScriptTargetPasses.Pipeline.Run(program!, profile, passes), writer.Helpers);
  }

  /// <summary>
  /// The helpers of a file, measured in its statements at the level of the module, each printed on its
  /// own without the lines in front of it: the same text whether the file is a module or a script that
  /// indents them. A helper the target passes inlined everywhere and removed is still listed, as code
  /// of it is in the file, with no text of its own.
  /// </summary>
  private static IReadOnlyList<EmittedHelper> Measured(JsProgram program, IReadOnlyList<HelperText> helpers) {
    var statements = JavaScriptTargetPasses.ModuleScope(program).Select(statement => (Name: Declared(statement), Text: JavaScriptPrinter.Print(statement with { Leading = JsTrivia.None }))).ToList();
    var texts = statements.Where(statement => statement.Name is not null).GroupBy(statement => statement.Name!).ToDictionary(group => group.Key, group => string.Concat(group.Select(statement => statement.Text)));
    return EmittedHelper.Measure([.. helpers.Select(helper => helper with { Text = texts.GetValueOrDefault(helper.Name, "") })], string.Concat(statements.Select(statement => statement.Text)));
  }

  /// <summary>The name a statement at the level of the module declares, or <see langword="null"/>.</summary>
  private static string? Declared(JsStatement statement) => statement switch {
    JsFunctionDeclaration function => function.Name,
    JsVariableDeclaration { Declarators: [var declarator] } => declarator.Name,
    _ => null
  };

  /// <summary>Says why a module cannot be emitted for a profile.</summary>
  /// <param name="module">The module.</param>
  /// <param name="profile">The JavaScript to write.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <returns>
  /// The findings of <see cref="IrVerifier"/> for an ill-typed module; otherwise one
  /// <see cref="Inexpressible"/> per construct the profile neither has nor has a replacement for.
  /// Empty when the module can be emitted.
  /// </returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module, JavaScriptProfile profile, JavaScriptCapabilities? capabilities = null) {
    if (AlternativeSelection.Refusals(module, "JavaScript") is { Count: > 0 } alternatives)
      return alternatives;

    module = SequenceFusion.Run(module);
    var problems = IrVerifier.Verify(module);
    if (problems.Count > 0)
      return problems;

    // A volatile access is Atomics.load or Atomics.store on an integer typed array (#2051); where the profile has neither
    // or the element is no integer, a plain read of a typed array's element might be made once for a whole loop.
    var table = capabilities ?? JavaScriptCapabilities.Standard;
    var volatiles = IrVolatileTypes.Of(module).Where(use => !HasVolatileAccess(use.Type, profile, table)).ToList();
    if (volatiles.Count > 0)
      return [.. volatiles.Select(use => InexpressibleDescriptor.At($"'volatile access through {use.Type}' cannot be expressed in JavaScript profile '{profile.LevelName}'") with { Cause = $"function {use.Function}" })];

    // JavaScript has no reference to storage: a parameter passed by reference is a box of two closures
    // (#1997, ADR 0013), which a caller outside the module cannot pass to an exported function.
    var exported = ReferenceLegalization.UnexportableReferences(module);
    if (exported.Count > 0)
      return [.. exported.Select(function => InexpressibleDescriptor.At($"'ref or out parameter of an exported function' cannot be expressed in JavaScript profile '{profile.LevelName}'") with { Cause = $"function {function}" })];

    module = ReferenceLegalization.Exported(module);

    // The bit casts, checked reinterpretations and overlay unions of #375 have no target form yet (docs/reference/overlays.md).
    var overlays = IrOverlays.Of(module);
    if (overlays.Count > 0)
      return [.. overlays.Select(name => InexpressibleDescriptor.At($"'bit cast or overlay union' cannot be expressed in JavaScript profile '{profile.LevelName}'") with { Cause = $"in {name}" })];
    // The packed records and packed loads and stores of #377 have no target form yet (docs/reference/packed-bit-fields.md).
    var packed = IrPackedFields.Of(module);
    if (packed.Count > 0)
      return [.. packed.Select(name => InexpressibleDescriptor.At($"'packed bit field' cannot be expressed in JavaScript profile '{profile.LevelName}'") with { Cause = $"in {name}" })];

    // The streams of #378 have no target form yet (docs/reference/streams.md).
    var streams = IrStreams.Of(module);
    if (streams.Count > 0)
      return [.. streams.Select(name => InexpressibleDescriptor.At($"'stream' cannot be expressed in JavaScript profile '{profile.LevelName}'") with { Cause = $"in {name}" })];

    // A map or a set in the JVM's order (#2777) has no form here; the C# backend keeps it.
    var csharpOnly = IrCollections.CSharpOnlyKeyed(module);
    if (csharpOnly.Count > 0)
      return [.. csharpOnly.Select(item => InexpressibleDescriptor.At($"'{item.Construct}' cannot be expressed in JavaScript profile '{profile.LevelName}'") with { Cause = $"in {item.Name}" })];

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return [.. digests.Select(name => InexpressibleDescriptor.At($"'a digest' cannot be expressed in JavaScript profile '{profile.LevelName}'") with { Cause = $"in {name}" })];

    var writer = new Writer(profile, capabilities ?? JavaScriptCapabilities.Standard);
    writer.Module(module);
    return writer.Problems;
  }

  /// <summary>
  /// The source of every helper as a profile has it, in the order a module lists them: what a module
  /// that calls the helper declares, read into the syntax tree and printed back.
  /// </summary>
  /// <param name="profile">The profile.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <returns>Each helper's name and source.</returns>
  public static IReadOnlyList<(string Name, string Source)> HelperSources(JavaScriptProfile profile, JavaScriptCapabilities? capabilities = null) {
    var table = capabilities ?? JavaScriptCapabilities.Standard;
    return [.. JavaScriptHelpers.Sources(name => table.Has(name, profile))];
  }

  /// <summary>The typed array that stores the elements of an array type, which is also the name of its capability.</summary>
  private static string Storage(IrType element) => element.Kind switch {
    IrTypeKind.I8 => "Int8Array",
    IrTypeKind.U8 => "Uint8Array",
    IrTypeKind.I16 => "Int16Array",
    IrTypeKind.U16 => "Uint16Array",
    IrTypeKind.I32 => "Int32Array",
    IrTypeKind.U32 => "Uint32Array",
    IrTypeKind.I64 => "BigInt64Array",
    IrTypeKind.U64 => "BigUint64Array",
    IrTypeKind.F32 => "Float32Array",
    _ => "Float64Array"
  };

  /// <summary>
  /// Whether a profile writes the accesses through a volatile view as <c>Atomics.load</c> and <c>Atomics.store</c>
  /// (#2051): the profile has both and stores the element type in a typed array of integers - up to 32 bits, or
  /// 64 bits in a <c>BigInt64Array</c> where the profile has one. <c>Atomics</c> takes no floating-point array.
  /// </summary>
  internal static bool HasVolatileAccess(IrType view, JavaScriptProfile profile, JavaScriptCapabilities capabilities) {
    var element = view.Element!.Representation;
    return element.IsInteger && capabilities.Has("Atomics.load", profile) && capabilities.Has("Atomics.store", profile) && capabilities.Has(Storage(element), profile);
  }

  /// <summary>A declaration of a helper, marked as one so that the target passes may inline or remove it.</summary>
  private static JsStatement AsHelper(JsStatement statement) => statement switch {
    JsFunctionDeclaration function => function with { IsHelper = true },
    JsVariableDeclaration variable => variable with { IsHelper = true },
    _ => statement
  };

  /// <summary>A 64-bit integer as the object of its two unsigned halves.</summary>
  private static JsObject Pair(ulong bits) => Halves(Number((bits >> 32).ToString(CultureInfo.InvariantCulture)), Number((bits & 0xFFFFFFFF).ToString(CultureInfo.InvariantCulture)));

  /// <summary>The object of two halves.</summary>
  private static JsObject Halves(JsExpression high, JsExpression low) => new([new JsProperty("hi", high), new JsProperty("lo", low)]);

  /// <summary>A number as the emitter spells it, which the printer keeps.</summary>
  private static JsNumber Number(string spelled) => new(JavaScriptLiterals.ParseNumber(spelled)!.Value) { Raw = spelled };

  /// <summary>An integer as its digits.</summary>
  private static JsNumber Number(Int128 value) => Number(value.ToString(CultureInfo.InvariantCulture));

  private static JsIdentifier Id(string name) => new(name);

  /// <summary>The descriptor of a property that reads a variable of the module whenever it is read (#3783): <c>{ enumerable: true, get: function () { return name; } }</c>.</summary>
  private static JsObject Getter(string name)
    => new([new JsProperty("enumerable", Id("true")), new JsProperty("get", new JsFunctionExpression(null, [], new JsBlock([new JsReturn(Id(name))])))]);

  /// <summary>A name with the members read from it, such as <c>Math.imul</c> or <c>BigInt.asIntN</c>.</summary>
  private static JsExpression Dotted(string path) {
    var parts = path.Split('.');
    JsExpression result = Id(parts[0]);
    foreach (var part in parts.Skip(1))
      result = new JsMember(result, part);

    return result;
  }

  /// <summary>A call of a function of the library or of a name, such as <c>Math.fround(x)</c>.</summary>
  private static JsCall Invoke(string callee, params IEnumerable<JsExpression> arguments) => new(Dotted(callee), [.. arguments]);

  private static JsBinary Infix(JsExpression left, string op, JsExpression right) => new(left, op, right);

  private static JsParenthesized Parenthesized(JsExpression inner) => new(inner);

  /// <summary>An expression as an operand: in parentheses unless it is one already.</summary>
  private static JsExpression Operand((JsExpression Node, bool Atomic) written) => written.Atomic ? written.Node : Parenthesized(written.Node);

  /// <summary>
  /// A floating-point number as a literal that reads back as exactly that number: the shortest digits
  /// that identify the double. A binary32 number is widened first, which changes nothing about it.
  /// </summary>
  private static JsNumber Literal(double value) => new(value);

  private sealed partial class Writer {

    /// <summary>The variable a postfix step of a local keeps the old value in; a function that needs it declares it.</summary>
    private const string Previous = "$p";

    private static JsObject Zero64 => Halves(Number("0"), Number("0"));

    private readonly JavaScriptProfile _profile;
    private readonly JavaScriptCapabilities _capabilities;
    private readonly FloatMode _mode;
    private readonly HashSet<string> _reserved;
    private readonly HashSet<string> _used = [];
    private readonly List<string> _exported = [];

    /// <summary>The exported globals the module writes after loading, which a CommonJS module or a script hands out by a getter, live as an ES binding is (#3783).</summary>
    private readonly HashSet<string> _live = [];

    /// <summary>The exports of an ES module that have another name in the module (#3783), written behind it.</summary>
    private readonly List<JsExportName> _exportNames = [];

    /// <summary>The name an importer reads each value of <see cref="_exported"/> by, where the module calls it otherwise (#3783).</summary>
    private readonly Dictionary<string, string> _handedOutAs = [];

    private string HandedOut(string name) => this._handedOutAs.GetValueOrDefault(name, name);

    /// <summary>
    /// A declaration of a value of the module as the module exports it (#3783): an ES module's own export, or a name the CommonJS module or
    /// the script hands out, by a getter where the module writes it after loading.
    /// </summary>
    private JsStatement Exporting(bool isPublic, string source, string name, JsStatement declaration, bool live) {
      if (!isPublic)
        return declaration;

      // A parameter or a local hides the name inside a function, so the module calls the value otherwise and exports it under its own name.
      var exported = this.Name(source);
      if (this._profile.Module == JavaScriptModuleFormat.Esm) {
        if (name == exported)
          return new JsExport(declaration);

        this._exportNames.Add(new JsExportName(name, exported));
        return declaration;
      }

      this._exported.Add(name);
      if (name != exported)
        this._handedOutAs[name] = exported;
      if (live)
        this._live.Add(name);
      return declaration;
    }

    private readonly HashSet<string> _refused = [];
    private readonly List<Diagnostic> _problems = [];
    private readonly Dictionary<string, IrLocal> _taken = [];
    private readonly Dictionary<IrLocal, string> _renamed = [];

    /// <summary>What a name of a function the body calls stands for among the names taken: no local.</summary>
    private static readonly IrLocal CalledFunction = new("function", IrType.Void);

    /// <summary>The names of the functions and constants of the module, which no renamed local may take.</summary>
    private readonly HashSet<string> _members = [];

    /// <summary>Every name a <c>let</c> of the function being written may not take when it is renamed.</summary>
    private readonly HashSet<string> _names = [];
    private object _construct = "the module";
    private bool _previous;
    private bool _halves;

    public Writer(JavaScriptProfile profile, JavaScriptCapabilities capabilities, FloatMode mode = FloatMode.Accurate) {
      this._profile = profile;
      this._mode = mode;
      this._capabilities = capabilities;
      this._reserved = [.. JavaScriptWords.Reserved, .. capabilities.Globals(), .. JavaScriptHelpers.ErrorOrder];
      if (profile.Module == JavaScriptModuleFormat.Cjs)
        this._reserved.Add("exports");
    }

    /// <summary>What the profile cannot express of the module written; empty when it can express all of it.</summary>
    public IReadOnlyList<Diagnostic> Problems => this._problems;

    /// <summary>Whether a 64-bit integer is a pair of halves, because the profile has no <c>BigInt</c>.</summary>
    private bool Halves => !this.Native("BigInt");

    /// <summary>Whether elements of a type are kept in the typed array of their type: a BigInt of no bound has none, and is kept in an Array (#2383).</summary>
    private bool TypedStorage(IrType element) => !element.IsBigInt && !element.IsUnion && !element.IsVariant && !Referenced(element) && this.Native(Storage(element));

    /// <summary>Whether an element is a reference - an object, an array, a list or one of them that may be null - which only an Array holds.</summary>
    private static bool Referenced(IrType element) => IrType.Array(element).IsReferenceArray;

    /// <summary>The keyword that declares a variable.</summary>
    private string Let => this.Native("let") ? "let" : "var";

    /// <summary>
    /// Whether the profile has a capability. One it lacks and has no replacement for is reported
    /// against the construct being written.
    /// </summary>
    private bool Native(string name) {
      if (this._capabilities.Has(name, this._profile))
        return true;

      if (this._capabilities[name].Replacement is not null)
        return false;

      var what = this._construct switch {
        IrBinary binary => binary.Op.ToString(),
        IrUnary unary => unary.Op.ToString(),
        IrIntrinsic intrinsic => intrinsic.Op.ToString(),
        string text => text,
        _ => this._construct.GetType().Name[2..]
      };
      if (this._refused.Add(what))
        this._problems.Add(InexpressibleDescriptor.At($"'{what}' cannot be expressed in JavaScript profile '{this._profile.LevelName}'"));

      return false;
    }

    /// <summary>
    /// The file: the header, then the helpers the module uses, the helpers of its structs, its
    /// constants and its functions, packaged as the module format says - an ES module that exports
    /// its public functions, a CommonJS module that assigns them to <c>exports</c>, or a script whose
    /// function expression returns them to a global.
    /// </summary>
    /// <summary>The helpers and portable implementations <see cref="Module"/> put into the module, their texts still empty; none before it ran.</summary>
    public IReadOnlyList<HelperText> Helpers { get; private set; } = [];

    public JsProgram Module(IrModule module) {
      this._module = module;
      this.ForeignProblems(module);
      this._members.UnionWith(module.ForeignFunctions.Select(function => this.Name(function.Name)));
      this.CountGenerics(module);
      this.NameGlobals(module);
      this.NameClasses(module);
      this.NameExceptions(module);
      this.NameEnums(module);
      var functions = new List<JsStatement>();
      this._members.UnionWith(module.Functions.Select(function => this.Name(function.Name)).Concat(module.Constants.Select(constant => this.Name(constant.Name))));
      this._members.UnionWith(module.Types.OfType<IrClassType>().Select(type => this.Name(type.Name)));
      var copied = module.Implementations.Select(pair => pair.Function).ToHashSet();
      foreach (var function in module.Functions.Where(function => !this.IsMember(function) && !this.Naming.Skipped.Contains(function.Name))) {
        // A function legalization copied in from the libraries is a helper, which the target passes may inline or remove.
        functions.Add(copied.Contains(function.Name) ? AsHelper(this.Function(function)) : this.Function(function));
        this.Declarations[function.Name] = [functions[^1]];
      }

      // A class follows the class it derives from, which extends evaluates.
      var classes = new List<JsStatement>();
      foreach (var type in module.Types.OfType<IrClassType>().Where(type => !this.Naming.Skipped.Contains(type.Name)).OrderBy(type => type.Lineage.Count())) {
        var declared = this.Class(type, module);
        classes.AddRange(declared);
        this.Declarations[type.Name] = declared;
      }

      // A portable implementation the legalization copied in is a helper: code of Polypiler's own the module carries.
      var helpers = module.Implementations.Select(pair => ImplementationSources.Helper(this.Name(pair.Function), pair.Implementation, "")).ToList();

      // The initializers of the globals call helpers as well, which have to be known before they are declared.
      var globals = this.Globals(module);
      this._construct = "the module";
      var structs = this.StructHelpers();
      var body = new List<JsStatement>(this.Bindings(module));
      foreach (var (name, statements) in JavaScriptHelpers.For(this._used, this.Native)) {
        body.AddRange(statements.Select((statement, index) => AsHelper(index == 0 ? statement with { Leading = JsTrivia.Blank } : statement)));
        var (licence, origin) = HelperOrigins[name];
        helpers.Add(new(name, name, licence, origin, ""));
      }

      this.Helpers = helpers;

      body.AddRange(structs);
      body.AddRange(this.Tables());
      body.AddRange(this.Enums(module));
      foreach (var constant in module.Constants) {
        var keyword = this.Native("const") ? "const" : "var";
        JsStatement declaration = new JsVariableDeclaration(keyword, [new JsDeclarator(this.Name(constant.Name), this.Value(constant))]);
        body.Add(this.Exporting(constant.IsPublic, constant.Name, this.Name(constant.Name), declaration, false) with {
          Leading = constant == module.Constants[0] ? JsTrivia.Blank : JsTrivia.None
        });
      }

      body.AddRange(globals);
      body.AddRange(classes);
      body.AddRange(functions);
      body.AddRange(module.ForeignFunctions.Where(function => this._profile.Bindings.ContainsKey(function.Library)).Select(this.ForeignFunction));

      // The initializer of the module runs when it is loaded, once everything it uses is declared (#1365).
      if (module.Initializer is { } initializer)
        body.Add(new JsExpressionStatement(new JsCall(Id(this.Name(initializer)), [])) { Leading = JsTrivia.Blank });

      var header = new List<string> {
        $"{module.Name}: generated by polypiler. Change the source, not this file.",
        $"JavaScript profile: {this._profile}."
      };
      if (EmittedHelper.HeaderLine(helpers.Select(helper => helper.Licence)) is { } licences)
        header.Add(licences);

      header.AddRange(FloatManifest.Lines(module, this._mode, NativeAccuracy.Node));
      header.AddRange(Caveats(module));
      if (this._halves)
        header.Add("A 64-bit integer is an object { hi, lo }: its upper and its lower 32 bits, each as an unsigned number.");

      if (this._pointers)
        header.Add("A pointer is a region { a, o, n, s, k } and a byte offset in it: two variables, or [region, offset] where it is passed.");

      if (module.ForeignFunctions.Count > 0)
        header.Add("A native function is the function of its symbol in the binding module of its library, which nothing here verifies.");

      if (this._structs)
        header.Add("A struct is an object of its fields, copied wherever the place it is read from can still be used.");

      if (this._underscored)
        header.Add("Private members are '_'-prefixed properties at this level.");

      if (this._opened)
        header.Add("A private member that code outside its class uses is a '_'-prefixed property.");

      header.AddRange(ImplementationSources.Notices(module.Implementations.Select(pair => pair.Implementation).Concat(module.Inlined)));

      var strict = new JsExpressionStatement(new JsString("use strict"));
      switch (this._profile.Module) {
        case JavaScriptModuleFormat.Esm:
          this.Native("export");
          body.AddRange(this._exportNames.Select((export, index) => export with { Leading = index == 0 ? JsTrivia.Blank : JsTrivia.None }));
          return new JsProgram(header, body, true);
        case JavaScriptModuleFormat.Cjs:
          List<JsStatement> exports = [.. this._exported.Select((name, index) => new JsExpressionStatement(this._live.Contains(name)
              ? new JsCall(new JsMember(Id("Object"), "defineProperty"), [Id("exports"), new JsString(this.HandedOut(name)), Getter(name)])
              : new JsAssignment(new JsMember(Id("exports"), this.HandedOut(name)), "=", Id(name))) {
            Leading = index == 0 ? JsTrivia.Blank : JsTrivia.None
          })];
          return new JsProgram(header, [strict, .. body, .. exports], false);
        default:
          // An empty body still leaves its line, which the blank line before the result follows.
          JsExpression members = new JsObject([.. this._exported.Where(name => !this._live.Contains(name)).Select(name => new JsProperty(this.HandedOut(name), Id(name)))]) { Multiline = true };
          if (this._live.Count > 0)
            members = new JsCall(new JsMember(Id("Object"), "defineProperties"), [members, new JsObject([.. this._exported.Where(this._live.Contains).Select(name => new JsProperty(this.HandedOut(name), Getter(name)))]) { Multiline = true }]);
          var result = new JsReturn(members) {
            Leading = new JsTrivia(body.Count == 0 ? 2 : 1, [])
          };
          var function = new JsFunctionExpression(null, [], new JsBlock([strict, .. body, result]));
          return new JsProgram(header, [new JsVariableDeclaration("var", [new JsDeclarator(this._profile.Global!, new JsCall(Parenthesized(function), []))])], false);
      }
    }

    /// <summary>
    /// The value of a constant of the module. A table is an array built once from its elements,
    /// eight to a line when it has more than that.
    /// </summary>
    private JsExpression Value(IrModuleConst constant) {
      if (constant.Type.Representation == IrType.String)
        return new JsString(constant.Strings[0]);

      if (constant.Type.Element?.Representation == IrType.String)
        return new JsArray([.. constant.Strings.Select(text => new JsString(text))]) { Tabulated = true };

      if (constant.Type.Element is not { } element)
        return this.Constant(constant.Type, constant.Values[0]).Node;

      var elements = constant.Values.Select(value => this.Constant(element, value).Node).ToList();
      return this.ArrayOf(element, elements, true);
    }

    /// <summary>An array of the given elements: the typed array of the element type, or a plain array where the profile has none.</summary>
    private JsExpression ArrayOf(IrType element, IReadOnlyList<JsExpression> elements, bool tabulated = false) {
      var array = new JsArray(elements) { Tabulated = tabulated };
      return this.TypedStorage(element) ? new JsNew(Id(Storage(element)), [array]) : array;
    }

    /// <summary>The zero of an element type, which a new or a cleared array holds.</summary>
    private JsExpression Zero(IrType element) => element.IsFunction ? new JsNull() : !element.IsLong ? Number("0") : this.Halves ? Zero64 : new JsBigInt(0);

    /// <summary>What a value of an IR type is in JavaScript, as the header of a function states it.</summary>
    private string Describe(IrType type) {
      switch (type.Kind) {
        case IrTypeKind.Void:
          return "void";
        case IrTypeKind.Bool:
          return "boolean";
        case IrTypeKind.Array:
          return !type.Element!.IsStruct && !type.Element.IsString && !type.Element.IsFunction && !type.Element.IsVariant && this.TypedStorage(type.Element!) ? Storage(type.Element!) : $"Array<{this.Describe(type.Element!)}>";
        case IrTypeKind.String:
          return "string";
        case IrTypeKind.Function:
          return "function";
        case IrTypeKind.Struct:
          return type.Declaration!.Name;
        case IrTypeKind.Optional:
          // An optional of several missing values names each one it holds (#2029).
          return this.Describe(type.Underlying!) + " | " + IrMissings.Spell(type.Missing).Replace("|", " | ", System.StringComparison.Ordinal);
        case IrTypeKind.Object:
          return this.Name(type.Declaration!.Name);
        case IrTypeKind.Span or IrTypeKind.ReadOnlySpan or IrTypeKind.Memory or IrTypeKind.ReadOnlyMemory:
          return this.DescribeView(type);
        case IrTypeKind.Pointer:
          return "[region, offset]";
        case IrTypeKind.List:
          return $"Array<{this.Describe(type.Element!)}>";
        case IrTypeKind.Map:
          return $"Map<{this.Describe(type.Key!)}, {this.Describe(type.Element!)}>";
        case IrTypeKind.Set:
          return $"Set<{this.Describe(type.Element!)}>";
        case IrTypeKind.Sequence:
          return $"{(this.Native("Symbol.iterator") ? "Iterable" : "{ $iterator() }")}<{this.Describe(type.Element!)}>";
        case IrTypeKind.Cursor:
          return $"{{ it: Iterator<{this.Describe(type.Element!)}>, value }}";
        case IrTypeKind.Async:
          return $"Promise<{this.Describe(type.Element!)}>";
        case IrTypeKind.BigInt:
          this.RequireBigInt();
          return "bigint";
        case IrTypeKind.Variant:
          return "[tag, value]";
        case IrTypeKind.Union:
          return this.DescribeUnion(type.UnionType!);
        case IrTypeKind.I64 or IrTypeKind.U64:
          if (!this.Halves)
            return "bigint";

          this._halves = true;
          return "{ hi, lo }";
        default:
          return "number";
      }
    }

    /// <summary>An integer as a literal of its type: a number, or for 64 bits a <c>BigInt</c> or the pair of its halves.</summary>
    private JsExpression Literal(IrType type, Int128 value) {
      if (!type.IsLong)
        return Number(value);

      return this.Halves ? Pair(unchecked((ulong)value)) : new JsBigInt((System.Numerics.BigInteger)value);
    }

    /// <summary>A constant as a literal of its type; it is an operand as it stands unless it is negative.</summary>
    private (JsExpression Node, bool Atomic) Constant(IrType type, long value) {
      if (this.Member(type, value) is { } member)
        return (member, true);

      if (type.Representation == IrType.Bool)
        return (new JsBoolean(value != 0), true);

      if (type.IsFloat) {
        var literal = JavaScriptEmitter.Literal(IrOperators.Float(type, value));
        return (literal, !JavaScriptPrinter.IsNegative(literal.Value));
      }

      var number = IrOperators.Number(type, value);
      var node = this.Literal(type, number);
      return (node, number >= 0 || node is JsObject);
    }

    /// <summary>
    /// A function under a comment that states what crosses its boundary: integers of up to 32 bits
    /// are numbers, those of 64 bits are <c>BigInt</c>s or pairs of halves, arrays are typed or plain.
    /// </summary>
    private JsStatement Function(IrFunction function) {
      this._construct = $"the function '{function.Name}'";
      var name = this.DeclaredName(function.Name);
      var signature = this.Signature(function, this._module!);
      var comment = $"{name}({signature}): {this.Describe(function.ReturnType)}";
      var exported = function.IsPublic && this._profile.Module == JavaScriptModuleFormat.Esm;
      if (function.IsPublic && !exported)
        this._exported.Add(name);

      this._direct = true;
      var (parameters, body) = this.Body(function, 0);
      JsStatement declaration = new JsFunctionDeclaration(name, parameters, body) { IsGenerator = this._generator, IsAsync = function.IsAsync && this.Native("async function") };
      return (exported ? new JsExport(declaration) : declaration) with { Leading = new JsTrivia(1, [comment]) };
    }

    /// <summary>The parameters and the body of a function, without its first <paramref name="skipped"/> parameters, which the body reaches otherwise.</summary>
    private (List<string> Parameters, JsBlock Body) Body(IrFunction function, int skipped) {
      this._construct = $"the function '{function.Name}'";
      this._taken.Clear();
      this._renamed.Clear();
      this._names.Clear();
      this._names.UnionWith(this._members);
      this._names.UnionWith(function.Parameters.Skip(skipped).Concat(function.Locals).Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals))).Select(variable => this.Name(variable.Name)));
      foreach (var parameter in function.Parameters.Skip(skipped))
        this._taken[this.Name(parameter.Name)] = parameter;
      // A local of the name of a function the body calls - a Visual Basic function's result, which
      // its recursion calls - would hide that function: it takes a name of its own.
      foreach (var called in IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => this.Name(call.Function)).Where(this._members.Contains))
        this._taken.TryAdd(called, CalledFunction);

      var parameters = function.Parameters.Skip(skipped).Select(parameter => this.Name(parameter.Name)).ToList();
      var statements = new List<JsStatement>();
      this._liveness = Liveness.Of(function);
      this.Prepare(function);
      foreach (var parameter in this._liveness.CopiedOnEntry)
        statements.Add(new JsExpressionStatement(new JsAssignment(Id(this.Local(parameter)), "=", this.Copy(new IrLocalRef(parameter)))));

      var start = statements.Count;
      this._previous = false;
      this._coalesced = false;
      this._undefined = function.IsPublic && function.Absent == IrAbsent.Undefined && function.ReturnType.IsOptional && function.ReturnType.Missing == IrMissing.Null;
      this._generator = false;
      var pointers = this.Pointers(function, skipped);
      if (IrSequences.IsIterator(function))
        this.Iterator(function, parameters, statements);
      else if (function.IsAsync)
        this.AsyncBody(function, statements);
      else
        this.Statements(function.Body, statements);

      this._direct = false;
      if (this._previous)
        statements.Insert(start, new JsVariableDeclaration(this.Let, [new JsDeclarator(Previous, null)]));

      if (this._coalesced)
        statements.Insert(start, new JsVariableDeclaration(this.Let, [new JsDeclarator(Coalesced, null)]));

      statements.InsertRange(start, this.Prologue());
      statements.InsertRange(start, pointers);

      return (parameters, new JsBlock(statements));
    }

    /// <summary>The statements of a block, as a list.</summary>
    private List<JsStatement> Statements(IrBlock block) {
      var statements = new List<JsStatement>();
      this.Statements(block, statements);
      return statements;
    }

    /// <summary>
    /// The statements of a block. Where a variable is a <c>var</c>, which belongs to the whole
    /// function, the names the block declared are free again when it ends.
    /// </summary>
    private void Statements(IrBlock block, List<JsStatement> statements) {
      var outer = this._taken.Keys.ToHashSet();
      for (var index = 0; index < block.Statements.Count; ++index) {
        var headed = this.HeadedFor(block, index, statements);
        if (headed > 0)
          index += headed - 1;
        else
          this.Statement(block.Statements[index], statements);
      }

      foreach (var name in this._taken.Keys.Where(name => !outer.Contains(name)).ToList())
        this._taken.Remove(name);
    }

    /// <summary>
    /// The name a declared local is written with. A <c>var</c> belongs to its function, so a local
    /// that is declared while another one of its name is visible gets a name of its own: the two would
    /// otherwise be one variable. A <c>let</c> belongs to its block, where it would hide the other one
    /// from every read in the block, its own initializer included; it becomes <c>&lt;name&gt;_&lt;k&gt;</c>
    /// with the smallest <c>k</c> that no other name of the function or the module has, the rule of
    /// the C# backend. A local nothing of its name is visible to keeps its name.
    /// </summary>
    private string Declare(IrLocal local) => this._renamed[local] = this.Reserve(local);

    /// <summary>
    /// The name of a variable the emitter itself adds, such as the counter of a loop over a list. No read in the
    /// IR means it, also where a local of the function has its name and its type: the two are equal as <see cref="IrLocal"/>,
    /// so it is not recorded as the name of that one.
    /// </summary>
    private string DeclareOwn(string name, IrType type) => this.Reserve(new IrLocal(name, type));

    /// <summary>Takes the first free name for a local, by the rule of <see cref="Declare"/>.</summary>
    private string Reserve(IrLocal local) {
      var name = this.Name(local.Name);
      var chosen = name;
      if (!this.Native("let"))
        for (var number = 1; this._taken.ContainsKey(chosen); ++number)
          chosen = $"{name}${number}";
      else if (this._taken.ContainsKey(name)) {
        var number = 0;
        do
          chosen = $"{name}_{++number}";
        while (!this._names.Add(chosen));
      }

      this._taken[chosen] = local;
      return chosen;
    }

    /// <summary>The name a parameter or local is read and assigned with.</summary>
    private string Local(IrLocal local) => this.InEnvironment(local) ?? (this._renamed.TryGetValue(local, out var name) ? name : this.Name(local.Name));

    /// <summary>A parameter or local as an expression of its type.</summary>
    private JsExpression Variable(IrLocal local) => Dotted(this.Local(local)) with { Type = local.Type };

    private void Statement(IrStmt statement, List<JsStatement> statements) {
      this._construct = statement;
      if (this.Escaping(statement, statements))
        return;

      if (this.FunctionStatement(statement, statements) || this.PointerStatement(statement, statements))
        return;

      switch (statement) {
        case IrBlock block:
          statements.Add(new JsBlock(this.Statements(block)));
          break;
        case IrDeclare declare:
          var initializer = declare.Initializer is null ? this.Unset(declare.Local.Type) : this.Value(declare.Initializer);
          var keyword = this.Let;
          statements.Add(new JsVariableDeclaration(keyword, [new JsDeclarator(this.Declare(declare.Local), initializer)]));
          break;
        case IrAssign assign:
          var variable = this.Variable(assign.Local);
          statements.Add(new JsExpressionStatement(new JsAssignment(variable, "=", this.Value(assign.Value))));
          break;
        case IrGlobalAssign assign:
          statements.Add(new JsExpressionStatement(this.GlobalAssignment(assign)));
          break;
        case IrStore store:
          statements.Add(new JsExpressionStatement(this.Stored(store)));
          break;
        case IrFieldStore store:
          statements.Add(new JsExpressionStatement(this.FieldStore(store)));
          break;
        case IrExprStmt { Expression: IrCall call } when IrExceptionClass.ConstructorOf(call.Function) is not null:
          this.ExceptionStatement(statement, statements);
          break;
        case IrExprStmt expression:
          // An object literal at the start of a statement would be read as a block; the printer puts it in parentheses.
          statements.Add(new JsExpressionStatement(this.Text(expression.Expression)));
          break;
        case IrWriteLine write:
          // The text, then the line's end, each as the process writes to standard output, which writes nothing of a null text (#1900).
          statements.Add(new JsExpressionStatement(this.Host(IrHost.Of(IrHostOp.WriteOutput, write.Value))));
          statements.Add(new JsExpressionStatement(this.Host(IrHost.Of(IrHostOp.WriteOutput, new IrStrConst("\n")))));
          break;
        case IrIf conditional when this.CoalescingAssignment(conditional) is { } assigned:
          statements.Add(new JsExpressionStatement(assigned));
          break;
        case IrIf conditional:
          statements.Add(this.If(conditional));
          break;
        case IrWhile loop:
          var test = this.Text(loop.Condition);
          statements.Add(new JsWhile(test, new JsBlock(this.LoopBody(loop, loop.Body))));
          break;
        case IrDoWhile loop:
          var body = this.LoopBody(loop, loop.Body);
          statements.Add(new JsDoWhile(new JsBlock(body), this.Text(loop.Condition)));
          break;
        case IrFor loop:
          this.For(loop, statements);
          break;
        case IrSwitch choice:
          statements.Add(this.Switch(choice));
          break;
        case IrForEachCollection loop:
          this.ForEachCollection(loop, statements);
          break;
        case IrBreak:
          statements.Add(new JsBreak());
          break;
        case IrContinue:
          statements.Add(new JsContinue());
          break;
        case IrReturn { Value: { } value } when this._undefined:
          statements.Add(new JsReturn(this.Undefined(value)));
          break;
        case IrReturn result:
          statements.Add(new JsReturn(result.Value is null ? null : this.Value(result.Value)));
          break;
        case IrUsing scope:
          this.Using(scope, statements);
          break;
        default:
          if (!this.SequenceStatement(statement, statements))
            this.ExceptionStatement(statement, statements);

          break;
      }
    }

    /// <summary>
    /// A loop with a step is a JavaScript <c>for</c>, whose third part a <c>continue</c> does not skip
    /// either. That part is an expression, so the step is written as a list of expressions and the
    /// temporaries it declares are declared in front of the loop, in a block of their own with it.
    /// </summary>
    private void For(IrFor loop, List<JsStatement> statements, JsVariableDeclaration? header = null) {
      var scoped = loop.Step.Statements.Any(step => step is IrDeclare);
      var outer = this._taken.Keys.ToHashSet();
      var target = scoped ? new List<JsStatement>() : statements;
      var parts = new List<JsExpression>();
      foreach (var step in loop.Step.Statements)
        switch (step) {
          case var _ when this.PointerStep(step, target, parts):
            // A pointer or an address-taken local is declared and assigned as its own parts (#1331).
            break;
          case IrDeclare declare:
            var name = this.Declare(declare.Local);
            target.Add(new JsVariableDeclaration(this.Let, [new JsDeclarator(name, null)]));
            if (declare.Initializer is not null)
              parts.Add(new JsAssignment(Id(name), "=", this.Value(declare.Initializer)));

            break;
          case IrAssign assign:
            var variable = this.Variable(assign.Local);
            parts.Add(new JsAssignment(variable, "=", this.Value(assign.Value)));
            break;
          case IrGlobalAssign assign:
            parts.Add(this.GlobalAssignment(assign));
            break;
          case IrStore store:
            parts.Add(this.Stored(store));
            break;
          case IrFieldStore store:
            parts.Add(this.FieldStore(store));
            break;
          default:
            parts.Add(this.Text(((IrExprStmt)step).Expression));
            break;
        }

      var test = this.Text(loop.Condition);
      var update = parts.Count switch {
        0 => null,
        1 => parts[0],
        _ => new JsSequence(parts)
      };
      target.Add(new JsFor(header, test, update, new JsBlock(this.LoopBody(loop, loop.Body))));
      if (scoped)
        statements.Add(new JsBlock(target));

      foreach (var name in this._taken.Keys.Where(name => !outer.Contains(name)).ToList())
        this._taken.Remove(name);
    }

    /// <summary>
    /// A switch. Every section is a block of its own and ends with a <c>break</c> unless its last
    /// statement already leaves it, because the IR has no fall-through and JavaScript has. A pair of
    /// halves is an object, which a <c>case</c> cannot compare, so a switch over one compares the
    /// text of the two halves.
    /// </summary>
    private JsSwitch Switch(IrSwitch choice) {
      var type = choice.Value.Type;
      var halves = type.IsLong && this.Halves;
      var discriminant = halves ? this.Helper("$key64", choice.Value) : this.Text(choice.Value);
      var cases = new List<JsSwitchCase>();
      foreach (var section in choice.Sections) {
        var labels = section.Labels
          .Select(label => halves ? (JsExpression?)new JsString($"{(ulong)label >> 32}:{(ulong)label & 0xFFFFFFFF}") : this.Constant(type, label).Node)
          .ToList();
        if (section.IsDefault)
          labels.Add(null);

        var body = this.Statements(section.Body);
        if (section.Body.Statements is not [.., IrBreak or IrContinue or IrReturn])
          body.Add(new JsBreak());

        for (var index = 0; index < labels.Count; ++index)
          cases.Add(new JsSwitchCase(labels[index], index + 1 < labels.Count ? [] : [new JsBlock(body)]));
      }

      return new JsSwitch(discriminant, cases);
    }

    private JsIf If(IrIf conditional) {
      var test = this.Text(conditional.Condition);
      var then = new JsBlock(this.Statements(conditional.Then));
      if (conditional.Else is null)
        return new JsIf(test, then, null);

      return new JsIf(test, then, conditional.Else.Statements is [IrIf chained] ? this.If(chained) : new JsBlock(this.Statements(conditional.Else)));
    }

    private JsCall Helper(string name, params IrExpr[] arguments) => this.Helper(name, arguments.Select(this.Text));

    /// <summary>A store into an array element, through the helper that checks the index; a struct is stored as a value.</summary>
    private JsCall Stored(IrStore store)
      => store.Array.Type.IsVolatile ? this.Helper("$astore", [this.Text(store.Array), this.Text(store.Index), this.Value(store.Value)])
        : this.Plain(store.Array) ? this.ViewStore(store) : this.Helper("$set", [this.Text(store.Array), this.Text(store.Index), this.Value(store.Value)]);

    private JsCall Helper(string name, IEnumerable<JsExpression> arguments) {
      this._used.Add(name);
      return Invoke(name, arguments);
    }

    /// <summary>A product of two 32-bit integers cut to 32 bits: <c>Math.imul</c> or its replacement.</summary>
    private JsCall Imul(params JsExpression[] arguments) => this.Native("Math.imul") ? Invoke("Math.imul", arguments) : this.Helper("$imul", arguments);

    /// <summary>The number of leading zero bits of a 32-bit integer: <c>Math.clz32</c> or its replacement.</summary>
    private JsCall Clz32(JsExpression argument) => this.Native("Math.clz32") ? Invoke("Math.clz32", argument) : this.Helper("$clz32", [argument]);

    /// <summary>A number rounded to binary32: <c>Math.fround</c> or its replacement.</summary>
    private JsCall Fround(JsExpression argument) => this.Native("Math.fround") ? Invoke("Math.fround", argument) : this.Helper("$fround", [argument]);

    /// <summary>
    /// An identifier JavaScript reserves, or one the emitted code relies on itself, gets a <c>$</c>
    /// appended, which no C# identifier can contain; one that starts with a digit, the hidden parameter of
    /// a destructured Kotlin lambda (#4136), gets it in front. A dot in the name of a variable, which has the
    /// name of a function inlined into it in front, <c>R.g_Lambda</c>, is an underscore (#4854).
    /// </summary>
    private string Name(string identifier) {
      var aliased = this.Naming.References.TryGetValue(identifier, out var reference) ? reference : WithoutArguments(identifier).Replace('.', '_');
      return this._reserved.Contains(aliased) ? aliased + "$" : aliased.Length > 0 && char.IsAsciiDigit(aliased[0]) ? "$" + aliased : aliased;
    }

    /// <summary>The module being written, whose functions the comment of a merged set reads.</summary>
    private IrModule? _module;

  }

}
