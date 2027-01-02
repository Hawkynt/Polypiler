using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer(CppProfile profile, CppEmitOptions options) {

    private readonly CppProfile _profile = profile;
    private readonly CppEmitOptions _options = options;
    private readonly SortedSet<string> _headerIncludes = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _sourceIncludes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _headerHelpers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedHelpers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _functionNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IrFunction> _functionMap = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IrForeignFunction> _foreignMap = new(StringComparer.Ordinal);
    private readonly Dictionary<IrModuleConst, string> _constNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>The constants of the module the C++ names, which are the ones it declares.</summary>
    private readonly HashSet<IrModuleConst> _namedConstants = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<IrGlobal, string> _globalNames = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrGlobal> _staticClassGlobals = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrTypeDeclaration, string> _typeNames = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrEnumType, Dictionary<IrEnumMember, string>> _enumMembers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrField, string> _fieldNames = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrLocal, string> _locals = new();
    private HashSet<IrLocal> _capturedLocals = [];

    private HashSet<IrLocal> _cells = [];

    /// <summary>The local functions of the function being written that call themselves; none of them is among the captured ones.</summary>
    private CppRecursiveFunctions _recursive = new();

    /// <summary>The function values that are never <c>null</c> (#4993).</summary>
    private CppSetFunctions _setFunctions = null!;

    /// <summary>The variables of the function that are never read.</summary>
    private HashSet<IrLocal> _unread = [];

    private IrModule _module = null!;
    private IrFunction? _currentFunction;
    private IrType? _asyncElementType;
    private string? _seqVecName;
    private int _tempCounter;

    /// <summary>How deep the block being written is indented, for the lambdas called in place in it.</summary>
    private int _depth;

    /// <summary>What keeps the operands of the module in the order of the IR.</summary>
    private CppOperandOrder _order = null!;

    /// <summary>What is known not to be <c>null</c> where it is read.</summary>
    private CppPresence _presence = null!;
    private CppThrows _throws = null!;

    /// <summary>The loop being written as one call, in front of which its containers are read.</summary>
    private IrStmt? _appending;

    /// <summary>What the ranges of the variables prove of its integers.</summary>
    private CppProvenRanges _proven = null!;

    /// <summary>The elements whose index something ahead of them shows to be inside.</summary>
    private CppKnownIndices _known = null!;

    /// <summary>The parts of texts that start below the length.</summary>
    private CppTextParts _parts = null!;

    /// <summary>The arrays that are constants of the C++ program.</summary>
    private CppTables _tables = null!;

    /// <summary>The tables of <c>int</c> that have a smaller type.</summary>
    private CppTableElements _elements = null!;

    /// <summary>The constants of the classes that stand for fields, by these fields (#4563).</summary>
    private IReadOnlyDictionary<IrField, CppFieldTables.Constant> _fieldTables = null!;

    /// <summary>The parameters that show what they are given while their function runs, by their numbers.</summary>
    private IReadOnlySet<(string Function, int Index)> _shown = null!;

    /// <summary>The variables that are views of slices.</summary>
    private IReadOnlySet<(string Function, IrLocal Local)> _slices = null!;

    /// <summary>The arrays in the frames of their functions.</summary>
    private CppFrameArrays _frames = null!;

    /// <summary>The objects in the frames of their functions, and the parameters that refer to them.</summary>
    private CppFrameObjects _objects = null!;

    /// <summary>The functions whose calls are steps of a field.</summary>
    private IReadOnlyDictionary<string, CppFieldSteps.Step> _fieldSteps = null!;

    /// <summary>The loops that take blocks from the front of a list (#3749).</summary>
    private CppFronts _fronts = null!;

    /// <summary>The constructors of the classes made in two steps.</summary>
    private IReadOnlySet<string> _steps = null!;

    public List<Diagnostic> Problems { get; } = [];

    public IReadOnlyList<GeneratedFile> EmitModule(IrModule module) {
      module = CppIdleAssignments.Run(module);
      this._steps = CppTwoSteps.Of(module, module.Types.OfType<IrClassType>().Where(IsUserClass));
      module = CppFieldTables.Run(CppCauses.Drop(module), given => CppTableCopies.Run(CppFrameCopies.Run(given, this._steps)), out this._fieldTables);
      module = CppReadSlices.Run(CppKeptHalves.Run(CppReadViews.Narrow(module)), out var slices);
      (this._shown, this._slices) = (slices.Parameters, slices.Variables);
      module = CppOperandOrder.Keep(module, this._steps, this._shown, out this._order);
      module = CppViewOwners.Hold(module, (function, construct) => {
        this._currentFunction = function;
        this.ReportUnsupportedConstruct(construct);
      }, slices.Variables.Concat(CppTables.Views(module)).ToHashSet());
      this._module = module;
      this._joins = [.. CppJoins.Written(module), .. CppElementCopies.Written(module), .. CppFills.Written(module)];
      this._readsOrigins = CppJoins.ReadsOrigins(module);
      this._exceptions = new(module);
      foreach (var (function, construct) in this._exceptions.Refusals) {
        this._currentFunction = function;
        this.ReportUnsupportedConstruct(construct);
      }

      this._currentFunction = null;
      if (this._exceptions.Refusals.Any())
        return [];

      this._functionMap.Clear();
      foreach (var fn in module.Functions)
        this._functionMap[fn.Name] = fn;
      this._foreignMap.Clear();
      foreach (var foreign in module.ForeignFunctions)
        this._foreignMap[foreign.Name] = foreign;

      var stem = CppNaming.FileStem(module.Name);
      var ns = this._namespace = CppNaming.Namespace(module.Name, this._options.Namespace);

      this._tables = new(module);
      this._elements = new(module, this._tables, this._fieldTables.Where(field => !field.Value.IsShared || IsReference(field.Key, field.Value)).Select(field => field.Value.Table));
      this._variants = new(module);
      this._forms = CppForms.Of(module, this._tables, slices);
      this._carried = new(module, this._forms, this._exceptions);
      this._isWide = CppTextUnits.IsWide(module, this._carried);
      this._frames = new(module, this._tables, this._forms);
      this._objects = new(module, this._steps);
      this._presence = new(module, this._order.Receivers);
      this._throws = new(module, this._presence.Holds);
      this._setFunctions = new(module);
      this._fronts = new(module);
      this._fieldSteps = CppFieldSteps.Of(module);
      this._proven = new(module);
      this._known = CppListStores.Known(module);
      this._parts = new(module);
      this.AssignTypesAndMembers(module);
      this.AssignFunctions(module);
      this.AssignConstantsAndGlobals(module);

      var stepped = CppFieldSteps.Unnamed(module, this._fieldSteps);
      var freeFunctions = module.Functions
        .Where(f => !stepped.Contains(f.Name) && !this._classFunctionOwners.ContainsKey(f.Name) && !this._interfaceFunctionNames.Contains(f.Name) && !this._fronts.IsEmptied(f) && !this._joins.Contains(f.Name))
        .ToList();

      // Emit header declarations
      var declaredForeigns = new HashSet<string>(StringComparer.Ordinal);
      var headerBody = new StringBuilder();
      this.EmitHeaderEnums(module, headerBody);
      this.EmitHeaderStructs(module, headerBody);
      this.EmitHeaderClassesAndInterfaces(module, headerBody);
      this.EmitForeignDeclarations(module.ForeignFunctions.Where(f => f.IsPublic), declaredForeigns, headerBody, inHeader: true);
      this.EmitHeaderFunctionDeclarations(freeFunctions, headerBody);

      // Emit implementation bodies
      var privateDecls = new StringBuilder();
      this.EmitForeignDeclarations(module.ForeignFunctions.Where(f => !f.IsPublic), declaredForeigns, privateDecls, inHeader: false);
      var privateBodies = new StringBuilder();
      var publicBodies = new StringBuilder();

      foreach (var fn in freeFunctions) {
        if (!fn.IsPublic) {
          privateDecls.Append("static ").Append(this.FormatFunctionSignature(fn, this._functionNames[fn.Name], inHeader: false, withParamNames: false)).Append(";\n");
          privateBodies.Append("static ").Append(this.EmitFunctionDefinition(fn, this._functionNames[fn.Name])).Append('\n');
        } else {
          publicBodies.Append(this.EmitFunctionDefinition(fn, this._functionNames[fn.Name])).Append('\n');
        }
      }

      var classImpls = this.EmitClassDefinitions(module);

      // Constants and globals (module-level)
      var globals = new StringBuilder();
      this.EmitModuleGlobals(module, globals);
      var constsAndGlobals = new StringBuilder();
      this.EmitModuleConstants(module, constsAndGlobals);
      constsAndGlobals.Append(globals);
      constsAndGlobals.Insert(0, this._regexDeclarations);
      constsAndGlobals.Insert(0, this._bigConstants);

      var headerText = this.BuildHeader(ns, this._headerIncludes, headerBody);
      var sourceText = this.BuildSource(stem, ns, constsAndGlobals, privateDecls, privateBodies, classImpls, publicBodies, module);

      return [
        new GeneratedFile(stem + ".hpp", headerText),
        new GeneratedFile(stem + ".cpp", sourceText)
      ];
    }

    private string BuildHeader(string ns, SortedSet<string> includes, StringBuilder body) {
      var text = new StringBuilder();
      var library = this.LibraryExceptions();
      text.Append("#pragma once\n\n");
      foreach (var inc in includes)
        text.Append("#include ").Append(inc).Append('\n');
      if (includes.Count > 0)
        text.Append('\n');
      text.Append("namespace ").Append(ns).Append(" {\n\n");
      text.Append(library);
      foreach (var helperName in CppHelpers.Order.Where(this._headerHelpers.Contains))
        text.Append(this.HelperCode(helperName)).Append("\n\n");
      text.Append(body);
      text.Append("} // namespace ").Append(ns).Append('\n');
      return text.ToString();
    }

    private string BuildSource(
      string stem,
      string ns,
      StringBuilder constsAndGlobals,
      StringBuilder privateDecls,
      StringBuilder privateBodies,
      string classImpls,
      StringBuilder publicBodies,
      IrModule module) {
      var text = new StringBuilder();
      text.Append("#include \"").Append(stem).Append(".hpp\"\n");
      var extraIncludes = this._sourceIncludes.Where(inc => !this._headerIncludes.Contains(inc)).ToList();
      foreach (var inc in extraIncludes)
        text.Append("#include ").Append(inc).Append('\n');
      text.Append('\n');
      text.Append("namespace ").Append(ns).Append(" {\n\n");

      var usedHelpers = CppHelpers.Order.Where(name => this._usedHelpers.Contains(name) && !this._headerHelpers.Contains(name)).ToList();
      if (usedHelpers.Count > 0) {
        text.Append("namespace {\n\n");
        foreach (var helperName in usedHelpers)
          text.Append(this.HelperCode(helperName)).Append("\n\n");
        text.Append("} // namespace\n\n");
      }

      // In front of the globals, whose initializers may call the functions (#3048).
      if (privateDecls.Length > 0)
        text.Append(privateDecls).Append('\n');
      if (constsAndGlobals.Length > 0)
        text.Append("namespace {\n\n").Append(constsAndGlobals).Append("\n} // namespace\n\n");
      if (classImpls.Length > 0)
        text.Append(classImpls);
      if (privateBodies.Length > 0)
        text.Append(privateBodies);
      if (publicBodies.Length > 0)
        text.Append(publicBodies);

      if (module.Initializer is { } initName && this._functionNames.TryGetValue(initName, out var cppInit)) {
        text.Append("namespace {\nstruct PlyModuleInit { PlyModuleInit() { ").Append(cppInit).Append("(); } };\n");
        text.Append("PlyModuleInit ply_module_init_{};\n} // namespace\n\n");
      }

      text.Append("} // namespace ").Append(ns).Append('\n');
      return text.ToString();
    }

    private void AssignTypesAndMembers(IrModule module) {
      var takenTypes = new HashSet<string>(StringComparer.Ordinal);
      foreach (var decl in module.Types) {
        var name = CppNaming.Free(CppNaming.Pascal(decl.Name), takenTypes.Contains);
        takenTypes.Add(name);
        this._typeNames[decl] = name;

        if (decl is IrEnumType @enum) {
          var memberMap = new Dictionary<IrEnumMember, string>(ReferenceEqualityComparer.Instance);
          var takenMembers = new HashSet<string>(StringComparer.Ordinal);
          foreach (var member in @enum.Members) {
            var mname = CppNaming.Free(CppNaming.Pascal(member.Name), takenMembers.Contains);
            takenMembers.Add(mname);
            memberMap[member] = mname;
          }
          this._enumMembers[@enum] = memberMap;
        } else if (decl is IrStructType st) {
          var takenFields = new HashSet<string>(StringComparer.Ordinal);
          foreach (var field in st.Fields) {
            var fname = CppNaming.Free(CppNaming.Identifier(field.Name, "field"), takenFields.Contains);
            takenFields.Add(fname);
            this._fieldNames[field] = fname;
          }
        }
      }

      this.AssignLibraryExceptions(takenTypes);
      this.PrepareClassesAndInterfaces(module);
    }

    private void AssignFunctions(IrModule module) {
      var taken = new HashSet<string>(StringComparer.Ordinal);
      foreach (var fn in module.Functions) {
        if (this._classFunctionOwners.ContainsKey(fn.Name) || this._interfaceFunctionNames.Contains(fn.Name))
          continue;

        var baseName = CppNaming.Identifier(fn.Name, "fn");
        var assigned = CppNaming.Free(baseName, taken.Contains);
        taken.Add(assigned);
        this._functionNames[fn.Name] = assigned;
      }
    }

    private void AssignConstantsAndGlobals(IrModule module) {
      var taken = new HashSet<string>(StringComparer.Ordinal);
      foreach (var constant in module.Constants) {
        var name = CppNaming.Free("ply_c_" + CppNaming.Identifier(constant.Name, "const"), taken.Contains);
        taken.Add(name);
        this._constNames[constant] = name;
      }

      foreach (var global in module.Globals) {
        if (this._staticClassGlobals.Contains(global))
          continue;
        var name = CppNaming.Free("ply_g_" + CppNaming.Identifier(global.Name, "global"), taken.Contains);
        taken.Add(name);
        this._globalNames[global] = name;
      }
    }

    private void EmitHeaderEnums(IrModule module, StringBuilder text) {
      foreach (var @enum in module.Types.OfType<IrEnumType>()) {
        var name = this._typeNames[@enum];
        var underlying = this.CppType(@enum.Underlying, inHeader: true);
        text.Append("enum class ").Append(name).Append(" : ").Append(underlying).Append(" {\n");
        var members = this._enumMembers[@enum];
        for (var i = 0; i < @enum.Members.Count; ++i) {
          var m = @enum.Members[i];
          text.Append("  ").Append(members[m]).Append(" = ").Append(FormatNumber(@enum.Underlying, m.Value));
          text.Append(i + 1 < @enum.Members.Count ? ",\n" : "\n");
        }
        text.Append("};\n\n");
      }
    }

    private void EmitHeaderStructs(IrModule module, StringBuilder text) {
      foreach (var st in module.Types.OfType<IrStructType>()) {
        var name = this._typeNames[st];
        var packed = st.Layout is { Kind: IrLayoutKind.Sequential, Pack: > 0 };
        if (packed)
          text.Append("#pragma pack(push, ").Append(st.Layout!.Pack.ToString(CultureInfo.InvariantCulture)).Append(")\n");
        text.Append("struct ").Append(name).Append(" {\n");
        foreach (var field in st.Fields) {
          var ftype = this.CppType(field.Type, inHeader: true, this._forms.Of(field));
          var fname = this._fieldNames[field];
          text.Append("  ").Append(ftype).Append(' ').Append(fname).Append("{};\n");
        }
        text.Append('\n');
        text.Append("  bool operator==(const ").Append(name).Append("& other) const {\n");
        if (st.Fields.Count == 0) {
          text.Append("    (void)other;\n    return true;\n");
        } else {
          text.Append("    return ");
          for (var i = 0; i < st.Fields.Count; ++i) {
            var field = st.Fields[i];
            var fname = this._fieldNames[field];
            if (i > 0)
              text.Append(" && ");
            if (field.Type.IsFloat) {
              this._headerIncludes.Add("<cmath>");
              text.Append("((this->").Append(fname).Append(" == other.").Append(fname)
                .Append(") || (std::isnan(this->").Append(fname).Append(") && std::isnan(other.").Append(fname).Append(")))");
            } else if (IsOptionalFloat(field.Type)) {
              this._headerIncludes.Add("<cmath>");
              text.Append($"((this->{fname} == other.{fname}) || (this->{fname} && other.{fname} && std::isnan(*this->{fname}) && std::isnan(*other.{fname})))");
            } else {
              text.Append("(this->").Append(fname).Append(" == other.").Append(fname).Append(')');
            }
          }
          text.Append(";\n");
        }
        text.Append("  }\n");
        text.Append("  bool operator!=(const ").Append(name).Append("& other) const { return !(*this == other); }\n");
        text.Append("};\n");
        if (packed)
          text.Append("#pragma pack(pop)\n");
        text.Append('\n');
      }
    }

    private void EmitForeignDeclarations(IEnumerable<IrForeignFunction> foreigns, HashSet<string> declaredSymbols, StringBuilder text, bool inHeader) {
      var unique = foreigns.Where(f => declaredSymbols.Add(f.Symbol)).ToList();
      if (unique.Count == 0)
        return;

      text.Append("extern \"C\" {\n");
      foreach (var fn in unique) {
        var ret = fn.ReturnType.Representation == IrType.Void ? "void" : this.ForeignCppType(fn.ReturnType, fn.Result, inHeader);
        var parms = string.Join(", ", fn.Parameters.Zip(CppNaming.Parameters(fn.Parameters.Select(parameter => parameter.Name)), (p, name) =>
          $"{this.ForeignCppType(p.Type, p.Marshal, inHeader)} {name}"));
        text.Append("  ").Append(ret).Append(' ').Append(fn.Symbol).Append('(').Append(parms).Append(");\n");
      }
      text.Append("}\n\n");
    }

    private string ForeignCppType(IrType type, IrMarshal marshal, bool inHeader) {
      var includes = inHeader ? this._headerIncludes : this._sourceIncludes;
      switch (marshal.Kind) {
        case IrMarshalKind.Blittable:
          if (marshal.NativeSize) {
            includes.Add("<cstdint>");
            return type == IrType.I64 ? "std::intptr_t" : "std::uintptr_t";
          }
          return this.CppType(type, inHeader);

        case IrMarshalKind.Bool:
          includes.Add("<cstdint>");
          return marshal.BoolForm switch {
            IrBoolForm.U1 => "std::uint8_t",
            IrBoolForm.I1 => "std::int8_t",
            _ => "std::int32_t"
          };

        case IrMarshalKind.String:
          return marshal.Encoding == IrStringEncoding.Unicode ? "const char16_t*" : "const char*";

        case IrMarshalKind.Array: {
          var elem = this.CppType(type.Element!, inHeader);
          return marshal.Direction == IrMarshalDirection.In ? $"const {elem}*" : $"{elem}*";
        }

        case IrMarshalKind.ByRef: {
          string elem;
          if (marshal.NativeSize) {
            includes.Add("<cstdint>");
            elem = type.Element == IrType.I64 ? "std::intptr_t" : "std::uintptr_t";
          } else {
            elem = this.CppType(type.Element!, inHeader);
          }
          return marshal.Direction == IrMarshalDirection.In ? $"const {elem}*" : $"{elem}*";
        }

        case IrMarshalKind.Struct:
          return this._typeNames[type.StructType!];

        default:
          includes.Add("<cstdint>");
          return "std::intptr_t";
      }
    }

    private void EmitHeaderFunctionDeclarations(List<IrFunction> functions, StringBuilder text) {
      foreach (var fn in functions) {
        if (!fn.IsPublic)
          continue;
        text.Append(this.FormatFunctionSignature(fn, this._functionNames[fn.Name], inHeader: true, withParamNames: true)).Append(";\n");
      }
      if (functions.Any(f => f.IsPublic))
        text.Append('\n');
    }

    /// <summary>The constants the text written so far names. No caller reaches any other one, and clang++ warns of it.</summary>
    private void EmitModuleConstants(IrModule module, StringBuilder text) {
      foreach (var constant in module.Constants.Where(this._namedConstants.Contains)) {
        var name = this._constNames[constant];
        if (this._tables.Holds(constant)) {
          text.Append(this.EmitTable(name, constant.Type, this.TableElements(this._elements.Of(constant) ?? constant.Type.Element!, constant.Values), [constant.Values.Count], narrow: this._elements.Of(constant)));
          continue;
        }

        var form = this._forms.Of(constant);
        var type = this.CppType(constant.Type, inHeader: false, form);
        if (constant.Type.IsArray) {
          var elem = constant.Type.Element!;
          var values = "{" + string.Join(", ", CppForm.IsText(elem) ? constant.Strings.Select(text => this.ConstantText(constant, text)) : constant.Values.Select(v => this.FormatGiven(elem, v))) + "}";
          var held = this.HeldType(constant.Type, inHeader: false, form);
          text.Append("const ").Append(type).Append(' ').Append(name).Append(" = ")
            .Append(form is { IsShared: true } ? $"std::make_shared<{held}>({held}{values})" : values).Append(";\n");
        } else if (constant.Type.Representation == IrType.String) {
          text.Append("const ").Append(type).Append(' ').Append(name).Append(" = ")
            .Append(this.ConstantText(constant, constant.Strings[0])).Append(";\n");
        } else {
          text.Append("const ").Append(type).Append(' ').Append(name).Append(" = ")
            .Append(this.FormatGiven(constant.Type, constant.Values[0])).Append(";\n");
        }
      }
    }

    private void EmitModuleGlobals(IrModule module, StringBuilder text) {
      foreach (var global in module.Globals) {
        if (this._staticClassGlobals.Contains(global))
          continue;
        var name = this._globalNames[global];
        if (this._tables.Holds(global)) {
          text.Append(this.EmitTable(name, global.Initializer!, narrow: this._elements.Of(global)));
          continue;
        }

        var form = this._forms.Of(global);
        var type = this.CppType(global.Type, inHeader: false, form);
        var init = global.Initializer is { } expr ? this.EmitGiven(expr) : this.DefaultValue(global.Type, form);
        text.Append(type).Append(' ').Append(name).Append(" = ").Append(Braced(type, init)).Append(";\n");
      }
    }

    /// <summary>The declaration of a table that is only read (#3351), of rows too (#4532).</summary>
    /// <param name="name">Its name.</param>
    /// <param name="written">The list of its elements or rows.</param>
    /// <param name="inHeader">Whether it stands in the header.</param>
    /// <param name="narrow">The type of its elements, where it is not that of the source (#4832).</param>
    private string EmitTable(string name, IrExpr written, bool inHeader = false, IrType? narrow = null) => this.EmitTable(name, written.Type, this.TableRows(written, narrow), CppTables.Lengths(written)!, inHeader, narrow);

    private string TableType(IrExpr written, bool inHeader) => this.TableType(written.Type, CppTables.Lengths(written)!, inHeader);

    /// <summary>Whether a field that is a shared table stays a name of it for the callers: no reader is left of one that is no part of the interface (#4581).</summary>
    private static bool IsReference(IrField field, CppFieldTables.Constant constant) => constant.IsShared && !CppWordFacts.IsInternal(field.Visibility, field.Name);

    /// <summary>The declaration of a table in the header, as a member of its class (#4563), or as a reference to a shared one (#4581).</summary>
    /// <param name="field">The field.</param>
    /// <param name="constant">The constant that stands for it.</param>
    private string EmitMemberTable(IrField field, CppFieldTables.Constant constant) {
      var isReference = IsReference(field, constant);
      if (constant.IsShared && !isReference)
        return "";

      this._headerIncludes.Add("<array>");
      if (isReference)
        return $"  static const {this.TableType(constant.Table.Initializer!, inHeader: true)}& {this._fieldNames[field]};\n";

      var text = this.EmitTable(this._fieldNames[field], constant.Table.Initializer!, inHeader: true);
      if (text.Contains("std::numeric_limits", StringComparison.Ordinal))
        this._headerIncludes.Add("<limits>");
      return $"  static {text}";
    }

    /// <summary>The definition of a member that is a reference to a shared table.</summary>
    private string EmitTableReference(string className, IrField field) {
      var table = this._fieldTables[field].Table;
      return $"const {this.TableType(table.Initializer!, inHeader: false)}& {className}::{this._fieldNames[field]} = {this._globalNames[table]};\n";
    }

    private string EmitTable(string name, IrType type, string elements, IReadOnlyList<int> lengths, bool inHeader = false, IrType? narrow = null) {
      (inHeader ? this._headerIncludes : this._sourceIncludes).Add("<array>");
      return $"constexpr {this.TableType(type, lengths, inHeader, narrow)} {name} = {elements};\n";
    }

    private string TableType(IrType type, IReadOnlyList<int> lengths, bool inHeader, IrType? narrow = null) {
      foreach (var _ in lengths)
        type = type.Element!;
      return lengths.Reverse().Aggregate(this.CppType(narrow ?? type, inHeader), (inner, length) => $"std::array<{inner}, {length}>");
    }

    /// <summary>The initializer of a table. A <c>std::array</c> holds an array, whose braces may only be left out around numbers.</summary>
    private string TableRows(IrExpr written, IrType? narrow) => written is IrGlobalRef { Global: var table } ? this._globalNames[table]
      : CppTables.Elements(written) is { } values ? this.TableElements(narrow ?? written.Type.Element!, values)
      : $"{{{{{string.Join(", ", CppTables.Listed(written)!.Select(row => this.TableRows(row, narrow)))}}}}}";

    /// <summary>A copy of a table for a static field, whose type the header has (#4807).</summary>
    /// <param name="table">The name of the table or the row.</param>
    /// <param name="type">The type of the field or the row.</param>
    /// <param name="lengths">The number of its elements, and of the rows in it.</param>
    private string TableCopy(string table, IrType type, IReadOnlyList<int> lengths) => $"{this.CppType(type, inHeader: false, CppForm.Of(type))}"
      + (lengths.Count == 1 ? $"({table}.begin(), {table}.end())" : $"{{{string.Join(", ", Enumerable.Range(0, lengths[0]).Select(row => this.TableCopy($"{table}[{row}]", type.Element!, [.. lengths.Skip(1)])))}}}");

    private string TableElements(IrType element, IEnumerable<long> values) => $"{{{string.Join(", ", values.Select(value => this.FormatGiven(element, value)))}}}";

    private string FormatFunctionSignature(IrFunction fn, string cppName, bool inHeader, bool withParamNames, int skipParams = 0) {
      var ret = this.CppType(fn.ReturnType, inHeader, this._forms.ResultOf(fn));
      var modes = this._forms.Modes(fn);
      var names = CppNaming.Parameters(fn.Parameters.Skip(skipParams).Select(parameter => parameter.Name));
      var sb = new StringBuilder();
      sb.Append(ret).Append(' ').Append(cppName).Append('(');
      var first = true;
      for (var i = skipParams; i < fn.Parameters.Count; ++i) {
        if (!first)
          sb.Append(", ");
        first = false;
        var p = fn.Parameters[i];
        sb.Append(this.FormatParamType(fn, p, modes[i], inHeader));
        if (withParamNames)
          sb.Append(' ').Append(names[i - skipParams]);
      }
      sb.Append(')');
      return sb.ToString();
    }

    private string EmitFunctionDefinition(IrFunction fn, string cppName) {
      this._currentFunction = fn;
      this._locals.Clear();
      this.EnterClosures(fn);
      this._unread = CppUnread.Of(fn.Body, local => this._forms.Of(fn.Name, local) is { Length: not null });
      this._asyncElementType = null;
      this._seqVecName = null;
      this._tempCounter = 0;

      var taken = new HashSet<string>(StringComparer.Ordinal);
      foreach (var p in fn.Parameters) {
        var name = CppNaming.Free(CppNaming.Identifier(p.Name, "p"), taken.Contains);
        taken.Add(name);
        this._locals[p] = name;
      }
      foreach (var local in fn.Locals) {
        var name = CppNaming.Free(CppNaming.Identifier(local.Name, "v"), taken.Contains);
        taken.Add(name);
        this._locals[local] = name;
      }

      this._variableNames = taken;
      var modes = this._forms.Modes(fn);
      var ret = this.CppType(fn.ReturnType, inHeader: false, this._forms.ResultOf(fn));
      var usedLocals = CollectReferencedLocals(fn.Body);

      var text = new StringBuilder();
      text.Append(ret).Append(' ').Append(cppName).Append('(');
      for (var i = 0; i < fn.Parameters.Count; ++i) {
        if (i > 0)
          text.Append(", ");
        var p = fn.Parameters[i];
        if (!usedLocals.Contains(p))
          text.Append("[[maybe_unused]] ");
        text.Append(this.FormatParamType(fn, p, modes[i], inHeader: false)).Append(' ').Append(this._locals[p]);
      }
      text.Append(") {\n");
      this.EmitFunctionBodyWithSemantics(fn, fn.Parameters, usedLocals, taken, text, 1);
      text.Append("}\n");

      this._variableNames = [];
      this._currentFunction = null;
      (this._capturedLocals, this._cells) = ([], []);
      this._asyncElementType = null;
      this._seqVecName = null;
      return text.ToString();
    }

    private void EmitFunctionBodyWithSemantics(
      IrFunction fn,
      IReadOnlyList<IrLocal> parameters,
      HashSet<IrLocal> usedLocals,
      HashSet<string> taken,
      StringBuilder text,
      int indent) {
      var pad = Indent(indent);
      if (IrSequences.IsIterator(fn)) {
        var elemType = fn.ReturnType.Element!;
        var elemCpp = this.CppType(elemType, inHeader: false, this._forms.ResultOf(fn)?.Element);
        var seqVar = this.Temp("ply_seq");
        this._sourceIncludes.Add("<vector>");
        var usedParams = parameters.Where(usedLocals.Contains).ToList();
        var captures = new List<string>();
        var savedParamNames = new List<(IrLocal Param, string CapturedName, string LocalName)>();
        if (this._currentThis is not null)
          captures.Add("this");
        foreach (var p in usedParams) {
          var cap = this.Temp("ply_cap");
          captures.Add($"{cap} = {this._locals[p]}");
          savedParamNames.Add((p, cap, this._locals[p]));
        }
        text.Append(pad).Append("return [").AppendJoin(", ", captures).Append("]() -> std::vector<").Append(elemCpp).Append("> {\n");
        var innerPad = Indent(indent + 1);
        foreach (var (p, cap, lname) in savedParamNames) {
          if (this._cells.Contains(p)) {
            this._sourceIncludes.Add("<memory>");
            var cell = CppNaming.Free("ply_cell_" + lname, taken.Contains);
            taken.Add(cell);
            this._locals[p] = cell;
            text.Append(innerPad).Append("auto ").Append(cell).Append(" = std::make_shared<").Append(this.TypeOf(p)).Append(">(").Append(cap).Append(");\n");
          } else {
            text.Append(innerPad).Append("auto ").Append(lname).Append(" = ").Append(cap).Append(";\n");
          }
        }
        text.Append(innerPad).Append("std::vector<").Append(elemCpp).Append("> ").Append(seqVar).Append("{};\n");
        this._seqVecName = seqVar;
        this.EmitBlockStatements(fn.Body, text, indent + 1);
        this._seqVecName = null;
        text.Append(innerPad).Append("return ").Append(seqVar).Append(";\n");
        text.Append(pad).Append("};\n");
        return;
      }

      foreach (var p in parameters) {
        if (!this._cells.Contains(p))
          continue;
        this._sourceIncludes.Add("<memory>");
        var orig = this._locals[p];
        var cell = CppNaming.Free("ply_cell_" + orig, taken.Contains);
        taken.Add(cell);
        this._locals[p] = cell;
        text.Append(pad).Append("auto ").Append(cell).Append(" = std::make_shared<").Append(this.TypeOf(p)).Append(">(").Append(orig).Append(");\n");
      }

      if (fn.IsAsync) {
        var elemType = fn.ReturnType.Element!;
        var elemCpp = this.CppType(elemType, inHeader: false, this._forms.ResultOf(fn)?.Element);
        this._sourceIncludes.Add("<exception>");
        text.Append(pad).Append("try {\n");
        this._asyncElementType = elemType;
        this.EmitBlockStatements(fn.Body, text, indent + 1);
        if (elemType.Representation == IrType.Void && (fn.Body.Statements.Count == 0 || fn.Body.Statements[^1] is not IrReturn))
          text.Append(Indent(indent + 1)).Append("return PlyTask<void>::completed();\n");
        this._asyncElementType = null;
        text.Append(pad).Append("} catch (...) {\n");
        text.Append(Indent(indent + 1)).Append("return PlyTask<").Append(elemCpp).Append(">::from_exception(std::current_exception());\n");
        text.Append(pad).Append("}\n");
        return;
      }

      this.EmitBlockStatements(fn.Body, text, indent);
    }

    private string FormatParamType(IrFunction fn, IrLocal parameter, ParamMode mode, bool inHeader) {
      // The parameter names the exception of the caller, whatever its class is.
      if (CppExceptions.IsException(parameter.Type))
        return $"const {this.ReferredException(parameter.Type.ClassType!, inHeader)}&";

      if (this._tables.LengthsOf(fn.Name, parameter) is { } lengths) {
        (inHeader ? this._headerIncludes : this._sourceIncludes).Add("<array>");
        return $"const {this.TableType(parameter.Type, lengths, inHeader)}&";
      }

      if (this._objects.Holds(fn.Name, parameter))
        return $"{this._typeNames[parameter.Type.ClassType!]}&";

      var baseType = this.CppType(parameter.Type, inHeader, this._forms.Of(fn.Name, parameter));
      return mode switch {
        ParamMode.ConstRef => $"const {baseType}&",
        ParamMode.MutRef => $"{baseType}&",
        _ => baseType
      };
    }

    /// <summary>The element of a pointer or view with the <c>volatile</c> its type has.</summary>
    private static string Qualified(IrType type, string element) => type.IsVolatile ? "volatile " + element : element;

    /// <summary>The C++ type of a container, without the pointer that may hold it.</summary>
    private string HeldType(IrType type, bool inHeader, CppForm? form) {
      var elem = this.CppType(type.Element!, inHeader, form?.Element);
      switch (type.Kind) {
        case IrTypeKind.Map:
          this.UseTypeHelper(CppHelpers.PlyMap, inHeader);
          return $"PlyMap<{this.CppType(type.Key!, inHeader, form?.Key)}, {elem}, {(type.Order == MapOrder.SlotReuse ? "true" : "false")}>";
        case IrTypeKind.Set:
          this.UseTypeHelper(CppHelpers.PlySet, inHeader);
          return $"PlySet<{elem}, {(type.Order == MapOrder.SlotReuse ? "true" : "false")}>";
        default:
          (inHeader ? this._headerIncludes : this._sourceIncludes).Add(form?.Length is null ? "<vector>" : "<array>");
          return form?.Length is { } length ? string.Create(CultureInfo.InvariantCulture, $"std::array<{elem}, {length}>") : $"std::vector<{elem}>";
      }
    }

    /// <summary>The C++ type of a value.</summary>
    /// <param name="type">Its type in the IR.</param>
    /// <param name="inHeader">Whether the header has to declare what the type needs.</param>
    /// <param name="form">The form of the place that holds it; <see langword="null"/> for a value by itself.</param>
    private string CppType(IrType type, bool inHeader, CppForm? form = null) {
      var includes = inHeader ? this._headerIncludes : this._sourceIncludes;
      if (type.EnumType is { } enumType)
        return this._typeNames[enumType];

      switch (type.Kind) {
        case IrTypeKind.Void: return "void";
        case IrTypeKind.Bool: return "bool";
        case IrTypeKind.I8: includes.Add("<cstdint>"); return "std::int8_t";
        case IrTypeKind.U8: includes.Add("<cstdint>"); return "std::uint8_t";
        case IrTypeKind.I16: includes.Add("<cstdint>"); return "std::int16_t";
        case IrTypeKind.U16: includes.Add("<cstdint>"); return "std::uint16_t";
        case IrTypeKind.I32: includes.Add("<cstdint>"); return "std::int32_t";
        case IrTypeKind.U32: includes.Add("<cstdint>"); return "std::uint32_t";
        case IrTypeKind.I64: includes.Add("<cstdint>"); return "std::int64_t";
        case IrTypeKind.U64: includes.Add("<cstdint>"); return "std::uint64_t";
        case IrTypeKind.F32: return "float";
        case IrTypeKind.F64: return "double";
        case IrTypeKind.BigInt: this.UseTypeHelper(CppHelpers.PlyBigInt, inHeader); return CppHelpers.PlyBigInt;
        case IrTypeKind.String:
          includes.Add("<string>");
          if (form is not { IsOptionalText: true })
            return this.TextType;
          includes.Add("<optional>");
          return $"std::optional<{this.TextType}>";
        case IrTypeKind.Array or IrTypeKind.List or IrTypeKind.Map or IrTypeKind.Set: {
          var held = this.HeldType(type, inHeader, form);
          if (form is not { IsShared: true })
            return held;
          includes.Add("<memory>");
          return $"std::shared_ptr<{held}>";
        }
        case IrTypeKind.Optional when HoldsContainer(type):
          return this.CppType(type.Underlying!, inHeader, form!.Element);
        case IrTypeKind.Optional:
          includes.Add("<optional>");
          return $"std::optional<{this.CppType(type.Underlying!, inHeader, form?.Element)}>";
        case IrTypeKind.Struct:
          return this._typeNames[type.StructType!];
        case IrTypeKind.Object:
          if (type.ClassType is { } cls && IrExceptionClass.IsException(cls))
            return this.HeldException(cls, inHeader);
          // A reference of any class, as the dynamic type holds it.
          if (type == IrVariants.RootObjectType) {
            includes.Add("<memory>");
            return "std::shared_ptr<void>";
          }

          // A class the module does not declare has no C++ class.
          if (!this._typeNames.TryGetValue(type.Declaration!, out var declared)) {
            this.ReportUnsupportedType(type);
            return "int";
          }
          includes.Add("<memory>");
          return $"std::shared_ptr<{declared}>";
        case IrTypeKind.Function: {
          includes.Add("<functional>");
          var sig = type.Signature!;
          var retType = this.CppType(sig.Result, inHeader, form?.Element);
          var parms = string.Join(", ", sig.Parameters.Select((p, index) => this.CppType(p, inHeader, form?.Part(index + 1))));
          return $"std::function<{retType}({parms})>";
        }
        case IrTypeKind.Sequence: {
          includes.Add("<functional>");
          includes.Add("<vector>");
          return $"std::function<std::vector<{this.CppType(type.Element!, inHeader, form?.Element)}>()>";
        }
        case IrTypeKind.Async: {
          this.UseTypeHelper(CppHelpers.PlyTask, inHeader);
          return $"PlyTask<{this.CppType(type.Element!, inHeader, form?.Element)}>";
        }
        case IrTypeKind.Span: {
          // A volatile view is a span of volatile elements: every access through it is one volatile access (#146).
          var elem = Qualified(type, this.CppType(type.Element!, inHeader));
          if (this._profile.HasSpanHeader) {
            includes.Add("<span>");
            return $"std::span<{elem}>";
          }
          this.UseTypeHelper(CppHelpers.PlySpan, inHeader);
          return $"PlySpan<{elem}>";
        }
        case IrTypeKind.ReadOnlySpan: {
          var elem = Qualified(type, this.CppType(type.Element!, inHeader));
          if (this._profile.HasSpanHeader) {
            includes.Add("<span>");
            return $"std::span<const {elem}>";
          }
          this.UseTypeHelper(CppHelpers.PlySpan, inHeader);
          return $"PlySpan<const {elem}>";
        }
        case IrTypeKind.Memory or IrTypeKind.ReadOnlyMemory:
          // A memory may outlive what its array was in, so it shares the array (#3894).
          this.UseTypeHelper(CppHelpers.PlyMemory, inHeader);
          return $"PlyMemory<{(CppReadViews.IsReadOnly(type) ? "const " : "")}{Qualified(type, this.CppType(type.Element!, inHeader))}>";
        case IrTypeKind.Pointer:
          return $"{Qualified(type, this.CppType(type.Element!, inHeader))}*";
        case IrTypeKind.Variant:
          return this.VariantType(inHeader);
        case IrTypeKind.Union:
          // A closed union (#1603) is std::variant of its members in their order: the tag is the index, so two members of one C++ type stay apart.
          includes.Add("<variant>");
          return $"std::variant<{string.Join(", ", type.UnionType!.Members.Select((member, index) => this.CppType(member, inHeader, form?.Part(index))))}>";
        default:
          this.ReportUnsupportedType(type);
          return "int";
      }
    }

    private string UnsignedCppType(IrType type) {
      this._sourceIncludes.Add("<cstdint>");
      return type.Integral.Kind switch {
        IrTypeKind.I8 or IrTypeKind.U8 => "std::uint8_t",
        IrTypeKind.I16 or IrTypeKind.U16 => "std::uint16_t",
        IrTypeKind.I32 or IrTypeKind.U32 => "std::uint32_t",
        _ => "std::uint64_t"
      };
    }

    /// <summary>The value a variable, a field or a global has before one is given to it, where its type is named.</summary>
    private string DefaultValue(IrType type, CppForm? form) {
      if (HoldsContainer(type) || (CppForm.IsContainer(type) && form is { IsShared: true }))
        return "nullptr";
      if (type.IsOptional || form is { IsOptionalText: true }) {
        this._sourceIncludes.Add("<optional>");
        return "std::nullopt";
      }
      if (type.IsObject || type.IsPointer)
        return "nullptr";
      if (type.Representation == IrType.Bool)
        return "false";
      if (type.Representation == IrType.F32)
        return "0.0f";
      if (type.Representation == IrType.F64)
        return "0.0";
      if (type.IsEnum)
        return $"{this.CppType(type, inHeader: false)}{{}}";
      if (type.IsInteger)
        return this.FormatGiven(type, 0);
      return $"{this.CppType(type, inHeader: false, form)}{{}}";
    }

    private void UseTypeHelper(string name, bool inHeader) {
      if (inHeader || this._headerHelpers.Contains(name)) {
        if (this._headerHelpers.Add(name))
          foreach (var header in CppHelpers.Get(name, this._isWide).Headers)
            this._headerIncludes.Add(header);
      } else {
        this.UseHelper(name);
      }
    }

    private void UseHelper(string name) {
      if (name == CppHelpers.WhenAll && !this._headerHelpers.Contains(CppHelpers.PlyTask))
        this.UseHelper(CppHelpers.PlyTask);
      if (!this._usedHelpers.Add(name))
        return;
      foreach (var header in CppHelpers.Get(name, this._isWide).Headers)
        this._sourceIncludes.Add(header);
    }

    /// <summary>Uses the last of the helpers, with the ones it calls in front of it.</summary>
    private string Helper(params ReadOnlySpan<string> names) {
      foreach (var name in names)
        this.UseHelper(name);

      return names[^1];
    }

    private string Temp(string prefix = "ply_t")
      => prefix + (++this._tempCounter).ToString(CultureInfo.InvariantCulture);

    /// <summary>Takes up what the closures of a function share with it.</summary>
    private void EnterClosures(IrFunction function) {
      this._recursive = CppRecursiveFunctions.Of(function);
      this._capturedLocals = [.. CppInPlace.Captured(function.Body).Where(local => this._recursive.Of(local) is null)];
      this._cells = CppCells.Of(function, this._capturedLocals, local => this._forms.Of(function.Name, local) is { IsShared: true });
    }

    private string LocalName(IrLocal local) => this._locals[local];

    private string LocalAccess(IrLocal local)
      => this._cells.Contains(local) ? $"(*{this._locals[local]})" : this._locals[local];

    private void ReportUnsupportedType(IrType type)
      => this.Problems.Add(Diagnostic.Create(UnsupportedType, null, type.ToString(), this._profile.Name) with {
        Cause = this._currentFunction is { } f ? $"function {f.Name}" : this._module.Name
      });

    private string ReportUnsupportedConstruct(string detail) {
      this.Problems.Add(Diagnostic.Create(UnsupportedConstruct, null, detail) with {
        Cause = this._currentFunction is { } f ? $"function {f.Name}" : this._module.Name
      });
      return "0";
    }

    private string ReportUnsupportedIntrinsic(IrIntrinsicOp op) {
      this.Problems.Add(Diagnostic.Create(UnsupportedIntrinsic, null, op.ToString()) with {
        Cause = this._currentFunction is { } f ? $"function {f.Name}" : this._module.Name
      });
      return "0";
    }

    private static string Indent(int level) => new(' ', level * 2);

    private static HashSet<IrLocal> CollectReferencedLocals(IrBlock body)
      => [.. IrClosures.Named(body), .. CppReferences.Used(body)];

  }

}
