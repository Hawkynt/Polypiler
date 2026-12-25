using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Batch;

/// <summary>Emits standalone pure MS-DOS 6.22 <c>COMMAND.COM</c> Batch scripts from verified IR modules.</summary>
public static partial class DosBatchEmitter {

  /// <summary>The MS-DOS 6.22 COMMAND.COM target profile.</summary>
  public const string Profile = "dos622";

  /// <summary>A construct or generated resource requirement outside the DOS profile.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY2851", DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct, "'{0}' cannot be emitted for the dos622 Batch profile", "batch.backend.dos622");

  /// <summary>The width of a limb of the DOS profile: one hexadecimal digit, the operand of its nibble tables (ADR 0303).</summary>
  public const int LimbWidth = 4;

  /// <summary>
  /// The legalization of the DOS profile (ADR 0301, ADR 0303): the chosen part of every alternative, then
  /// the sequence operations as the loops the profile writes, whose counters and sums are arithmetic too, then
  /// the integer arithmetic of 32 and 64 bits as calls of the limb library at 4-bit limbs, whose helpers
  /// compute on values within a byte. The profile keeps what it computes itself: an operation on values
  /// within a byte, a conversion, the limb access, and the equality of two integers, which compares their
  /// digits in one <c>IF</c>. Legalizing a legalized module changes nothing.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="implementations">Gives the libraries as one module; asked only when a call needs it.</param>
  /// <returns>The legalized module.</returns>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(implementations);
    var legalized = LibraryLegalization.Lower(SequenceFusion.Run(AlternativeSelection.Select(module)), implementations, NarrowIntegerLibrary.Rewrite(LimbWidth, NarrowPrimitives.Equality));
    return NarrowIntegerLibrary.Specialize(legalized, LimbWidth);
  }

  /// <summary>Checks that a verified module can be emitted under the DOS profile.</summary>
  public static IReadOnlyList<Diagnostic> Check(IrModule module)
    => AlternativeSelection.Refusals(module, "MS-DOS Batch") is { Count: > 0 } alternatives ? alternatives : Build(module).Diagnostics;

  /// <summary>Emits one ASCII CRLF batch file for a module accepted by <see cref="Check"/>.</summary>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module) {
    var (lines, diagnostics) = Build(module);
    if (diagnostics.Count > 0)
      throw new ArgumentException(diagnostics[0].Message, nameof(module));
    return [new("kernel.bat", string.Join("\r\n", lines) + "\r\n")];
  }

  private static (IReadOnlyList<string> Lines, IReadOnlyList<Diagnostic> Diagnostics) Build(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var verification = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "DOS Batch").Select(refusal => Unsupported.At(refusal))).Concat(IrCursors.Refusals(module, "DOS Batch").Select(refusal => Unsupported.At(refusal))).ToList();
    if (verification.Count > 0)
      return ([], verification);

    // Batch has no volatile access (#146).
    var volatiles = IrVolatileTypes.Of(module);
    if (volatiles.Count > 0)
      return ([], [.. volatiles.Select(use => Diagnostic.Create(Unsupported, null, $"volatile access through {use.Type} in {use.Function}"))]);

    // This target has no form of a reference to storage yet: C#, JavaScript and Python write them (#1997, ADR 0013).
    var references = IrReferences.Of(module);
    if (references.Count > 0)
      return ([], [.. references.Select(function => Diagnostic.Create(Unsupported, null, $"reference to storage in {function}"))]);

    // The bit casts, checked reinterpretations and overlay unions of #375 have no target form yet (docs/reference/overlays.md).
    var overlays = IrOverlays.Of(module);
    if (overlays.Count > 0)
      return ([], [.. overlays.Select(name => Diagnostic.Create(Unsupported, null, $"bit cast or overlay union in {name}"))]);
    // The packed records and packed loads and stores of #377 have no target form yet (docs/reference/packed-bit-fields.md).
    var packed = IrPackedFields.Of(module);
    if (packed.Count > 0)
      return ([], [.. packed.Select(name => Diagnostic.Create(Unsupported, null, $"packed bit field in {name}"))]);

    // The streams of #378 have no target form yet (docs/reference/streams.md).
    var streams = IrStreams.Of(module);
    if (streams.Count > 0)
      return ([], [.. streams.Select(name => Diagnostic.Create(Unsupported, null, $"stream in {name}"))]);

    // A map or a set in the JVM's order (#2777) has no form here; the C# backend keeps it.
    var javaHashed = IrCollections.JavaHashed(module);
    if (javaHashed.Count > 0)
      return ([], [.. javaHashed.Select(name => Diagnostic.Create(Unsupported, null, $"a map or a set in the JVM's order in {name}"))]);

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return ([], [.. digests.Select(name => Diagnostic.Create(Unsupported, null, $"a digest in {name}"))]);

    try {
      var lowered = SequenceFusion.Run(module);
      var writer = new Writer(lowered);
      writer.EmitAll();
      return (writer.Lines, []);
    } catch (Refusal error) {
      return ([], [Diagnostic.Create(Unsupported, null, error.Message)]);
    }
  }

  private sealed class Refusal(string detail) : Exception(detail);

  private readonly record struct SlotRef(string Lo, string? Hi = null) {
    public bool Is64 => this.Hi is not null;
  }

  private sealed record TryContext(string UnwindLabel, string? FinallyLabel, int FinIndex);
  private sealed record LoopTargets(string? Break, string? Continue, int TryDepth);

  private sealed partial class Writer {

    private const int _environmentCapacity = 32768;
    private const int _inheritedEnvironmentBytes = 1024;
    private const int _lineLimit = 127;
    private const int _digitCount = 8;
    private const int _stringPoolCapacity = 31;
    private const int _maxStringBytes = 100;
    private const string _hex = "0123456789ABCDEF";
    private const string _carry = "PLYC";
    private const string _digitResult = "PLYD";
    private const string _continuation = "PLYN";
    private const string _continuation1 = "PLYN1";
    private const string _continuation2 = "PLYN2";
    private const string _flag = "PLYF";
    private const string _retAddr = "PLYRA";
    private const string _output = "PLYOUT";
    private const string _outputHi = "PLYOH";
    private const string _outputLo = "PLYOL";
    private const string _print = "PLYPRINT";
    private const string _end = "PLYEND";
    private const string _trapLabel = "PLYTRAP";
    private const string _initLabel = "PLYINIT";

    private readonly IrModule _module;
    private readonly IrFunction? _simpleKernel;
    private readonly int _memoryCapacity;
    private readonly Dictionary<string, IrFunction> _functionsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _functionIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _recursiveFunctions = new(StringComparer.Ordinal);
    private readonly Dictionary<IrClassType, int> _classIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrInterfaceType, int> _interfaceIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrStructType, int> _structIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrField, int> _fieldOffsets = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrStructType, int> _structSizes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrClassType, int> _classSizes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrGlobal, SlotRef> _globalSlots = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrModuleConst, SlotRef> _constSlots = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrMethod, int> _virtualSlotIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrMethod, int> _interfaceMethodIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _internedStrings = new(StringComparer.Ordinal);
    private readonly List<string> _internedStringList = [];
    private readonly Dictionary<string, int> _fnIdMap = new(StringComparer.Ordinal);
    private readonly List<(int Id, string Label, int Kind, int Arity)> _delegateTargets = [];
    private readonly List<(int Id, string Label)> _sequenceTargets = [];
    private readonly Queue<(IrFunction Fn, int FnId, IReadOnlyList<IrLocal> Captures)> _pendingLambdas = new();
    private readonly Queue<(IrFunction OwnerFn, int CbFnId, string CbLabel, IrLocal Element, IrBlock Body, Dictionary<IrLocal, SlotRef> Locals, HashSet<IrLocal> Captured, HashSet<IrLocal> AddrTaken)> _pendingCallbacks = new();

    private readonly HashSet<string> _reservedVars = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _usedHelpers = new(StringComparer.Ordinal);
    private readonly HashSet<IrStructType> _neededStructCopies = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrStructType> _neededStructEqs = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrClassType> _neededRecordEqs = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrMethod> _neededVirtualDispatch = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrMethod> _neededInterfaceDispatch = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrEnumType> _neededEnumToString = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrEnumType> _neededEnumIsDefined = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _emittedCode = [];
    private readonly List<string> _extraSubroutines = [];

    private int _environmentBytes = _inheritedEnvironmentBytes + 1;
    private int _nextLabel;
    private int _nextHelperLabel;
    private int _nextLocalSlot;
    private int _nextTempSlot;
    private int _nextGlobalSlot;
    private int _nextFunctionId;
    private int _nextDelegateId = 1;
    private int _nextSequenceId = 1;
    private int _nextForEachId;
    private int _maxArgWords;

    private bool _needsAdder;
    private bool _needsNot;
    private bool _needsAnd;
    private bool _needsOr;
    private bool _needsXor;
    private bool _needsCompare;
    private bool _needsSignFlip;
    private bool _needsShiftLeft;
    private bool _needsShiftRight;
    private bool _needsInc;
    private bool _needsDec;
    private bool _needsMemory;
    private bool _needsStrings;
    private bool _usesTempBatch;
    private bool _needsExceptions;
    private bool _needsIsa;
    private bool _needsInit;
    private bool _hasKernelReturn;
    private bool _needsRethrow;
    private bool _needsParamParser;
    private bool _needsParamParser64;

    private List<string> _activeOut;

    public List<string> Lines { get; } = ["@ECHO OFF"];

    public Writer(IrModule module) {
      this._module = module;
      this._activeOut = this._emittedCode;
      this._simpleKernel = BatchEmitter.Kernel(module);
      this.ValidateModule();
      this._memoryCapacity = UsesCollections(module) ? 240 : 64;
      this.BuildTables();
    }

    private static bool UsesCollections(IrModule module) {
      foreach (var fn in module.Functions) {
        if (IrSequences.Statements(fn.Body).Any(s => s is IrForEachCollection))
          return true;
        foreach (var node in IrTree.Nodes(fn.Body))
          if (node is IrCollection)
            return true;
      }

      return false;
    }

    private void ValidateModule() {
      if (this._module.ForeignFunctions.Count > 0)
        throw new Refusal("foreign native interop functions");

      foreach (var type in this._module.Types) {
        if (type is IrStructType st)
          foreach (var field in st.Fields)
            RequireSupportedType(field.Type);
        else if (type is IrClassType cl)
          foreach (var field in cl.Fields)
            RequireSupportedType(field.Type);
      }

      foreach (var constant in this._module.Constants)
        RequireSupportedType(constant.Type);

      foreach (var global in this._module.Globals)
        RequireSupportedType(global.Type);

      foreach (var function in this._module.Functions) {
        RequireSupportedType(function.ReturnType);
        foreach (var p in function.Parameters)
          RequireSupportedType(p.Type);
        foreach (var l in function.Locals)
          RequireSupportedType(l.Type);
      }
    }

    private static void RequireSupportedType(IrType type) {
      if (type.IsBigInt)
        throw new Refusal("BigInt");
      if (type.IsFloat)
        throw new Refusal(type.ToString());
      if (type.Element is { } elem)
        RequireSupportedType(elem);
      if (type.Key is { } key)
        RequireSupportedType(key);
      if (type.Underlying is { } under)
        RequireSupportedType(under);
      if (type.Signature is { } sig) {
        RequireSupportedType(sig.Result);
        foreach (var param in sig.Parameters)
          RequireSupportedType(param);
      }
    }

    private static int WordSize(IrType type) => type.Integral.IsLong ? 2 : 1;

    private void BuildTables() {
      var nextTypeId = 1;
      foreach (var ex in IrExceptionClass.All) {
        this._classIds[ex] = nextTypeId++;
        var offset = 0;
        foreach (var field in ex.Fields) {
          this._fieldOffsets[field] = offset;
          offset += WordSize(field.Type);
        }

        this._classSizes[ex] = 1 + offset;
      }

      foreach (var decl in this._module.Types) {
        switch (decl) {
          case IrClassType cl:
            this._classIds[cl] = nextTypeId++;
            break;
          case IrInterfaceType iface:
            this._interfaceIds[iface] = nextTypeId++;
            foreach (var method in iface.Methods)
              this._interfaceMethodIds[method] = this._interfaceMethodIds.Count + 1;
            break;
          case IrStructType st:
            this._structIds[st] = this._structIds.Count + 1;
            var soff = 0;
            foreach (var field in st.Fields) {
              this._fieldOffsets[field] = soff;
              soff += WordSize(field.Type);
            }

            this._structSizes[st] = Math.Max(1, soff);
            break;
        }
      }

      foreach (var cl in this._module.Types.OfType<IrClassType>()) {
        var offset = 0;
        foreach (var field in cl.AllFields) {
          this._fieldOffsets[field] = offset;
          offset += WordSize(field.Type);
        }

        this._classSizes[cl] = 1 + offset;
        foreach (var method in cl.Methods)
          if (method.IsVirtual && ReferenceEquals(method.Root, method))
            this._virtualSlotIds.TryAdd(method, this._virtualSlotIds.Count + 1);
      }

      foreach (var fn in this._module.Functions) {
        this._functionsByName[fn.Name] = fn;
        this._functionIds[fn.Name] = this._nextFunctionId++;
      }

      foreach (var constant in this._module.Constants)
        this._constSlots[constant] = this.AllocateGlobalSlot(constant.Type);

      foreach (var global in this._module.Globals)
        this._globalSlots[global] = this.AllocateGlobalSlot(global.Type);

      this.AnalyzeRecursion();
    }

    private void AnalyzeRecursion() {
      var callGraph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
      foreach (var fn in this._module.Functions) {
        var edges = new HashSet<string>(StringComparer.Ordinal);
        callGraph[fn.Name] = edges;
        foreach (var node in IrTree.Nodes(fn.Body)) {
          switch (node) {
            case IrCall call when this._functionsByName.ContainsKey(call.Function):
              edges.Add(call.Function);
              break;
            case IrMethodCall mc:
              if (mc.Kind == IrMethodCallKind.Direct) {
                edges.Add(mc.Method.Function);
              } else {
                foreach (var cl in this._module.Types.OfType<IrClassType>())
                  foreach (var m in cl.Methods)
                    if (m.Dispatch != IrDispatch.Abstract)
                      edges.Add(m.Function);
              }

              break;
          }
        }
      }

      foreach (var fn in this._module.Functions) {
        if (Reaches(fn.Name, fn.Name, callGraph))
          this._recursiveFunctions.Add(fn.Name);
      }
    }

    private static bool Reaches(string start, string target, Dictionary<string, HashSet<string>> graph) {
      var visited = new HashSet<string>(StringComparer.Ordinal);
      var stack = new Stack<string>();
      if (graph.TryGetValue(start, out var direct))
        foreach (var next in direct)
          stack.Push(next);
      while (stack.Count > 0) {
        var current = stack.Pop();
        if (current == target)
          return true;
        if (visited.Add(current) && graph.TryGetValue(current, out var edges))
          foreach (var next in edges)
            stack.Push(next);
      }

      return false;
    }

    private bool IsAbstractOrInterfaceStub(IrFunction function) {
      foreach (var iface in this._module.Types.OfType<IrInterfaceType>())
        if (iface.Methods.Any(m => m.Function == function.Name))
          return true;
      foreach (var cl in this._module.Types.OfType<IrClassType>())
        if (cl.Methods.Any(m => m.Function == function.Name && m.Dispatch == IrDispatch.Abstract))
          return true;
      return false;
    }

    // Environment budget accounting: NAME=VALUE\0 = nameLength + valueLength + 2 bytes.
    private void Reserve(int nameLength, int valueLength, int entries = 1) {
      this._environmentBytes += entries * (nameLength + valueLength + 2);
      if (this._environmentBytes > _environmentCapacity)
        throw new Refusal($"generated environment exceeds {_environmentCapacity} bytes including the {_inheritedEnvironmentBytes}-byte inherited allowance");
    }

    private void ReserveVar(string name, int valueLength) {
      if (this._reservedVars.Add(name))
        this.Reserve(name.Length, valueLength);
    }

    private void ReserveSlotVars(string slot) {
      if (this._reservedVars.Add(slot))
        this.Reserve(slot.Length + 1, 1, _digitCount);
    }

    private string AllocateLocalWord() {
      if (this._frame is not null)
        return this.AllocateFrameWord();

      var slot = Slot('V', this._nextLocalSlot++);
      this.ReserveSlotVars(slot);
      return slot;
    }

    private SlotRef AllocateLocalSlot(IrType type) {
      if (type.Integral.IsLong) {
        var hi = this.AllocateLocalWord();
        var lo = this.AllocateLocalWord();
        return new(lo, hi);
      }

      return new(this.AllocateLocalWord());
    }

    private SlotRef AllocateGlobalSlot(IrType type) {
      if (type.Integral.IsLong) {
        var hi = $"G{this._nextGlobalSlot++.ToString("X2", CultureInfo.InvariantCulture)}";
        var lo = $"G{this._nextGlobalSlot++.ToString("X2", CultureInfo.InvariantCulture)}";
        this.ReserveSlotVars(hi);
        this.ReserveSlotVars(lo);
        return new(lo, hi);
      }

      var s = $"G{this._nextGlobalSlot++.ToString("X2", CultureInfo.InvariantCulture)}";
      this.ReserveSlotVars(s);
      return new(s);
    }

    private string TempSlot(int index) {
      var slot = Slot(this._frame is null ? 'T' : 'W', index);
      this.ReserveSlotVars(slot);
      return slot;
    }

    private string Reg(int index) {
      var r = "R" + _hex[index];
      this.ReserveSlotVars(r);
      return r;
    }

    private string ArgReg(int index) {
      if (index >= 16)
        throw new Refusal("call arity exceeding 16 argument words");
      if (index + 1 > this._maxArgWords)
        this._maxArgWords = index + 1;
      var p = "P" + _hex[index];
      this.ReserveSlotVars(p);
      return p;
    }

    private static string Slot(char kind, int number) => $"{kind}{number.ToString("X3", CultureInfo.InvariantCulture)}";
    private static string Digit(string slot, int index) => slot + _hex[index];
    private static string Read(string name) => $"%{name}%";
    private static string FnLabel(int id) => "F" + id.ToString("X3", CultureInfo.InvariantCulture);
    private static string ExitLabel(int id) => "E" + id.ToString("X3", CultureInfo.InvariantCulture);
    private static string CliLabel(int id) => "C" + id.ToString("X3", CultureInfo.InvariantCulture);
    private static string RetReg(int id) => "RF" + id.ToString("X2", CultureInfo.InvariantCulture);

    private string Label() {
      if (this._nextLabel == 0x10000000)
        throw new Refusal("generated label count exceeds the DOS label namespace");
      return "L" + this._nextLabel++.ToString("X7", CultureInfo.InvariantCulture);
    }

    private string HelperLabel() => "H" + this._nextHelperLabel++.ToString("X5", CultureInfo.InvariantCulture);

    private void Line(string text) {
      if (text.Length > _lineLimit)
        throw new Refusal($"generated command longer than {_lineLimit} bytes");
      this._activeOut.Add(text);
    }

    private void Set(string name, string value) => this.Line($"SET {name}={value}");
    private void Mark(string label) => this.Line($":{label}");
    private void Jump(string label) => this.Line($"GOTO {label}");

    private void RequireL0() {
      this.ReserveVar(_carry, 1);
      this.ReserveVar(_digitResult, 1);
      this.ReserveVar(_continuation, 8);
    }

    private void RequirePairOperands() {
      this.ReserveVar("ZA", 1);
      this.ReserveVar("ZB", 1);
    }

    private void RequireCrumbTables() {
      this.RequireL0();
      this.RequirePairOperands();
      this.ReserveVar("ZH", 1);
      this.ReserveVar("ZL", 1);
      this.ReserveVar("Z1", 1);
      this.ReserveVar("Z2", 1);
      this.ReserveVar("ZU", 8);
    }

    private void RequireAdder() {
      this.RequireCrumbTables();
      this._needsAdder = true;
    }

    private void RequireNot() { this.RequireL0(); this._needsNot = true; }
    private void RequireAnd() { this.RequireCrumbTables(); this.ReserveVar("ZO", 1); this._needsAnd = true; }
    private void RequireOr() { this.RequireCrumbTables(); this.ReserveVar("ZO", 1); this._needsOr = true; }
    private void RequireXor() { this.RequireCrumbTables(); this.ReserveVar("ZO", 1); this._needsXor = true; }
    private void RequireCompare() { this.RequireL0(); this.RequirePairOperands(); this.ReserveVar(_flag, 1); this._needsCompare = true; }
    private void RequireSignFlip() { this.RequireL0(); this._needsSignFlip = true; }
    private void RequireShiftLeft() { this.RequireL0(); this._needsShiftLeft = true; }
    private void RequireShiftRight() { this.RequireL0(); this._needsShiftRight = true; }
    private void RequireInc() { this.RequireL0(); this._needsInc = true; }
    private void RequireDec() { this.RequireL0(); this._needsDec = true; }

    private void RequireL1() {
      this.RequireL0();
      this.ReserveVar(_continuation1, 8);
    }

    private void RequireL2() {
      this.RequireL1();
      this.ReserveVar(_continuation2, 8);
    }

    private void RequireHelper(string name) {
      this._usedHelpers.Add(name);
      if (name is "pdec" or "pdecu" or "pneg64" or "pd64u"
        or "pbit64" or "pdec6" or "pdec6u" or "pstq" or "pstc" or "plfnd" or "pmfnd" or "pmrem" or "pmalc")
        this.RequireL2();
      else
        this.RequireL1();
    }

    private void RequireMemory() {
      if (this._needsMemory)
        return;
      this._needsMemory = true;
      this._usesTempBatch = true;
      this.RequireL0();
      this.RequirePairOperands();
      this.Reg(0);
      this.Reg(1);
      this.ReserveVar("HP0", 1);
      this.ReserveVar("HP1", 1);
      // Reserve all linear memory words M010..M<cap-1>7 (4-char name, 1-char value, 8 nibbles = 56 bytes/word).
      this.Reserve(4, 1, (this._memoryCapacity - 1) * _digitCount);
    }

    private void RequireStrings() {
      if (this._needsStrings)
        return;
      this._needsStrings = true;
      this._usesTempBatch = true;
      this.RequireL0();
      this.RequirePairOperands();
      this.Reg(0);
      this.Reg(1);
      this.ReserveVar("SH0", 1);
      this.ReserveVar("SH1", 1);
      this.ReserveVar("PLYS", 40);
      this.ReserveVar("PLYQ", 40);
      // Reserve string pool ST01..ST1F (4-char name, budgeted 24-char avg value) + SL010/SL011 (length nibbles).
      this.Reserve(4, 24, _stringPoolCapacity);
      this.Reserve(5, 1, _stringPoolCapacity * 2);
    }

    private void RequireExceptions() {
      if (this._needsExceptions)
        return;
      this._needsExceptions = true;
      this.ReserveVar("PLYEX", 1);
      this.ReserveVar("ET0", 1);
      this.ReserveVar("ET1", 1);
      this.ReserveVar("PLYTR", 24);
      this.ReserveSlotVars("EO");
    }

    private int InternString(string text) {
      ValidateDosString(text);
      this.RequireStrings();
      if (this._internedStrings.TryGetValue(text, out var existing))
        return existing;
      var id = this._internedStringList.Count + 1;
      if (id > _stringPoolCapacity)
        throw new Refusal($"string pool exceeds {_stringPoolCapacity} entries");
      this._internedStrings[text] = id;
      this._internedStringList.Add(text);
      return id;
    }

    private static void ValidateDosString(string text) {
      if (text.Length > _maxStringBytes)
        throw new Refusal($"string literal longer than {_maxStringBytes} bytes");
      foreach (var ch in text) {
        if (ch is < ' ' or > '~')
          throw new Refusal("non-printable or non-ASCII text in string literal");
        if (ch is '<' or '>' or '|' or '"')
          throw new Refusal($"character '{ch}' cannot be safely emitted in MS-DOS 6.22 COMMAND.COM");
      }
    }

    private static string EscapeDosLiteral(string text) => text.Replace("%", "%%", StringComparison.Ordinal);

    private int RegisterDelegateTarget(string label, int kind, int arity) {
      var key = $"{label}:{kind}:{arity}";
      if (this._fnIdMap.TryGetValue(key, out var existing))
        return existing;
      var id = this._nextDelegateId++;
      this._fnIdMap[key] = id;
      this._delegateTargets.Add((id, label, kind, arity));
      return id;
    }

    private int RegisterSequenceTarget(string label) {
      var key = $"seq:{label}";
      if (this._fnIdMap.TryGetValue(key, out var existing))
        return existing;
      var id = this._nextSequenceId++;
      this._fnIdMap[key] = id;
      this._sequenceTargets.Add((id, label));
      return id;
    }

    public void EmitAll() {
      if (this._simpleKernel is { } kernel) {
        this.EmitSimpleKernel(kernel);
        return;
      }

      this.ReserveVar(_retAddr, 8);
      var helpers = this.FramedHelpers();
      foreach (var fn in this._module.Functions) {
        if (this.IsAbstractOrInterfaceStub(fn) || helpers.Contains(fn.Name))
          continue;
        this.EmitUserFunction(fn);
      }

      this.EmitFramedHelpers(helpers);

      this.DrainPendingSubroutines();

      this._needsInit = this._needsMemory
        || this._needsStrings
        || this._needsExceptions
        || this._module.Constants.Count > 0
        || this._module.Globals.Count > 0
        || this._module.Initializer is not null
        || this._recursiveFunctions.Count > 0;

      // Assemble final script into this.Lines.
      this._activeOut = this.Lines;
      if (this._needsInit) {
        var afterInit = this.Label();
        this.Set(_retAddr, afterInit);
        this.Jump(_initLabel);
        this.Mark(afterInit);
      }

      this.EmitCliDispatcher();
      var afterDispatcher = this.Lines.Count;
      this.Lines.AddRange(this._emittedCode);
      this.Lines.AddRange(this._extraSubroutines);
      this.EmitDynamicTrampolines();
      this.EmitStructAndRecordHelpers();
      this.EmitEnumHelpers();
      if (this._needsInit)
        this.EmitInitRoutine();

      // GOTO searches its label from the top of the script, in DOS as in DOSBox-X, so the tables and
      // helpers - the targets of most jumps - come right after the dispatcher, whose every path ends
      // in a jump, and before the program's code.
      var tablesStart = this.Lines.Count;
      this.EmitTablesAndHelpers();
      var tables = this.Lines.GetRange(tablesStart, this.Lines.Count - tablesStart);
      this.Lines.RemoveRange(tablesStart, tables.Count);
      this.Lines.InsertRange(afterDispatcher, tables);
      if (this._needsExceptions) {
        this.Mark(_trapLabel);
        this.Line("ECHO PLYTRAP=%PLYTR%");
      }

      this.Mark(_end);
      if (this._usesTempBatch)
        this.Line("IF EXIST _PLY.BAT DEL _PLY.BAT");
    }

    private void EmitSimpleKernel(IrFunction kernel) {
      var localMap = new Dictionary<IrLocal, SlotRef>(ReferenceEqualityComparer.Instance);
      foreach (var local in kernel.Locals) {
        if (local.Type.Representation != IrType.I32 && local.Type.IsFloat)
          throw new Refusal($"local {local.Name} of type {local.Type}");
        localMap[local] = this.AllocateLocalSlot(local.Type);
      }

      var ctx = new FnEmitContext(this, kernel, -1, false, false, null, localMap, 0);
      this._activeOut = this._emittedCode;
      ctx.EmitBlock(kernel.Body, new(null, null, 0));
      this._nextTempSlot = Math.Max(this._nextTempSlot, ctx.MaxTempUsed);
      this.DrainPendingSubroutines();

      if (!this._hasKernelReturn)
        throw new Refusal("kernel with no Int32 return");

      this._activeOut = this.Lines;
      if (this._needsMemory) {
        this.Set("HP0", "0");
        this.Set("HP1", "1");
      }

      // Pre-intern all module string constants before emitting the string pool init.
      foreach (var constant in this._module.Constants)
        if (constant.Type.IsString || (constant.Type.IsArray && constant.Type.Element!.IsString))
          foreach (var s in constant.Strings)
            this.InternString(s);

      if (this._needsStrings)
        this.EmitStringPoolInit();
      if (this._needsExceptions)
        this.Set("PLYEX", "0");

      this.Lines.AddRange(this._emittedCode);
      this.Lines.AddRange(this._extraSubroutines);
      this.Jump(_end);
      this.EmitTablesAndHelpers();
      if (this._needsExceptions) {
        this.Mark(_trapLabel);
        this.Line("ECHO PLYTRAP=%PLYTR%");
        this.Jump(_end);
      }

      this.Mark(_print);
      this.Line($"ECHO PLYRESULT={Read(_output)}");
      this.Mark(_end);
      if (this._usesTempBatch)
        this.Line("IF EXIST _PLY.BAT DEL _PLY.BAT");
    }

    private void EmitStringPoolInit() {
      for (var i = 0; i < this._internedStringList.Count; ++i) {
        var id = i + 1;
        var text = this._internedStringList[i];
        var hexId = id.ToString("X2", CultureInfo.InvariantCulture);
        var hexLen = text.Length.ToString("X2", CultureInfo.InvariantCulture);
        this.Set($"ST{hexId}", EscapeDosLiteral(text));
        this.Set($"SL{hexId}0", hexLen[0].ToString());
        this.Set($"SL{hexId}1", hexLen[1].ToString());
      }

      var nextHex = (this._internedStringList.Count + 1).ToString("X2", CultureInfo.InvariantCulture);
      this.Set("SH0", nextHex[0].ToString());
      this.Set("SH1", nextHex[1].ToString());
    }

    private void EmitInitRoutine() {
      this.Mark(_initLabel);
      var initRet = "RFIN";
      this.ReserveVar(initRet, 8);
      this.Set(initRet, Read(_retAddr));

      if (this._needsMemory) {
        this.Set("HP0", "0");
        this.Set("HP1", "1");
      }

      // Pre-intern all module string constants before emitting the string pool init.
      foreach (var constant in this._module.Constants)
        if (constant.Type.IsString || (constant.Type.IsArray && constant.Type.Element!.IsString))
          foreach (var s in constant.Strings)
            this.InternString(s);

      if (this._needsStrings)
        this.EmitStringPoolInit();

      if (this._needsExceptions)
        this.Set("PLYEX", "0");

      foreach (var fnName in this._recursiveFunctions) {
        var sp = "SP" + this._functionIds[fnName].ToString("X1", CultureInfo.InvariantCulture);
        this.ReserveVar(sp, 1);
        this.Set(sp, "0");
      }

      // Initialize module constants.
      foreach (var constant in this._module.Constants) {
        var slot = this._constSlots[constant];
        if (constant.Type.IsArray) {
          this.RequireMemory();
          var elemType = constant.Type.Element!;
          var elemWords = WordSize(elemType);
          var count = elemType.IsString ? constant.Strings.Count : constant.Values.Count;
          this.EmitLoadConst32(this.Reg(0), 1 + count * elemWords);
          this.CallL1("pmal");
          this.EmitCopySlot32(slot.Lo, this.Reg(0));
          // Write length at base + 0.
          this.EmitCopySlot32(this.Reg(1), slot.Lo);
          this.EmitLoadConst32(this.Reg(0), count);
          this.EmitMemWrite();
          for (var i = 0; i < count; ++i) {
            if (elemType.IsString) {
              var sid = this.InternString(constant.Strings[i]);
              this.EmitCopySlot32(this.Reg(0), slot.Lo);
              this.EmitLoadConst32(this.Reg(1), 1 + i);
              this.CallL1("padd");
              this.EmitCopySlot32(this.Reg(1), this.Reg(0));
              this.EmitLoadConst32(this.Reg(0), sid);
              this.EmitMemWrite();
            } else if (elemWords == 2) {
              var bits = unchecked((ulong)constant.Values[i]);
              this.EmitCopySlot32(this.Reg(0), slot.Lo);
              this.EmitLoadConst32(this.Reg(1), 1 + i * 2);
              this.CallL1("padd");
              this.EmitCopySlot32(this.Reg(1), this.Reg(0));
              this.EmitLoadConst32(this.Reg(0), unchecked((int)(bits >> 32)));
              this.EmitMemWrite();
              this.EmitCopySlot32(this.Reg(0), slot.Lo);
              this.EmitLoadConst32(this.Reg(1), 2 + i * 2);
              this.CallL1("padd");
              this.EmitCopySlot32(this.Reg(1), this.Reg(0));
              this.EmitLoadConst32(this.Reg(0), unchecked((int)bits));
              this.EmitMemWrite();
            } else {
              this.EmitCopySlot32(this.Reg(0), slot.Lo);
              this.EmitLoadConst32(this.Reg(1), 1 + i);
              this.CallL1("padd");
              this.EmitCopySlot32(this.Reg(1), this.Reg(0));
              this.EmitLoadConst32(this.Reg(0), unchecked((int)IrOperators.Wrap(elemType.Integral, constant.Values[i])));
              this.EmitMemWrite();
            }
          }
        } else if (constant.Type.IsString) {
          var sid = this.InternString(constant.Strings[0]);
          this.EmitLoadConst32(slot.Lo, sid);
        } else if (constant.Type.Integral.IsLong) {
          var bits = unchecked((ulong)constant.Values[0]);
          this.EmitLoadConst32(slot.Hi!, unchecked((int)(bits >> 32)));
          this.EmitLoadConst32(slot.Lo, unchecked((int)bits));
        } else {
          this.EmitLoadConst32(slot.Lo, unchecked((int)IrOperators.Wrap(constant.Type.Integral, constant.Values[0])));
        }
      }

      // Initialize module globals.
      if (this._module.Globals.Count > 0) {
        var dummy = new IrFunction("__init", false, IrType.Void, [], [], new([]));
        var initCtx = new FnEmitContext(this, dummy, -1, false, false, null, new(ReferenceEqualityComparer.Instance), this._nextTempSlot);
        foreach (var global in this._module.Globals) {
          var gSlot = this._globalSlots[global];
          if (global.Initializer is { } initExpr) {
            var val = initCtx.EmitExpr(initExpr, 0);
            this.EmitCopyValue(gSlot, val);
          } else {
            initCtx.EmitDefaultValue(global.Type, gSlot);
          }
        }

        this._nextTempSlot = Math.Max(this._nextTempSlot, initCtx.MaxTempUsed);
      }

      if (this._module.Initializer is { } initializer) {
        var resume = this.Label();
        this.Set(_retAddr, resume);
        this.Jump(FnLabel(this._functionIds[initializer]));
        this.Mark(resume);
      }

      this.Jump(Read(initRet));
    }

    private void EmitCliDispatcher() {
      var copied = this._module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
      var publicFns = this._module.Functions.Where(f => f.IsPublic && !copied.Contains(f.Name)).ToList();
      var defaultFn = publicFns.Count == 1 && publicFns[0].Parameters.Count == 0 ? publicFns[0] : null;
      if (defaultFn is not null)
        this.Line($"IF \"%1\"==\"\" GOTO {CliLabel(this._functionIds[defaultFn.Name])}");

      foreach (var fn in publicFns)
        this.Line($"IF \"%1\"==\"{fn.Name}\" GOTO {CliLabel(this._functionIds[fn.Name])}");

      this.Line("ECHO PLYERR=UnknownEntryPoint");
      this.Jump(_end);

      foreach (var fn in publicFns) {
        var fnId = this._functionIds[fn.Name];
        this.Mark(CliLabel(fnId));
        if (fn == defaultFn) {
          var noShift = this.Label();
          this.Line($"IF \"%1\"==\"\" GOTO {noShift}");
          this.Line("SHIFT");
          this.Mark(noShift);
        } else {
          this.Line("SHIFT");
        }

        var argWord = 0;
        for (var i = 0; i < fn.Parameters.Count; ++i) {
          var p = fn.Parameters[i];
          var argWords = WordSize(p.Type);
          var dst = argWords == 2
            ? new SlotRef(this.ArgReg(argWord + 1), this.ArgReg(argWord))
            : new SlotRef(this.ArgReg(argWord));
          argWord += argWords;
          this.EmitCliParseArg(p.Type, dst);
        }

        var retLbl = this.Label();
        this.Set(_retAddr, retLbl);
        this.Jump(FnLabel(fnId));
        this.Mark(retLbl);
        if (this._needsExceptions)
          this.Line($"IF \"%PLYEX%\"==\"1\" GOTO {_trapLabel}");

        var retType = fn.IsAsync ? fn.ReturnType.Element! : fn.ReturnType;
        this.EmitCliPrintReturn(retType);
        this.Jump(_end);
      }
    }

    private void EmitCliParseArg(IrType type, SlotRef dst) {
      if (type.Representation == IrType.Bool) {
        var setOne = this.Label();
        var done = this.Label();
        this.Line($"IF \"%1\"==\"1\" GOTO {setOne}");
        this.Line($"IF \"%1\"==\"true\" GOTO {setOne}");
        this.Line($"IF \"%1\"==\"True\" GOTO {setOne}");
        this.EmitLoadConst32(dst.Lo, 0);
        this.Jump(done);
        this.Mark(setOne);
        this.EmitLoadConst32(dst.Lo, 1);
        this.Mark(done);
        this.Line("SHIFT");
        return;
      }

      if (type.IsOptional) {
        this.RequireMemory();
        var isNone = this.Label();
        var done = this.Label();
        this.Line($"IF \"%1\"==\"\" GOTO {isNone}");
        this.Line($"IF \"%1\"==\"N\" GOTO {isNone}");
        this.Line($"IF \"%1\"==\"null\" GOTO {isNone}");
        var uWords = WordSize(type.Underlying!);
        var tmp = this.TempSlot(this._nextTempSlot);
        var tmpSlot = uWords == 2 ? new SlotRef(this.TempSlot(this._nextTempSlot + 1), tmp) : new SlotRef(tmp);
        this.EmitCliParseArg(type.Underlying!, tmpSlot);
        this.EmitLoadConst32(this.Reg(0), uWords);
        this.CallL1("pmal");
        this.EmitCopySlot32(dst.Lo, this.Reg(0));
        this.EmitCopySlot32(this.Reg(1), dst.Lo);
        this.EmitCopySlot32(this.Reg(0), uWords == 2 ? tmpSlot.Hi! : tmpSlot.Lo);
        this.EmitMemWrite();
        if (uWords == 2) {
          this.EmitCopySlot32(this.Reg(0), dst.Lo);
          this.EmitLoadConst32(this.Reg(1), 1);
          this.CallL1("padd");
          this.EmitCopySlot32(this.Reg(1), this.Reg(0));
          this.EmitCopySlot32(this.Reg(0), tmpSlot.Lo);
          this.EmitMemWrite();
        }

        this.Jump(done);
        this.Mark(isNone);
        this.EmitLoadConst32(dst.Lo, 0);
        var skipShift = this.Label();
        this.Line($"IF \"%1\"==\"\" GOTO {skipShift}");
        this.Line("SHIFT");
        this.Mark(skipShift);
        this.Mark(done);
        return;
      }

      if (type.IsArray) {
        this.RequireMemory();
        var elemType = type.Element!;
        var elemWords = WordSize(elemType);
        var nullArr = this.Label();
        var doneArr = this.Label();
        this.Line($"IF \"%1\"==\"N\" GOTO {nullArr}");
        this.Line($"IF \"%1\"==\"null\" GOTO {nullArr}");
        // Read array length (variable-length hex nibbles terminated by '.')
        this.CallParamParser();
        var lenSlot = this.TempSlot(this._nextTempSlot);
        var idxSlot = this.TempSlot(this._nextTempSlot + 1);
        var ptrSlot = this.TempSlot(this._nextTempSlot + 2);
        var elHi = this.TempSlot(this._nextTempSlot + 3);
        var elLo = elemWords == 2 ? this.TempSlot(this._nextTempSlot + 4) : null;
        this.EmitCopySlot32(lenSlot, this.Reg(0));
        // Total words = 1 + len * elemWords
        if (elemWords == 2) {
          this.EmitCopySlot32(this.Reg(1), lenSlot);
          this.CallL1("padd");
        }

        this.EmitLoadConst32(this.Reg(1), 1);
        this.CallL1("padd");
        this.CallL1("pmal");
        this.EmitCopySlot32(dst.Lo, this.Reg(0));
        this.EmitCopySlot32(this.Reg(1), dst.Lo);
        this.EmitCopySlot32(this.Reg(0), lenSlot);
        this.EmitMemWrite();
        // Loop idx = 0..len-1, ptr = dst + 1
        this.EmitLoadConst32(idxSlot, 0);
        this.EmitCopySlot32(this.Reg(0), dst.Lo);
        this.EmitLoadConst32(this.Reg(1), 1);
        this.CallL1("padd");
        this.EmitCopySlot32(ptrSlot, this.Reg(0));
        var lp = this.Label();
        this.Mark(lp);
        this.EmitCopySlot32(this.Reg(0), idxSlot);
        this.EmitCopySlot32(this.Reg(1), lenSlot);
        this.CallL1("pcmpu");
        this.Line($"IF NOT %PLYF%==L GOTO {doneArr}");
        var elSlot = elemWords == 2 ? new SlotRef(elLo!, elHi) : new SlotRef(elHi);
        this.EmitCliParseArg(elemType, elSlot);
        this.EmitCopySlot32(this.Reg(1), ptrSlot);
        this.EmitCopySlot32(this.Reg(0), elemWords == 2 ? elSlot.Hi! : elSlot.Lo);
        this.EmitMemWrite();
        this.EmitCopySlot32(this.Reg(0), ptrSlot);
        this.EmitLoadConst32(this.Reg(1), 1);
        this.CallL1("padd");
        this.EmitCopySlot32(ptrSlot, this.Reg(0));
        if (elemWords == 2) {
          this.EmitCopySlot32(this.Reg(1), ptrSlot);
          this.EmitCopySlot32(this.Reg(0), elSlot.Lo);
          this.EmitMemWrite();
          this.EmitCopySlot32(this.Reg(0), ptrSlot);
          this.EmitLoadConst32(this.Reg(1), 1);
          this.CallL1("padd");
          this.EmitCopySlot32(ptrSlot, this.Reg(0));
        }

        this.EmitCopySlot32(this.Reg(0), idxSlot);
        this.EmitLoadConst32(this.Reg(1), 1);
        this.CallL1("padd");
        this.EmitCopySlot32(idxSlot, this.Reg(0));
        this.Jump(lp);
        this.Mark(nullArr);
        this.EmitLoadConst32(dst.Lo, 0);
        this.Line("SHIFT");
        this.Mark(doneArr);
        return;
      }

      if (type.IsStruct) {
        this.RequireMemory();
        var st = type.StructType!;
        this.EmitLoadConst32(this.Reg(0), this._structSizes[st]);
        this.CallL1("pmal");
        this.EmitCopySlot32(dst.Lo, this.Reg(0));
        foreach (var field in st.Fields) {
          var fw = WordSize(field.Type);
          var fSlot = fw == 2
            ? new SlotRef(this.TempSlot(this._nextTempSlot + 1), this.TempSlot(this._nextTempSlot))
            : new SlotRef(this.TempSlot(this._nextTempSlot));
          this.EmitCliParseArg(field.Type, fSlot);
          this.EmitCopySlot32(this.Reg(0), dst.Lo);
          this.EmitLoadConst32(this.Reg(1), this._fieldOffsets[field]);
          this.CallL1("padd");
          this.EmitCopySlot32(this.Reg(1), this.Reg(0));
          this.EmitCopySlot32(this.Reg(0), fw == 2 ? fSlot.Hi! : fSlot.Lo);
          this.EmitMemWrite();
          if (fw == 2) {
            this.EmitCopySlot32(this.Reg(0), dst.Lo);
            this.EmitLoadConst32(this.Reg(1), this._fieldOffsets[field] + 1);
            this.CallL1("padd");
            this.EmitCopySlot32(this.Reg(1), this.Reg(0));
            this.EmitCopySlot32(this.Reg(0), fSlot.Lo);
            this.EmitMemWrite();
          }
        }

        return;
      }

      if (type.IsString) {
        this.RequireStrings();
        var nullStr = this.Label();
        var doneStr = this.Label();
        this.Line($"IF \"%1\"==\"N\" GOTO {nullStr}");
        this.Line($"IF \"%1\"==\"null\" GOTO {nullStr}");
        this.Set("PLYS", "%1");
        this.Line("SHIFT");
        this.CallParamParser();
        this.EmitCopySlot32(this.Reg(1), this.Reg(0));
        this.CallL1("pstrw");
        this.EmitCopySlot32(dst.Lo, this.Reg(0));
        this.Jump(doneStr);
        this.Mark(nullStr);
        this.EmitLoadConst32(dst.Lo, 0);
        this.Line("SHIFT");
        this.Mark(doneStr);
        return;
      }

      if (type.Integral.IsLong) {
        this.CallParamParser64();
        this.EmitCopySlot32(dst.Hi!, this.Reg(0));
        this.EmitCopySlot32(dst.Lo, this.Reg(1));
        return;
      }

      this.CallParamParser();
      this.EmitCopySlot32(dst.Lo, this.Reg(0));
    }

    private void EmitCliPrintReturn(IrType retType) {
      if (retType == IrType.Void)
        return;
      if (retType.IsString) {
        this.RequireStrings();
        var isNull = this.Label();
        var done = this.Label();
        this.EmitJumpIfZero32(this.Reg(0), isNull);
        this.EmitStrReadToPlys(this.Reg(0));
        this.Line("ECHO PLYRESULT=%PLYS%");
        this.Jump(done);
        this.Mark(isNull);
        this.Line("ECHO PLYRESULT=");
        this.Mark(done);
        return;
      }

      if (retType.Integral.IsLong) {
        this.ReserveVar(_outputHi, _digitCount);
        this.ReserveVar(_outputLo, _digitCount);
        this.Set(_outputHi, PackSlot(this.Reg(0)));
        this.Set(_outputLo, PackSlot(this.Reg(1)));
        this.Line($"ECHO PLYRESULT={Read(_outputHi)}{Read(_outputLo)}");
        return;
      }

      this.ReserveVar(_output, _digitCount);
      this.Set(_output, PackSlot(this.Reg(0)));
      this.Line($"ECHO PLYRESULT={Read(_output)}");
    }

    /// <summary>
    /// Jumps to <paramref name="target"/> unless two words hold the same digits, a missing word all zeros:
    /// one IF where it fits a command line, else one for each half of the digits.
    /// </summary>
    private void EmitJumpUnlessSame(string left, string? right, string target) {
      var whole = $"IF NOT {PackSlot(left)}=={(right is null ? "00000000" : PackSlot(right))} GOTO {target}";
      if (whole.Length <= _lineLimit) {
        this.Line(whole);
        return;
      }

      for (var half = 0; half < _digitCount; half += _digitCount / 2) {
        var digits = Enumerable.Range(half, _digitCount / 2).ToList();
        var other = right is null ? new string('0', digits.Count) : string.Concat(digits.Select(i => Read(Digit(right, i))));
        this.Line($"IF NOT {string.Concat(digits.Select(i => Read(Digit(left, i))))}=={other} GOTO {target}");
      }
    }

    private static string PackSlot(string slot) {
      var sb = new StringBuilder(_digitCount * 7);
      for (var i = 0; i < _digitCount; ++i)
        sb.Append(Read(Digit(slot, i)));
      return sb.ToString();
    }

    private void EmitLoadConst32(string dst, int value) {
      var bits = unchecked((uint)value).ToString("X8", CultureInfo.InvariantCulture);
      var groups = new Dictionary<char, List<int>>(8);
      for (var i = 0; i < _digitCount; ++i) {
        if (!groups.TryGetValue(bits[i], out var positions)) {
          positions = [];
          groups[bits[i]] = positions;
        }
        positions.Add(i);
      }

      foreach (var (ch, positions) in groups) {
        if (positions.Count == 1)
          this.Set(Digit(dst, positions[0]), ch.ToString());
        else
          this.Line($"FOR %%D IN ({string.Join(' ', positions)}) DO SET {dst}%%D={ch}");
      }
    }

    private void EmitCopySlot32(string dst, string src) {
      if (dst == src)
        return;
      for (var i = 0; i < _digitCount; ++i)
        this.Set(Digit(dst, i), Read(Digit(src, i)));
    }

    private void EmitCopyValue(SlotRef dst, SlotRef src) {
      if (dst.Is64) {
        this.EmitCopySlot32(dst.Hi!, src.Hi!);
        this.EmitCopySlot32(dst.Lo, src.Lo);
      } else {
        this.EmitCopySlot32(dst.Lo, src.Lo);
      }
    }

    private void EmitJumpIfZero32(string slot, string target)
      => this.Line($"IF {PackSlot(slot)}==00000000 GOTO {target}");

    private void EmitJumpIfNonZero32(string slot, string target)
      => this.Line($"IF NOT {PackSlot(slot)}==00000000 GOTO {target}");

    private void EmitSetIfHighBit(string nibbleRead, string targetVar, string value)
      => this.Line($"FOR %%H IN (8 9 A B C D E F) DO IF {nibbleRead}==%%H SET {targetVar}={value}");

    private void EmitJumpIfHighBit(string nibbleRead, string targetLabel) {
      this.ReserveVar("PLYK", 1);
      this.Set("PLYK", "0");
      this.EmitSetIfHighBit(nibbleRead, "PLYK", "1");
      this.Line($"IF %PLYK%==1 GOTO {targetLabel}");
    }

    private void EmitSetIfOdd(string nibbleRead, string targetVar, string value)
      => this.Line($"FOR %%H IN (1 3 5 7 9 B D F) DO IF {nibbleRead}==%%H SET {targetVar}={value}");

    private void EmitAddNibble(string leftExpr, string rightExpr, string resumeLabel) {
      this.Set("ZA", leftExpr);
      this.Set("ZB", rightExpr);
      this.Set(_continuation, resumeLabel);
      this.Jump("A");
      this.Mark(resumeLabel);
    }

    private void EmitBitwiseNibble(string opExpr, string leftExpr, string rightExpr, string resumeLabel) {
      this.Set("ZO", opExpr);
      this.Set("ZA", leftExpr);
      this.Set("ZB", rightExpr);
      this.Set(_continuation, resumeLabel);
      this.Jump("PBIT");
      this.Mark(resumeLabel);
    }

    private void EmitCompareNibble(string leftExpr, string rightExpr, string resumeLabel) {
      this.Set("ZA", leftExpr);
      this.Set("ZB", rightExpr);
      this.Set(_continuation, resumeLabel);
      this.Jump("DC");
      this.Mark(resumeLabel);
    }

    private void EmitMemRead() {
      this.RequireMemory();
      var resume = this.Label();
      this.Set("ZA", Read(Digit("R0", 6)));
      this.Set("ZB", Read(Digit("R0", 7)));
      this.Set(_continuation, resume);
      this.Jump("MR");
      this.Mark(resume);
    }

    private void EmitMemWrite() {
      this.RequireMemory();
      var resume = this.Label();
      this.Set("ZA", Read(Digit("R1", 6)));
      this.Set("ZB", Read(Digit("R1", 7)));
      this.Set(_continuation, resume);
      this.Jump("MW");
      this.Mark(resume);
    }

    private void EmitStrReadToPlys(string handleSlot) {
      this.RequireStrings();
      var resume = this.Label();
      this.Set("ZA", Read(Digit(handleSlot, 6)));
      this.Set("ZB", Read(Digit(handleSlot, 7)));
      this.Set(_continuation, resume);
      this.Jump("GR");
      this.Mark(resume);
    }

    private void EmitStrReadToPlyq(string handleSlot) {
      this.RequireStrings();
      var resume = this.Label();
      this.Set("ZA", Read(Digit(handleSlot, 6)));
      this.Set("ZB", Read(Digit(handleSlot, 7)));
      this.Set(_continuation, resume);
      this.Jump("GQ");
      this.Mark(resume);
    }

    private void CallL1(string helperName) {
      this.RequireHelper(helperName);
      var resume = this.Label();
      this.Set(_continuation1, resume);
      this.Jump(helperName.ToUpperInvariant());
      this.Mark(resume);
    }

    private void CallL2(string helperName) {
      this.RequireHelper(helperName);
      var resume = this.Label();
      this.Set(_continuation2, resume);
      this.Jump(helperName.ToUpperInvariant());
      this.Mark(resume);
    }

    private void CallParamParser() {
      this.RequireL0();
      this.Reg(0);
      this._needsParamParser = true;
      var resume = this.Label();
      this.Set(_continuation, resume);
      this.Jump("PPAR");
      this.Mark(resume);
    }

    private void CallParamParser64() {
      this.RequireL0();
      this.Reg(0);
      this.Reg(1);
      this._needsParamParser64 = true;
      var resume = this.Label();
      this.Set(_continuation, resume);
      this.Jump("PPAR6");
      this.Mark(resume);
    }

  }

}
