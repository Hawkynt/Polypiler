using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  /// <summary>Builds the syntax tree of one module; what PowerBASIC cannot carry is collected in <see cref="Problems"/>.</summary>
  private sealed partial class Writer(PowerBasicProfile profile) {

    private readonly List<Diagnostic> _problems = [];
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);

    /// <summary>Every name at the level of the module, compared without case as PowerBASIC compares names.</summary>
    private readonly HashSet<string> _moduleNames = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IrFunction> _functionsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _constants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _globals = new(StringComparer.Ordinal);

    /// <summary>The helpers the module names.</summary>
    private readonly HashSet<string> _helpers = new(StringComparer.Ordinal);

    private string _function = "";

    /// <summary>What the profile cannot express of the module written; empty when it can express all of it.</summary>
    public IReadOnlyList<Diagnostic> Problems => this._problems;

    /// <summary>The helpers and library functions the module carries, their texts still empty; none before <see cref="Module"/> ran.</summary>
    public IReadOnlyList<HelperText> Helpers { get; private set; } = [];

    /// <summary>Reports a construct the profile cannot express, once per construct and function.</summary>
    private void Refuse(DiagnosticDescriptor descriptor, string message) {
      var located = this._function.Length == 0 ? message : $"{message} (function '{this._function}')";
      if (this._refused.Add(descriptor.Code + located))
        this._problems.Add(descriptor.At(located));
    }

    /// <summary>Reports an operation the profile cannot express and stands in a placeholder for it.</summary>
    private PbExpression Inexpressible(string what) {
      this.Refuse(InexpressibleDescriptor, $"'{what}' cannot be expressed in PowerBASIC profile '{profile.Name}'");
      return new PbInteger(0);
    }

    /// <summary>Reports a control construct PowerBASIC has no form of.</summary>
    private void ControlRefused(string what) => this.Refuse(ControlUnsupportedDescriptor, $"'{what}' has no form in PowerBASIC profile '{profile.Name}'");

    /// <summary>A name at the level of the module that no other name there has.</summary>
    private string Take(string wanted) {
      var name = PowerBasicNaming.Free(wanted, this._moduleNames.Contains);
      this._moduleNames.Add(name);
      return name;
    }

    /// <summary>Takes the helpers' names and the built-in names, which nothing of the module may have.</summary>
    private void Reserve() {
      this._moduleNames.UnionWith(PowerBasicNaming.Reserved);
      this._moduleNames.UnionWith(PowerBasicHelpers.Names);
      this._moduleNames.Add(InitName);
      this._moduleNames.Add(ReadyName);
      this._moduleNames.UnionWith(ExceptionNames);
    }

    private const string InitName = "PlyInit";
    private const string ReadyName = "PlyReady";

    public PbModule Module(IrModule module) {
      this.Reserve();
      module = this.FunctionValues(module);
      var moduleName = PowerBasicNaming.Module(module.Name);
      foreach (var foreign in module.ForeignFunctions)
        this.Refuse(InexpressibleDescriptor, $"the foreign function '{foreign.Name}' cannot be called from PowerBASIC profile '{profile.Name}'");
      this.ExceptionClasses(module);
      this.ShareArrays(module);
      this.NameFunctions(module);
      foreach (var constant in module.Constants.Where(constant => constant.Type.IsArray))
        this._constants[constant.Name] = this.Take(PowerBasicNaming.Valid(constant.Name, "Table"));
      foreach (var global in module.Globals)
        this._globals[global.Name] = this.Take(PowerBasicNaming.Valid(global.Name, "Global"));

      this._escape = this.Releases ? AllocationEscape.Of(module) : null;
      var copied = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
      var procedures = new List<PbProcedure>();
      var needsInit = module.Globals.Count > 0 || module.Constants.Any(constant => constant.Type.IsArray) || module.Initializer is not null;
      foreach (var function in module.Functions.Where(function => !this._members.Contains(function.Name)))
        foreach (var written in this.Function(function, needsInit && function.IsPublic))
          procedures.Add(copied.Contains(function.Name) ? written with { IsHelper = true } : written);

      this._function = "";
      var declarations = new List<PbDeclaration> { new PbMeta("$ERROR BOUNDS ON") { Leading = PbTrivia.Blank } };
      var shared = new List<PbDeclaration>();
      var init = new List<PbStatement>();
      foreach (var constant in module.Constants.Where(constant => constant.Type.IsArray))
        shared.Add(this.Table(constant, init));
      foreach (var global in module.Globals)
        shared.Add(this.Global(global, init));
      if (needsInit)
        shared.Add(new PbShared(new(ReadyName, new("INTEGER"))));
      if (this._handles || this._raises) {
        shared.AddRange([
          new PbShared(new(ErrClassName, new("INTEGER"))), new PbShared(new(ErrCodeName, new("INTEGER"))),
          new PbShared(new(ErrTextName, new("STRING"))), new PbShared(new(ThrownName, new("INTEGER")))
        ]);
      }

      if (this._handles) {
        shared.Add(new PbShared(new(PendingName, new("INTEGER"))));
        procedures.Add(this.Caught());
      }
      var callers = this._callers.Values.ToList();
      var pools = this.PoolProcedures().ToList();
      var lists = this.ListProcedures().ToList();
      procedures = this.Released(procedures, [.. callers, .. pools, .. lists]);
      shared.InsertRange(0, [.. this.PoolDeclarations(), .. this.ListDeclarations()]);
      procedures.AddRange(callers);
      procedures.AddRange(pools);
      procedures.AddRange(this.ReleaseProcedures());
      procedures.AddRange(lists);
      declarations.AddRange(shared.Select((declaration, index) => declaration with { Leading = index == 0 ? PbTrivia.Blank : PbTrivia.None }));
      declarations.AddRange(procedures.Select(procedure => procedure with { Leading = PbTrivia.Blank }));
      if (needsInit) {
        init.Add(new PbAssign(new PbName(ReadyName), new PbInteger(-1)));
        // The statements at the module's top level run once, after the globals have their values; the
        // module counts as ready before they run, since the public functions they call test it.
        if (module.Initializer is { } initializer)
          init.Add(new PbCallStatement(this.FunctionName(initializer), []));
        var locals = this._initLocals.Count > 0 ? new List<PbStatement> { new PbLocal(this._initLocals) } : [];
        declarations.Add(new PbProcedure(InitName, [], null, [.. locals, .. init]) { Leading = PbTrivia.Blank, IsHelper = true });
        declarations.AddRange(this._data.Select((data, index) => data with { Leading = index == 0 ? PbTrivia.Blank : PbTrivia.None }));
      }

      // A helper declares what it needs: the helpers it calls and the types of its variables.
      var pending = new Stack<string>(this._helpers);
      while (pending.TryPop(out var helper))
        foreach (var needed in PowerBasicHelpers.Needs(helper))
          if (this._helpers.Add(needed))
            pending.Push(needed);

      var helpers = new List<HelperText>();
      foreach (var name in PowerBasicHelpers.Order.Where(this._helpers.Contains)) {
        declarations.Add(PowerBasicHelpers.Declaration(name) with { Leading = PbTrivia.Blank });
        var (licence, origin) = HelperOrigins[name];
        helpers.Add(new(name, name, licence, origin, ""));
      }

      helpers.AddRange(module.Implementations.Select(pair => ImplementationSources.Helper(this._functions[pair.Function], pair.Implementation, "")));
      this.Helpers = helpers;
      var header = new List<string> {
        $"{module.Name}: generated by polypiler. Change the source, not this file.",
        $"PowerBASIC profile: {profile.Name} ({profile.Title})."
      };
      if (EmittedHelper.HeaderLine(helpers.Select(helper => helper.Licence)) is { } licences)
        header.Add(licences);

      header.AddRange(ImplementationSources.Notices(module.Implementations.Select(pair => pair.Implementation).Concat(module.Inlined)));
      return new PbModule(moduleName, header, declarations);
    }

    /// <summary>The PowerBASIC name of every function, with the suffix of its result type, by its name in the IR.</summary>
    public IReadOnlyDictionary<string, string> Names(IrModule module) {
      this.Reserve();
      this.ShareArrays(module);
      this.NameFunctions(module);
      var names = new Dictionary<string, string>(this._functions, StringComparer.Ordinal);
      foreach (var (function, name) in this._boundaries)
        names[function] = name;
      return names;
    }

    /// <summary>
    /// The name of every function: a public one keeps its valid name, which two public ones may not share
    /// without regard to case (<see cref="NameCollision"/>); a private one takes the next free name. A
    /// function's name carries the suffix of its result type.
    /// </summary>
    private void NameFunctions(IrModule module) {
      foreach (var function in module.Functions)
        this._functionsByName[function.Name] = function;

      this._members.UnionWith(module.Types.OfType<IrClassType>().Where(type => !this._pools.ContainsKey(type)).SelectMany(type => type.Functions));
      var owners = new Dictionary<string, IrClassType>(StringComparer.Ordinal);
      foreach (var type in this._pools.Keys)
        foreach (var function in type.Functions)
          owners.TryAdd(function, type);
      var procedures = module.Functions.Where(function => !this._members.Contains(function.Name) && !owners.ContainsKey(function.Name)).ToList();
      foreach (var group in procedures.Where(function => function.IsPublic).GroupBy(function => PowerBasicNaming.Valid(function.Name, "Function"), StringComparer.OrdinalIgnoreCase)) {
        var first = group.First();
        if (group.Skip(1).FirstOrDefault() is { } second)
          this.Refuse(NameCollisionDescriptor, $"exports '{first.Name}' and '{second.Name}' both map to the PowerBASIC name '{group.Key}'");

        var name = this._moduleNames.Contains(group.Key) ? this.Take(group.Key) : group.Key;
        this._moduleNames.Add(name);
        foreach (var function in group) {
          this._functions[function.Name] = name + this.Suffix(function.ReturnType);
          if (function.Parameters.Any(this.IsPooled) || this.ReturnsPooled(function.Name)) {
            // Its callers in the module pass handles to the procedure that does the work; the public one copies.
            this._boundaries[function.Name] = this._functions[function.Name];
            this._functions[function.Name] = this.Take(name + "Pool") + this.ResultSuffix(function);
          }
        }
      }

      foreach (var function in module.Functions.Where(function => owners.ContainsKey(function.Name))) {
        var member = PowerBasicNaming.Valid(function.Name, "Method");
        this._functions[function.Name] = this.Take(PowerBasicNaming.Valid(owners[function.Name].Name, "Object") + char.ToUpperInvariant(member[0]) + member[1..]) + this.ResultSuffix(function);
      }

      foreach (var function in procedures.Where(function => !function.IsPublic))
        this._functions[function.Name] = this.Take(PowerBasicNaming.Valid(function.Name, "Function")) + this.ResultSuffix(function);
      foreach (var function in module.Functions.Where(function => !this._members.Contains(function.Name) && Flattened(function.Body).OfType<IrTry>().Any()))
        this._bodies[function.Name] = this.Take(PowerBasicNaming.Valid(function.Name, "Function") + "Body") + this.ResultSuffix(function);
      var quiet = QuietFunctions(module);
      this._growing.UnionWith(this._functions.Where(pair => !quiet.Contains(pair.Key)).Select(pair => pair.Value));
    }

    /// <summary>The type suffix of a function's result: none for <c>void</c>.</summary>
    private string Suffix(IrType type) => type.Representation == IrType.Void ? "" : SuffixOf(this.StorageOf(type));

    /// <summary>The PowerBASIC type a value of an IR type is kept in, or <see langword="null"/> for one it has no type of.</summary>
    private string? StorageOf(IrType type) => type switch {
      { Kind: IrTypeKind.Bool } => "INTEGER",
      { Kind: IrTypeKind.U8 } => "BYTE",
      { Kind: IrTypeKind.I8 or IrTypeKind.I16 } => "INTEGER",
      { Kind: IrTypeKind.U16 } => "WORD",
      { Kind: IrTypeKind.I32 } => "LONG",
      { Kind: IrTypeKind.U32 } => "DWORD",
      { Kind: IrTypeKind.U64 } when profile.CarriesQword => "QWORD",
      { Kind: IrTypeKind.I64 or IrTypeKind.U64 } => "QUAD",
      { Kind: IrTypeKind.F32 } => "SINGLE",
      { Kind: IrTypeKind.F64 } => "DOUBLE",
      { IsString: true } => "STRING",
      _ when this.IsExceptionType(type) => "STRING",
      _ when this.IsHandleType(type) => "LONG",
      // A function value is the handle of its closure (#3744).
      { IsFunction: true } => "LONG",
      _ => null
    };

    /// <summary>The suffix of a PowerBASIC type, empty for one that has none.</summary>
    private static string SuffixOf(string? storage) => storage switch {
      "BYTE" => "?",
      "WORD" => "??",
      "INTEGER" => "%",
      "DWORD" => "???",
      "LONG" => "&",
      "QUAD" => "&&",
      "SINGLE" => "!",
      "DOUBLE" => "#",
      "STRING" => "$",
      _ => ""
    };

    /// <summary>The PowerBASIC type of an IR type, the element type of an array; <c>LONG</c> after reporting a type PowerBASIC cannot carry.</summary>
    private PbTypeName TypeName(IrType type) {
      if (type is { IsArray: true, Element: { } element })
        return this.TypeName(element);

      if (this.StorageOf(type) is { } storage)
        return new(storage);

      this.Refuse(TypeUnsupportedDescriptor, $"type '{type}' has no PowerBASIC representation in profile '{profile.Name}'");
      return new("LONG");
    }

    /// <summary>A variable of a type: a dynamic array for an array type.</summary>
    private PbVariable Variable(string name, IrType type) => new(name, this.TypeName(type)) { IsArray = type.IsArray };

    /// <summary>A local or a temporary of a procedure.</summary>
    private PbVariable LocalVariable(string name, IrType type) => this.Variable(name, type);

    /// <summary>Names a helper, which the module then declares.</summary>
    private string Helper(string name) {
      this._helpers.Add(name);
      return name;
    }

    private PbCall CallHelper(string name, params PbExpression[] arguments) => new(new PbName(this.Helper(name)), arguments);

    private readonly List<PbVariable> _initLocals = [];

    /// <summary>The <c>DATA</c> lines of the tables, in the order the initializer reads them.</summary>
    private readonly List<PbData> _data = [];

    /// <summary>The items of a <c>DATA</c> line.</summary>
    private const int DataPerLine = 8;

    /// <summary>
    /// A table: a shared array the initializer fills. A table of numbers is read from <c>DATA</c> lines in
    /// a loop, because PB-Compiler's build time grows faster than the number of statements of a procedure;
    /// a table of strings, or of floats with a value no decimal number spells, is set element by element.
    /// </summary>
    private PbDeclaration Table(IrModuleConst constant, List<PbStatement> init) {
      var name = this._constants[constant.Name];
      var element = constant.Type.Element!;
      var count = element.IsString ? constant.Strings.Count : constant.Values.Count;
      init.Add(new PbReDim(new PbName(name), new(new PbInteger(0), new PbInteger(count - 1))));
      var items = element.IsString ? null : constant.Values.SelectMany(value => DataItems(element, value)).ToList();
      if (items is not null && items.All(item => item is not null)) {
        if (this._data.Count == 0)
          init.Insert(0, new PbRestore());
        var index = new PbName(this.InitLocal(ref this._indexName, "PlyIndex", "LONG"));
        var slot = new PbCall(new PbName(name), [index]);
        List<PbStatement> read = [new PbRead(slot)];
        if (element.IsLong) {
          // A 64-bit element is read as its two halves, high first, and joined.
          var high = new PbName(this.InitLocal(ref this._highName, "PlyHigh", "DWORD"));
          var low = new PbName(this.InitLocal(ref this._lowName, "PlyLow", "DWORD"));
          read = [new PbRead(high), new PbRead(low), new PbAssign(slot, this.Reinterpreted(IrType.I64, element, this.CallHelper(PowerBasicHelpers.Join64, high, low)))];
        }

        init.Add(new PbAssign(index, new PbInteger(0)));
        init.Add(new PbDoLoop(new(false, new PbBinary(index, "<", new PbInteger(count))), null, [
          .. read,
          new PbAssign(index, new PbBinary(index, "+", new PbInteger(1)))
        ]));
        this._data.AddRange(items.Chunk(DataPerLine).Select(chunk => new PbData([.. chunk.Select(item => item!)])));
      } else {
        for (var index = 0; index < count; ++index) {
          var value = element.IsString ? this.Text(constant.Strings[index]) : this.Literal(element, constant.Values[index]);
          init.Add(new PbAssign(new PbCall(new PbName(name), [new PbInteger(index)]), value));
        }
      }

      return new PbShared(this.Variable(name, constant.Type));
    }

    private string? _indexName;
    private string? _highName;
    private string? _lowName;

    /// <summary>A local of the initializer, taken once.</summary>
    private string InitLocal(ref string? name, string wanted, string type) {
      if (name is null) {
        name = this.Take(wanted);
        this._initLocals.Add(new(name, new(type)));
      }

      return name;
    }

    /// <summary>
    /// An element of a table as its <c>DATA</c> items: one number, or the high and the low half of a
    /// 64-bit integer; <see langword="null"/> for a float no decimal number spells: not finite, or a negative zero.
    /// </summary>
    private static IEnumerable<string?> DataItems(IrType element, long value) => element.Kind switch {
      IrTypeKind.I32 => [((int)value).ToString(CultureInfo.InvariantCulture)],
      IrTypeKind.U32 => [((uint)value).ToString(CultureInfo.InvariantCulture)],
      IrTypeKind.I64 or IrTypeKind.U64 => [((ulong)value >> 32).ToString(CultureInfo.InvariantCulture), ((uint)value).ToString(CultureInfo.InvariantCulture)],
      IrTypeKind.F32 => [Decimal(BitConverter.Int32BitsToSingle((int)value), BitConverter.Int32BitsToSingle((int)value).ToString("R", CultureInfo.InvariantCulture))],
      IrTypeKind.F64 => [Decimal(BitConverter.Int64BitsToDouble(value), BitConverter.Int64BitsToDouble(value).ToString("R", CultureInfo.InvariantCulture))],
      _ => [value.ToString(CultureInfo.InvariantCulture)]
    };

    private static string? Decimal(double number, string text) => double.IsFinite(number) && !(number == 0 && double.IsNegative(number)) ? text : null;

    /// <summary>A global: a shared variable the initializer sets.</summary>
    private PbDeclaration Global(IrGlobal global, List<PbStatement> init) {
      var name = this._globals[global.Name];
      if (global.Initializer is { } initializer) {
        this.BeginFunction("the module", this._initLocals.Select(local => local.Name));
        var statements = new List<PbStatement>();
        this.Into(statements, () => this.Store(new PbName(name), global.Type, initializer));
        this._initLocals.AddRange(this._temps);
        init.AddRange(statements);
      }

      return new PbShared(this.Variable(name, global.Type));
    }

  }

}
