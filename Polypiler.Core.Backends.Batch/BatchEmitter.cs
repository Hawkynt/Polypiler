using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Batch;

/// <summary>Emits standalone Windows <c>cmd.exe</c> Batch scripts from verified IR modules.</summary>
public static partial class BatchEmitter {

  /// <summary>The Windows cmd.exe profile with command extensions enabled.</summary>
  public const string Profile = "cmd";

  /// <summary>The maximum number of constant array elements emitted for the cmd profile.</summary>
  public const int CmdArrayStorageBudget = 512;

  private const int _cmdLineLimit = 1024;
  private const string _nullToken = "__PLY_NULL__";
  private const string _noneToken = "__PLY_NONE__";

  /// <summary>A construct outside the cmd Batch target profile.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY2850", DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct, "'{0}' cannot be emitted for the cmd Batch profile", "batch.backend.profile");

  /// <summary>
  /// Replaces integer, bit, floating-point, and sequence intrinsics that the cmd Batch backend does not emit natively
  /// with calls to Polypiler's verified IR libraries.
  /// </summary>
  /// <param name="module">The IR module to legalize.</param>
  /// <param name="implementations">Supplies the precomputed library module on demand.</param>
  /// <returns>The legalized IR module.</returns>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations) {
    // Selection runs first (ADR 0400): until #2195 the chosen part of every alternative.
    module = AlternativeSelection.Select(module);
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(implementations);
    LibraryRewrite integers = static (expression, calls) =>
      expression is IrIntrinsic intrinsic && NeedsIntegerLibrary(intrinsic)
        ? IntegerLibrary.Call(intrinsic, calls)
        : null;
    var floats = FloatLegalization.Rewrite(WritesFloat);
    return LibraryLegalization.Lower(SequenceFusion.Run(IrBlockValues.Lower(module, IrBlockValueForms.None)), implementations,
      (expression, calls) => integers(expression, calls) ?? floats(expression, calls) ?? SequenceLegalization.Rewrite(expression, calls));
  }

  private static bool WritesFloat(IrIntrinsic intrinsic) => intrinsic.Op is
    IrIntrinsicOp.Abs or IrIntrinsicOp.CopySign or IrIntrinsicOp.Sqrt
    or IrIntrinsicOp.Min or IrIntrinsicOp.Max or IrIntrinsicOp.Sign or IrIntrinsicOp.Clamp
    or IrIntrinsicOp.Truncate or IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling
    or IrIntrinsicOp.RoundEven or IrIntrinsicOp.RoundAway or IrIntrinsicOp.RoundHalfUp
    or IrIntrinsicOp.RoundDigits or IrIntrinsicOp.FloatBits or IrIntrinsicOp.BitsFloat
    or IrIntrinsicOp.IsNaN or IrIntrinsicOp.IsInfinity or IrIntrinsicOp.IsFinite
    or IrIntrinsicOp.IsNegative or IrIntrinsicOp.IsNormal or IrIntrinsicOp.IsSubnormal
    or IrIntrinsicOp.IsInteger or IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32;

  private static bool NeedsIntegerLibrary(IrIntrinsic intrinsic) {
    if (intrinsic.Arguments.Count == 0)
      return false;
    var operand = IntegerLibrary.Operand(intrinsic);
    if (!operand.IsInteger)
      return false;

    var bits = operand.Bits;
    return intrinsic.Op switch {
      IrIntrinsicOp.Abs or IrIntrinsicOp.AbsWrap or IrIntrinsicOp.Min or IrIntrinsicOp.Max
        or IrIntrinsicOp.Sign or IrIntrinsicOp.Clamp => false,
      IrIntrinsicOp.HighWord or IrIntrinsicOp.JoinWords => false,
      IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight => bits is not (32 or 64),
      IrIntrinsicOp.PopCount or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount
        or IrIntrinsicOp.ParallelBitExtract or IrIntrinsicOp.ParallelBitDeposit => bits != 32,
      _ => true
    };
  }

  /// <summary>Checks that a verified module can be emitted as Windows cmd.exe Batch.</summary>
  /// <param name="module">The IR module to check.</param>
  /// <returns>The verification and backend diagnostics; empty when emission will succeed.</returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module)
    => AlternativeSelection.Refusals(module, "Batch") is { Count: > 0 } alternatives ? alternatives : Build(module).Diagnostics;

  /// <summary>Emits a single standalone batch file for a module accepted by <see cref="Check"/>.</summary>
  /// <param name="module">The IR module to emit.</param>
  /// <returns>The generated <c>kernel.bat</c> file.</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module) {
    var (lines, diagnostics) = Build(module);
    if (diagnostics.Count > 0)
      throw new ArgumentException(diagnostics[0].Message, nameof(module));

    return [new("kernel.bat", string.Join("\r\n", lines) + "\r\n")];
  }

  private static (IReadOnlyList<string> Lines, IReadOnlyList<Diagnostic> Diagnostics) Build(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var verification = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "Batch").Select(refusal => Unsupported.At(refusal))).Concat(IrCursors.Refusals(module, "Batch").Select(refusal => Unsupported.At(refusal))).ToList();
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
      var emitter = new UnifiedEmitter(lowered);
      return (emitter.EmitAll(), []);
    } catch (Refusal error) {
      return ([], [Diagnostic.Create(Unsupported, null, error.Message)]);
    }
  }

  /// <summary>Returns the single public parameterless Int32 kernel function when the module has that shape, otherwise <see langword="null"/>.</summary>
  internal static IrFunction? Kernel(IrModule module)
    => module.Functions is [{ IsPublic: true, ReturnType: var type, Parameters.Count: 0 } function]
       && type.Representation == IrType.I32 && module.Constants.Count == 0 && module.Globals.Count == 0
       && module.Types.Count == 0 && module.Initializer is null ? function : null;

  private sealed class Refusal(string detail) : Exception(detail);

  private sealed partial class UnifiedEmitter {

    private readonly IrModule _module;
    private readonly Dictionary<string, IrFunction> _functionsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _functionLabels = new(StringComparer.Ordinal);
    private readonly Dictionary<IrClassType, int> _classIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrInterfaceType, int> _interfaceIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrStructType, int> _structIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrField, string> _fieldKeys = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrGlobal, string> _globalVars = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrModuleConst, string> _constVars = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrMethod, int> _virtualSlotIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrMethod, int> _interfaceMethodIds = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _pureSetlocalFunctions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedHelpers = new(StringComparer.Ordinal);
    private readonly HashSet<IrStructType> _neededStructCopies = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrStructType> _neededStructEqs = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrClassType> _neededRecordEqs = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrMethod> _neededVirtualDispatch = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrMethod> _neededInterfaceDispatch = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrEnumType> _neededEnumToString = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrEnumType> _neededEnumIsDefined = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IrEnumType> _neededEnumParse = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _extraSubroutines = [];
    private Dictionary<string, string>? _opaqueStringIds;
    private int _nextLabel;
    private int _nextLambdaId;
    private int _nextForEachId;
    private int _collectionSlots;
    private bool _needsWorker;
    private bool _needsStringEscapes;
    private bool _needsInit;
    private bool _usesBigInt;

    public UnifiedEmitter(IrModule module) {
      this._module = module;
      this.ValidateModule();
      this.BuildTables();
    }

    private void ValidateModule() {
      if (this._module.ForeignFunctions.Count > 0)
        throw new Refusal("foreign native interop functions");

      foreach (var type in this._module.Types) {
        if (type is IrStructType st)
          foreach (var field in st.Fields)
            this.RequireSupportedType(field.Type);
        else if (type is IrClassType cl)
          foreach (var field in cl.Fields)
            this.RequireSupportedType(field.Type);
      }

      foreach (var constant in this._module.Constants)
        this.RequireSupportedType(constant.Type);

      foreach (var global in this._module.Globals)
        this.RequireSupportedType(global.Type);

      foreach (var function in this._module.Functions) {
        this.RequireSupportedType(function.ReturnType);
        foreach (var p in function.Parameters)
          this.RequireSupportedType(p.Type);
        foreach (var l in function.Locals)
          this.RequireSupportedType(l.Type);
      }
    }

    private void RequireSupportedType(IrType type) {
      if (type.IsBigInt)
        this._usesBigInt = true;
      if (type.Element is { } elem)
        this.RequireSupportedType(elem);
      if (type.Key is { } key)
        this.RequireSupportedType(key);
      if (type.Underlying is { } under)
        this.RequireSupportedType(under);
      if (type.Signature is { } sig) {
        this.RequireSupportedType(sig.Result);
        foreach (var param in sig.Parameters)
          this.RequireSupportedType(param);
      }
    }

    private string DefaultValueToken(IrType type) {
      if (type.IsOptional)
        return _noneToken;
      if (type.IsNullable)
        return _nullToken;
      if (type.IsBigInt) {
        this._usesBigInt = true;
        return "b0";
      }

      if (type.Integral.IsLong || type == IrType.F64)
        return "0:0";

      return "0";
    }

    private void BuildTables() {
      var nextTypeId = 1;
      foreach (var ex in IrExceptionClass.All) {
        this._classIds[ex] = nextTypeId++;
        foreach (var field in ex.Fields)
          this._fieldKeys[field] = "f_" + field.Name;
      }

      foreach (var decl in this._module.Types) {
        switch (decl) {
          case IrClassType cl:
            this._classIds[cl] = nextTypeId++;
            var fi = 0;
            foreach (var field in cl.Fields)
              this._fieldKeys[field] = $"f{this._classIds[cl]}_{fi++}";
            break;
          case IrInterfaceType iface:
            this._interfaceIds[iface] = nextTypeId++;
            foreach (var method in iface.Methods)
              this._interfaceMethodIds[method] = this._interfaceMethodIds.Count + 1;
            break;
          case IrStructType st:
            this._structIds[st] = this._structIds.Count + 1;
            var sfi = 0;
            foreach (var field in st.Fields)
              this._fieldKeys[field] = $"sf{sfi++}";
            break;
        }
      }

      foreach (var decl in this._module.Types.OfType<IrClassType>())
        foreach (var method in decl.Methods)
          if (method.IsVirtual && ReferenceEquals(method.Root, method))
            this._virtualSlotIds.TryAdd(method, this._virtualSlotIds.Count + 1);

      var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      var fnIndex = 0;
      foreach (var function in this._module.Functions) {
        this._functionsByName[function.Name] = function;
        var baseName = Sanitize(function.Name);
        var prefix = IrSequences.IsIterator(function) ? "seq_" : "fn_";
        var candidate = prefix + baseName;
        if (!usedLabels.Add(candidate)) {
          candidate = $"{prefix}{baseName}_{fnIndex}";
          usedLabels.Add(candidate);
        }

        this._functionLabels[function.Name] = candidate;
        ++fnIndex;
      }

      for (var i = 0; i < this._module.Globals.Count; ++i)
        this._globalVars[this._module.Globals[i]] = "_G_" + i.ToString(CultureInfo.InvariantCulture);

      for (var i = 0; i < this._module.Constants.Count; ++i)
        this._constVars[this._module.Constants[i]] = "_K_" + i.ToString(CultureInfo.InvariantCulture);

      this._opaqueStringIds = this.BuildOpaqueStringTable();
      this.AnalyzePureSetlocalFunctions();
    }

    private Dictionary<string, string>? BuildOpaqueStringTable() {
      if (this._module.Constants.Any(c => ContainsStringType(c.Type)))
        return null;

      foreach (var fn in this._module.Functions) {
        if (fn.IsPublic && (ContainsStringType(fn.ReturnType) || fn.Parameters.Any(p => ContainsStringType(p.Type))))
          return null;
      }

      var strings = new Dictionary<string, string>(StringComparer.Ordinal);
      foreach (var global in this._module.Globals)
        if (global.Initializer is { } init && !ScanOpaqueExpr(init, strings))
          return null;

      foreach (var fn in this._module.Functions)
        foreach (var stmt in IrSequences.Statements(fn.Body)) {
          if (stmt is IrWriteLine)
            return null;
          foreach (var expr in IrTree.Expressions(stmt))
            if (!ScanOpaqueExpr(expr, strings))
              return null;
        }

      return strings.Count > 0 ? strings : null;
    }

    private static bool ContainsStringType(IrType type) {
      if (type.IsString)
        return true;
      if (type.Element is { } elem && ContainsStringType(elem))
        return true;
      if (type.Key is { } key && ContainsStringType(key))
        return true;
      if (type.Underlying is { } under && ContainsStringType(under))
        return true;
      if (type.StructType is { } st)
        return st.Fields.Any(f => ContainsStringType(f.Type));
      return false;
    }

    private static bool ScanOpaqueExpr(IrExpr root, Dictionary<string, string> strings) {
      foreach (var node in IrTree.Nodes(root)) {
        switch (node) {
          case IrStrConst s:
            strings.TryAdd(s.Value, "k" + strings.Count.ToString(CultureInfo.InvariantCulture));
            break;
          case IrNew:
            return false;
          case IrIntrinsic { Op: var op } when op != IrIntrinsicOp.StrEquals
            && (StringOperations.IsString(op) || NumberTextOperations.IsNumberText(op)
              || op is IrIntrinsicOp.EnumToString or IrIntrinsicOp.EnumParse or IrIntrinsicOp.EnumNames):
            return false;
        }
      }

      return true;
    }

    private void ReserveCollectionSlots(int slots) {
      this._collectionSlots += slots;
      if (this._collectionSlots > CmdArrayStorageBudget)
        throw new Refusal($"storage exceeding {CmdArrayStorageBudget}-slot collection budget");
    }

    private void AnalyzePureSetlocalFunctions() {
      // Skip setlocal frames when the module holds large constant tables: setlocal copies the full environment block.
      if (this._module.Constants.Sum(c => c.Values.Count + c.Strings.Count) > 64)
        return;

      var callGraph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
      var stateful = new HashSet<string>(StringComparer.Ordinal);

      foreach (var fn in this._module.Functions) {
        var callees = new HashSet<string>(StringComparer.Ordinal);
        callGraph[fn.Name] = callees;
        if (IrSequences.IsIterator(fn) || fn.IsAsync || fn.ReturnType.IsString || fn.ReturnType.IsStruct || fn.ReturnType.IsArray || fn.ReturnType.IsObject || fn.ReturnType.IsCollection || fn.ReturnType.IsBigInt
          || fn.Parameters.Any(p => p.Type.IsBigInt) || fn.Locals.Any(l => l.Type.IsBigInt)) {
          stateful.Add(fn.Name);
          continue;
        }

        if (IsDirectlyStateful(fn.Body, callees))
          stateful.Add(fn.Name);
      }

      // Compute recursive functions (cycles in call graph).
      foreach (var fn in this._module.Functions) {
        if (Reaches(fn.Name, fn.Name, callGraph))
          stateful.Add(fn.Name);
      }

      // Propagate statefulness backwards along call edges.
      var changed = true;
      while (changed) {
        changed = false;
        foreach (var (caller, callees) in callGraph) {
          if (stateful.Contains(caller))
            continue;
          if (callees.Any(stateful.Contains)) {
            stateful.Add(caller);
            changed = true;
          }
        }
      }

      foreach (var fn in this._module.Functions)
        if (!stateful.Contains(fn.Name))
          this._pureSetlocalFunctions.Add(fn.Name);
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

    private static bool IsDirectlyStateful(IrBlock body, HashSet<string> callees) {
      foreach (var stmt in IrSequences.Statements(body)) {
        switch (stmt) {
          case IrGlobalAssign or IrStore or IrFieldStore or IrThrow or IrRethrow or IrTry or IrUsing
            or IrForEachCollection or IrForEachSequence or IrYield or IrYieldBreak or IrYieldFrom:
            return true;
        }

        foreach (var expr in IrTree.Expressions(stmt))
          foreach (var node in IrTree.Nodes(expr)) {
            switch (node) {
              case IrCall call:
                callees.Add(call.Function);
                if (IrExceptionClass.ConstructorOf(call.Function) is not null)
                  return true;
                break;
              case IrNew or IrMethodCall or IrStructNew or IrStructDefault or IrNewArray or IrArrayLoad or IrArrayLength
                or IrLambda or IrFunctionRef or IrBoundMethod or IrInvoke or IrCollection or IrArraySequence
                or IrAsync or IrAwait or IrThrowExpression or IrStrConst or IrBigConst or IrCast or IrUnwrap
                or IrForeignCall or IrLastError:
                return true;
              case IrExpr typed when typed.Type.IsBigInt:
                return true;
              case IrFieldLoad load when load.Target.Type.IsObject:
                return true;
              case IrUnary { Op: IrUnaryOp.NegateChecked }:
                return true;
              case IrBinary bin when IrOperators.Traps(bin.Op) || bin.Op is IrBinaryOp.Divide or IrBinaryOp.Remainder:
                return true;
              case IrConvert { Contract: IrConversion.Trap }:
                return true;
              case IrStep { Trap: true } or IrStep { Target: not IrLocalRef }:
                return true;
              case IrIntrinsic intrinsic when (intrinsic.Arguments.Count > 0 && intrinsic.Arguments[0].Type.IsFloat
                && intrinsic.Op is IrIntrinsicOp.Sign or IrIntrinsicOp.Clamp or IrIntrinsicOp.RoundDigits)
                || intrinsic.Op is not (IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight
                or IrIntrinsicOp.ParallelBitExtract or IrIntrinsicOp.ParallelBitDeposit
                or IrIntrinsicOp.PopCount or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount
                or IrIntrinsicOp.LeadingOneCount or IrIntrinsicOp.TrailingOneCount or IrIntrinsicOp.Log2
                or IrIntrinsicOp.Parity or IrIntrinsicOp.ByteSwap or IrIntrinsicOp.BitReverse or IrIntrinsicOp.ReverseBitsInBytes
                or IrIntrinsicOp.IsPow2 or IrIntrinsicOp.RoundUpPow2 or IrIntrinsicOp.AbsWrap
                or IrIntrinsicOp.CopySign or IrIntrinsicOp.Sqrt or IrIntrinsicOp.FloatBits or IrIntrinsicOp.BitsFloat
                or IrIntrinsicOp.IsNaN or IrIntrinsicOp.IsInfinity or IrIntrinsicOp.IsFinite or IrIntrinsicOp.IsNegative
                or IrIntrinsicOp.IsNormal or IrIntrinsicOp.IsSubnormal or IrIntrinsicOp.IsInteger
                or IrIntrinsicOp.Truncate or IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling
                or IrIntrinsicOp.RoundEven or IrIntrinsicOp.RoundAway or IrIntrinsicOp.RoundHalfUp
                or IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32
                or IrIntrinsicOp.Min or IrIntrinsicOp.Max or IrIntrinsicOp.Sign or IrIntrinsicOp.AddSaturate
                or IrIntrinsicOp.SubSaturate or IrIntrinsicOp.MulSaturate or IrIntrinsicOp.AddOverflows
                or IrIntrinsicOp.SubOverflows or IrIntrinsicOp.MulOverflows or IrIntrinsicOp.IsolateLowestSet
                or IrIntrinsicOp.ClearLowestSet or IrIntrinsicOp.MaskToLowestSet or IrIntrinsicOp.HighWord
                or IrIntrinsicOp.JoinWords or IrIntrinsicOp.Nand or IrIntrinsicOp.Nor or IrIntrinsicOp.Xnor
                or IrIntrinsicOp.AndNot or IrIntrinsicOp.OrNot or IrIntrinsicOp.Implies or IrIntrinsicOp.BitSelect
                or IrIntrinsicOp.Majority or IrIntrinsicOp.EnumHasFlag or IrIntrinsicOp.EnumIsDefined
                or IrIntrinsicOp.BigMul or IrIntrinsicOp.MulHigh or IrIntrinsicOp.AddCarry or IrIntrinsicOp.CarryOut
                or IrIntrinsicOp.SubBorrow or IrIntrinsicOp.BorrowOut or IrIntrinsicOp.ISqrt):
                return true;
            }
          }
      }

      return false;
    }

    private static string Sanitize(string name) {
      var sb = new StringBuilder(name.Length);
      foreach (var ch in name)
        sb.Append(char.IsAsciiLetterOrDigit(ch) || ch == '_' ? ch : '_');
      return sb.Length == 0 ? "f" : sb.ToString();
    }

    private string NewLabel(string prefix = "_L") => prefix + this._nextLabel++.ToString(CultureInfo.InvariantCulture);

    private void RequireHelper(string name) => this._usedHelpers.Add(name);

    private static void CheckLineLength(string line) {
      if (line.Length > _cmdLineLimit)
        throw new Refusal($"a generated command longer than {_cmdLineLimit} bytes");
    }

    public IReadOnlyList<string> EmitAll() {
      // Emit all functions first so we know exactly which helpers, trampolines, and init code are needed.
      // Keep user functions ahead of runtime helpers and legalized library functions after runtime helpers
      // so cmd.exe's forward label scans stay short and rarely wrap past large legalization tables.
      var implNames = new HashSet<string>(this._module.Implementations.Select(pair => pair.Function), StringComparer.Ordinal);
      var userFunctionLines = new List<string>();
      var implFunctionLines = new List<string>();
      foreach (var function in this._module.Functions) {
        if (this.IsAbstractOrLibraryStub(function))
          continue;

        var writer = new FunctionWriter(this, function, this._pureSetlocalFunctions.Contains(function.Name), false, null, null);
        writer.EmitFunction();
        if (implNames.Contains(function.Name))
          implFunctionLines.AddRange(writer.Lines);
        else
          userFunctionLines.AddRange(writer.Lines);
      }

      var initLines = new List<string>();
      var dispatchLines = new List<string>();
      var structLines = new List<string>();
      var enumLines = new List<string>();
      var helperLines = new List<string>();

      this.EmitDynamicDispatchTrampolines(dispatchLines);
      this.EmitStructHelpers(structLines);
      this.EmitEnumHelpers(enumLines);

      var cliLines = new List<string>();
      this.EmitDispatcher(cliLines);

      this.ExpandHelperDependencies();

      this._needsInit = this._module.Constants.Count > 0
        || this._module.Globals.Count > 0
        || this._module.Initializer is not null
        || this._module.Types.OfType<IrClassType>().Any()
        || this._usedHelpers.Contains("trap");

      if (this._needsInit) {
        this.EmitInitRoutine(initLines);
        this.ExpandHelperDependencies();
      }

      if (this._usedHelpers.Contains("strcode") || this._usedHelpers.Contains("fromcode"))
        this._needsStringEscapes = true;

      this.EmitRuntimeHelpers(helperLines);

      var result = new List<string>();
      this.EmitHeader(result);
      result.AddRange(cliLines);
      if (this._needsWorker)
        this.EmitWorkerEntrypoint(result);
      result.AddRange(userFunctionLines);
      result.AddRange(helperLines);
      result.AddRange(dispatchLines);
      result.AddRange(structLines);
      result.AddRange(enumLines);
      result.AddRange(implFunctionLines);
      result.AddRange(this._extraSubroutines);
      result.AddRange(initLines);

      foreach (var line in result)
        CheckLineLength(line);

      return result;
    }

    private bool IsAbstractOrLibraryStub(IrFunction function) {
      foreach (var iface in this._module.Types.OfType<IrInterfaceType>())
        if (iface.Methods.Any(m => m.Function == function.Name))
          return true;

      foreach (var cl in this._module.Types.OfType<IrClassType>())
        if (cl.Methods.Any(m => m.Function == function.Name && m.Dispatch == IrDispatch.Abstract))
          return true;

      return false;
    }

    private void EmitHeader(List<string> lines) {
      lines.Add("@echo off");
      if (this._needsStringEscapes) {
        lines.Add("setlocal EnableExtensions DisableDelayedExpansion");
        lines.Add("set \"_BANG=!\"");
        lines.Add("set \"_CARET=^\"");
        lines.Add("set _QUOT=\"");
        lines.Add("setlocal EnableDelayedExpansion");
      } else {
        lines.Add("setlocal EnableExtensions EnableDelayedExpansion");
      }

      if (this._needsWorker)
        lines.Add("if \"%~1\"==\"__ply_worker\" goto :__ply_worker");

      lines.Add("set /a \"_SP=0,_HID=0,_CS=0,_WID=0,_EX_ACTIVE=0,_EX_STK_N=0\"");
      if (this._usesBigInt)
        lines.Add("set /a \"_BI_b0_s=0,_BI_b0_n=0\"");
      if (this._needsInit)
        lines.Add("call :__ply_init");
    }

    private void EmitDispatcher(List<string> lines) {
      var publicFns = this._module.Functions.Where(f => f.IsPublic).ToList();
      var defaultKernel = publicFns.FirstOrDefault(f => f.Parameters.Count == 0 && f.ReturnType.Representation == IrType.I32)
        ?? (publicFns.Count == 1 && publicFns[0].Parameters.Count == 0 ? publicFns[0] : null);

      if (defaultKernel is not null)
        lines.Add($"if \"%~1\"==\"\" goto :__ply_default");

      foreach (var fn in publicFns)
        lines.Add($"if \"%~1\"==\"{fn.Name}\" goto :__ply_cli_{Sanitize(fn.Name)}");

      if (defaultKernel is not null) {
        lines.Add(":__ply_default");
        lines.Add($"call :{this._functionLabels[defaultKernel.Name]}");
        lines.Add("if \"!_EX_ACTIVE!\"==\"1\" (>&2 echo !_EX_TRAP! & exit /b 97)");
        if (defaultKernel.ReturnType.Representation == IrType.I32) {
          lines.Add("exit /b !_RET!");
        } else {
          this.EmitCliReturnFormat(lines, defaultKernel.ReturnType);
          lines.Add("exit /b 0");
        }
      } else {
        lines.Add(">&2 echo PLY_BATCH_ERROR=UnknownEntryPoint");
        lines.Add("exit /b 1");
      }

      foreach (var fn in publicFns) {
        lines.Add($":__ply_cli_{Sanitize(fn.Name)}");
        lines.Add("shift");
        var callArgs = new List<string>(fn.Parameters.Count);
        for (var i = 0; i < fn.Parameters.Count; ++i) {
          var param = fn.Parameters[i];
          var argVar = "_CLI_A" + i.ToString(CultureInfo.InvariantCulture);
          this.EmitCliArgParse(lines, param.Type, argVar, i);
          callArgs.Add($"\"!{argVar}!\"");
          if (i >= 8 && i + 1 < fn.Parameters.Count)
            lines.Add("shift");
        }

        var argsSuffix = callArgs.Count == 0 ? "" : " " + string.Join(" ", callArgs);
        lines.Add($"call :{this._functionLabels[fn.Name]}{argsSuffix}");
        lines.Add("if \"!_EX_ACTIVE!\"==\"1\" (>&2 echo !_EX_TRAP! & exit /b 97)");
        var retType = fn.IsAsync ? fn.ReturnType.Element! : fn.ReturnType;
        this.EmitCliReturnFormat(lines, retType);
        lines.Add("exit /b 0");
      }
    }

    private void EmitCliArgParse(List<string> lines, IrType type, string dstVar, int paramIndex) {
      var slot = paramIndex < 9 ? (paramIndex + 1).ToString(CultureInfo.InvariantCulture) : "9";
      var rawExpr = $"%~{slot}";
      if (type.Representation == IrType.Bool) {
        lines.Add($"set \"_raw={rawExpr}\"");
        lines.Add($"if /i \"!_raw!\"==\"true\" (set \"{dstVar}=1\") else if \"!_raw!\"==\"1\" (set \"{dstVar}=1\") else (set \"{dstVar}=0\")");
        return;
      }

      if (type.IsOptional) {
        lines.Add($"set \"_raw={rawExpr}\"");
        var parseLbl = this.NewLabel("_cp");
        var doneLbl = this.NewLabel("_cd");
        lines.Add($"if \"!_raw!\"==\"\" (set \"{dstVar}={_noneToken}\" & goto :{doneLbl})");
        lines.Add($"if /i \"!_raw!\"==\"null\" (set \"{dstVar}={_noneToken}\" & goto :{doneLbl})");
        lines.Add($":{parseLbl}");
        this.EmitCliArgParseFromVar(lines, type.Underlying!, dstVar, "_raw");
        lines.Add($":{doneLbl}");
        return;
      }

      if (type.IsArray) {
        lines.Add($"set \"_raw={rawExpr}\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add($"set \"{dstVar}=!_HID!\"");
        lines.Add($"set \"_AL_!_HID!=0\"");
        var doneArr = this.NewLabel("_ca");
        lines.Add($"if not defined _raw goto :{doneArr}");
        lines.Add($"if /i \"!_raw!\"==\"null\" (set \"{dstVar}={_nullToken}\" & goto :{doneArr})");
        lines.Add("set \"_raw=!_raw::=,!\"");
        lines.Add("set \"_ai=0\"");
        lines.Add("for %%E in (!_raw!) do (");
        lines.Add("  set \"_ae=%%~E\"");
        var elemVar = "_CE";
        var inner = new List<string>();
        this.EmitCliArgParseFromVar(inner, type.Element!, elemVar, "_ae");
        foreach (var l in inner)
          lines.Add("  " + l);
        lines.Add($"  for %%H in (!{dstVar}!) do set \"_A_%%H_!_ai!=!{elemVar}!\"");
        lines.Add("  set /a \"_ai+=1\"");
        lines.Add(")");
        lines.Add($"for %%H in (!{dstVar}!) do set \"_AL_%%H=!_ai!\"");
        lines.Add($":{doneArr}");
        return;
      }

      if (type.IsStruct) {
        var st = type.StructType!;
        lines.Add($"set \"_raw={rawExpr}\"");
        lines.Add("set \"_raw=!_raw::=,!\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add($"set \"{dstVar}=!_HID!\"");
        lines.Add("set \"_fi=0\"");
        lines.Add("for %%E in (!_raw!) do (");
        lines.Add("  set \"_fe_!_fi!=%%~E\"");
        lines.Add("  set /a \"_fi+=1\"");
        lines.Add(")");
        for (var fi = 0; fi < st.Fields.Count; ++fi) {
          var field = st.Fields[fi];
          lines.Add($"set \"_fraw=!_fe_{fi}!\"");
          this.EmitCliArgParseFromVar(lines, field.Type, "_fval", "_fraw");
          lines.Add($"for %%H in (!{dstVar}!) do set \"_O_%%H_{this._fieldKeys[field]}=!_fval!\"");
        }

        return;
      }

      lines.Add($"set \"_raw={rawExpr}\"");
      this.EmitCliArgParseFromVar(lines, type, dstVar, "_raw");
    }

    private void EmitCliArgParseFromVar(List<string> lines, IrType type, string dstVar, string srcVar) {
      var integral = type.Integral;
      if (integral.Representation == IrType.Bool) {
        lines.Add($"if /i \"!{srcVar}!\"==\"true\" (set \"{dstVar}=1\") else if \"!{srcVar}!\"==\"1\" (set \"{dstVar}=1\") else (set \"{dstVar}=0\")");
      } else if (integral.Representation == IrType.U32) {
        this.RequireHelper("parse_u32");
        lines.Add($"call :__ply_parse_u32 \"!{srcVar}!\"");
        lines.Add($"set \"{dstVar}=!_RET!\"");
      } else if (integral.Representation == IrType.I64) {
        this.RequireHelper("parse_i64");
        lines.Add($"call :__ply_parse_i64 \"!{srcVar}!\"");
        lines.Add($"set \"{dstVar}=!_RET!\"");
      } else if (integral.Representation == IrType.U64) {
        this.RequireHelper("parse_u64");
        lines.Add($"call :__ply_parse_u64 \"!{srcVar}!\"");
        lines.Add($"set \"{dstVar}=!_RET!\"");
      } else if (integral.IsInteger) {
        lines.Add($"set /a \"{dstVar}=!{srcVar}!\"");
        this.EmitNarrowMask(lines, integral, dstVar);
      } else if (type == IrType.F64) {
        this.RequireHelper("f64_parse");
        lines.Add($"set /a \"_HID+=1\" & set \"_S_s!_HID!=!{srcVar}!\"");
        lines.Add("call :__ply_f64_parse \"s!_HID!\" \"0\"");
        lines.Add($"set \"{dstVar}=!_RET!\"");
      } else if (type == IrType.F32) {
        this.RequireHelper("f64_parse");
        this.RequireHelper("f32_conv");
        lines.Add($"set /a \"_HID+=1\" & set \"_S_s!_HID!=!{srcVar}!\"");
        lines.Add("call :__ply_f64_parse \"s!_HID!\" \"0\"");
        lines.Add("call :__ply_f64_to_f32 \"!_RET!\"");
        lines.Add($"set \"{dstVar}=!_RET!\"");
      } else if (type.IsBigInt) {
        this._usesBigInt = true;
        this.RequireHelper("bi_parse");
        lines.Add($"call :__ply_bi_parse \"!{srcVar}!\" \"0\"");
        lines.Add($"set \"{dstVar}=!_RET!\"");
      } else if (type.IsString) {
        lines.Add($"if /i \"!{srcVar}!\"==\"null\" (set \"{dstVar}={_nullToken}\") else (set /a \"_HID+=1\" & set \"{dstVar}=s!_HID!\" & set \"_S_s!_HID!=!{srcVar}!\")");
      } else {
        lines.Add($"set \"{dstVar}=!{srcVar}!\"");
      }
    }

    private void EmitCliReturnFormat(List<string> lines, IrType returnType) {
      if (returnType == IrType.Void)
        return;

      var integral = returnType.Integral;
      if (integral == IrType.Bool) {
        lines.Add("if \"!_RET!\"==\"1\" (echo True) else (echo False)");
      } else if (integral == IrType.U32) {
        this.RequireHelper("fmt_u32");
        lines.Add("call :__ply_fmt_u32 \"!_RET!\"");
        lines.Add("echo(!_RET!");
      } else if (integral == IrType.I64) {
        this.RequireHelper("fmt_i64");
        lines.Add("call :__ply_fmt_i64 \"!_RET!\"");
        lines.Add("echo(!_RET!");
      } else if (integral == IrType.U64) {
        this.RequireHelper("fmt_u64");
        lines.Add("call :__ply_fmt_u64 \"!_RET!\"");
        lines.Add("echo(!_RET!");
      } else if (returnType == IrType.F64) {
        this.RequireHelper("f64_fmt");
        lines.Add("call :__ply_f64_fmt \"!_RET!\" \"0\" \"-1\" \"46\"");
        lines.Add("for %%S in (!_RET!) do echo(!_S_%%S!");
      } else if (returnType == IrType.F32) {
        this.RequireHelper("f32_conv");
        this.RequireHelper("f64_fmt");
        lines.Add("call :__ply_f32_to_f64 \"!_RET!\"");
        lines.Add("call :__ply_f64_fmt \"!_RET!\" \"0\" \"-1\" \"46\"");
        lines.Add("for %%S in (!_RET!) do echo(!_S_%%S!");
      } else if (returnType.IsBigInt) {
        this._usesBigInt = true;
        this.RequireHelper("bi_fmt");
        lines.Add("call :__ply_bi_fmt \"!_RET!\"");
        lines.Add("echo(!_RET!");
      } else if (returnType.IsString) {
        var nullLbl = this.NewLabel("_cs_nl");
        var dnLbl = this.NewLabel("_cs_dn");
        lines.Add($"if \"!_RET!\"==\"{_nullToken}\" goto :{nullLbl}");
        lines.Add("for %%S in (!_RET!) do echo(!_S_%%S!");
        lines.Add($"goto :{dnLbl}");
        lines.Add($":{nullLbl}");
        lines.Add("echo(");
        lines.Add($":{dnLbl}");
      } else {
        lines.Add("echo(!_RET!");
      }
    }

    private void EmitWorkerEntrypoint(List<string> lines) {
      lines.Add(":__ply_worker");
      lines.Add("set /a \"_SP=0,_HID=0,_CS=0,_WID=0,_EX_ACTIVE=0,_EX_STK_N=0\"");
      if (this._usesBigInt)
        lines.Add("set /a \"_BI_b0_s=0,_BI_b0_n=0\"");
      if (this._needsInit)
        lines.Add("call :__ply_init");
      lines.Add("set \"_w_res=%~2\"");
      lines.Add("set \"_w_err=%~3\"");
      lines.Add("set \"_w_done=%~4\"");
      lines.Add("set \"_w_fn=%~5\"");
      lines.Add("call :!_w_fn! \"%~6\" \"%~7\" \"%~8\" \"%~9\"");
      lines.Add("if \"!_EX_ACTIVE!\"==\"1\" goto :__ply_worker_err");
      lines.Add(">\"!_w_res!\" echo(!_RET!");
      lines.Add("goto :__ply_worker_done");
      lines.Add(":__ply_worker_err");
      lines.Add(">\"!_w_err!\" echo(!_EX_TYPE!:!_EX_TRAP!");
      lines.Add(":__ply_worker_done");
      lines.Add(">\"!_w_done!\" echo(1");
      lines.Add("exit /b 0");
    }

    private void EmitInitRoutine(List<string> lines) {
      lines.Add(":__ply_init");
      // Emit _ISA_ type hierarchy table packed into chunked FOR loops.
      var isaPairs = new List<string>();
      foreach (var ex in IrExceptionClass.All) {
        var subId = this._classIds[ex];
        foreach (var anc in ex.Lineage)
          isaPairs.Add($"{subId}_{this._classIds[anc]}");
      }

      foreach (var cl in this._module.Types.OfType<IrClassType>()) {
        var subId = this._classIds[cl];
        foreach (var anc in cl.Lineage)
          isaPairs.Add($"{subId}_{this._classIds[anc]}");
        foreach (var iface in cl.AllInterfaces)
          isaPairs.Add($"{subId}_{this._interfaceIds[iface]}");
      }

      EmitPackedForList(lines, isaPairs, "for %%I in (", ") do set \"_ISA_%%I=1\"", 800);

      // Emit module constants. Read-only lookup tables copied in solely by legalized library implementations
      // do not consume the user's mutable/constant collection budget.
      var userConstants = this.CollectUserReferencedConstants();
      foreach (var constant in this._module.Constants) {
        var varName = this._constVars[constant];
        if (constant.Type.IsArray) {
          if (userConstants.Contains(constant))
            this.ReserveCollectionSlots(Math.Max(constant.Values.Count, constant.Strings.Count));
          lines.Add("set /a \"_HID+=1\"");
          lines.Add($"set \"{varName}=!_HID!\"");
          var elemType = constant.Type.Element!;
          if (elemType.IsString) {
            lines.Add($"set \"_AL_!_HID!={constant.Strings.Count.ToString(CultureInfo.InvariantCulture)}\"");
            for (var i = 0; i < constant.Strings.Count; ++i) {
              var sLit = this.EscapeStringLiteral(constant.Strings[i]);
              lines.Add("set /a \"_HID+=1\"");
              lines.Add($"set \"_S_s!_HID!={sLit}\"");
              lines.Add($"for %%H in (!{varName}!) do set \"_A_%%H_{i.ToString(CultureInfo.InvariantCulture)}=s!_HID!\"");
            }
          } else {
            lines.Add($"set \"_AL_!_HID!={constant.Values.Count.ToString(CultureInfo.InvariantCulture)}\"");
            if (constant.Values.Count > 0) {
              lines.Add("set \"_ci=0\"");
              var items = new List<string>(constant.Values.Count);
              for (var i = 0; i < constant.Values.Count; ++i)
                items.Add(FormatConstValue(elemType, constant.Values[i]));
              EmitPackedForList(lines, items, "for %%V in (", ") do (set \"_A_!_HID!_!_ci!=%%V\" & set /a \"_ci+=1\")", 800);
            }
          }
        } else if (constant.Type.IsString) {
          var sLit = this.EscapeStringLiteral(constant.Strings[0]);
          lines.Add("set /a \"_HID+=1\"");
          lines.Add($"set \"_S_s!_HID!={sLit}\"");
          lines.Add($"set \"{varName}=s!_HID!\"");
        } else {
          lines.Add($"set \"{varName}={FormatConstValue(constant.Type, constant.Values[0])}\"");
        }
      }

      // Emit module globals in declaration order.
      if (this._module.Globals.Count > 0) {
        var dummyFn = new IrFunction("__ply_globals", false, IrType.Void, [], [], new([]));
        var initWriter = new FunctionWriter(this, dummyFn, false, false, null, "__ply_globals");
        lines.Add("set /a \"_SP+=1\"");
        foreach (var global in this._module.Globals) {
          var gVar = this._globalVars[global];
          if (global.Initializer is { } initExpr) {
            var valSlot = initWriter.EmitExpr(initExpr, 0);
            initWriter.EmitReadSlotToGlobal(valSlot, gVar);
          } else {
            initWriter.EmitDefaultValue(global.Type, 0);
            initWriter.EmitReadSlotToGlobal(0, gVar);
          }
        }

        lines.AddRange(initWriter.Lines);
        lines.Add("set /a \"_SP-=1\"");
      }

      if (this._module.Initializer is { } initializer)
        lines.Add($"call :{this._functionLabels[initializer]}");

      lines.Add("goto :eof");
    }

    private static void EmitPackedForList(List<string> lines, IReadOnlyList<string> items, string prefix, string suffix, int maxLineLength) {
      if (items.Count == 0)
        return;
      var budget = maxLineLength - prefix.Length - suffix.Length;
      var chunk = new StringBuilder();
      foreach (var item in items) {
        if (chunk.Length > 0 && chunk.Length + 1 + item.Length > budget) {
          lines.Add(prefix + chunk + suffix);
          chunk.Clear();
        }
        if (chunk.Length > 0)
          chunk.Append(' ');
        chunk.Append(item);
      }

      if (chunk.Length > 0)
        lines.Add(prefix + chunk + suffix);
    }

    private HashSet<IrModuleConst> CollectUserReferencedConstants() {
      var result = new HashSet<IrModuleConst>(ReferenceEqualityComparer.Instance);
      if (this._module.Implementations.Count == 0) {
        foreach (var c in this._module.Constants)
          result.Add(c);
        return result;
      }

      var implNames = new HashSet<string>(this._module.Implementations.Select(pair => pair.Function), StringComparer.Ordinal);
      foreach (var g in this._module.Globals)
        if (g.Initializer is { } init)
          foreach (var node in IrTree.Nodes(init))
            if (node is IrConstRef cr)
              result.Add(cr.Constant);

      foreach (var fn in this._module.Functions)
        if (!implNames.Contains(fn.Name))
          foreach (var node in IrTree.Nodes(fn.Body))
            if (node is IrConstRef cr)
              result.Add(cr.Constant);

      return result;
    }

    private string EscapeStringLiteral(string text) {
      foreach (var ch in text)
        if (ch is < ' ' or > '~')
          throw new Refusal("non-printable or non-ASCII text in string literal");

      var sb = new StringBuilder(text.Length * 2);
      foreach (var ch in text) {
        switch (ch) {
          case '%':
            sb.Append("%%");
            break;
          case '!':
            this._needsStringEscapes = true;
            sb.Append("!_BANG!");
            break;
          case '^':
            this._needsStringEscapes = true;
            sb.Append("!_CARET!");
            break;
          case '"':
            this._needsStringEscapes = true;
            sb.Append("!_QUOT!");
            break;
          default:
            sb.Append(ch);
            break;
        }
      }

      return sb.ToString();
    }

    private static string FormatConstValue(IrType type, long value) {
      if (type == IrType.F64) {
        var hi = unchecked((int)(value >> 32));
        var lo = unchecked((int)value);
        return $"{hi.ToString(CultureInfo.InvariantCulture)}:{lo.ToString(CultureInfo.InvariantCulture)}";
      }

      if (type == IrType.F32)
        return unchecked((int)value).ToString(CultureInfo.InvariantCulture);

      var integral = type.Integral;
      if (integral.Representation == IrType.Bool)
        return value == 0 ? "0" : "1";
      if (integral.IsLong) {
        var hi = unchecked((int)(value >> 32));
        var lo = unchecked((int)value);
        return $"{hi.ToString(CultureInfo.InvariantCulture)}:{lo.ToString(CultureInfo.InvariantCulture)}";
      }

      var wrapped = unchecked((int)IrOperators.Wrap(integral, value));
      return wrapped.ToString(CultureInfo.InvariantCulture);
    }

    private static string SafeInt32Literal(int value)
      => value == int.MinValue ? "-2147483647-1" : value.ToString(CultureInfo.InvariantCulture);

    private void EmitNarrowMask(List<string> lines, IrType integral, string varName) {
      switch (integral.Kind) {
        case IrTypeKind.U8:
          lines.Add($"set /a \"{varName}=({varName})&255\"");
          break;
        case IrTypeKind.I8:
          lines.Add($"set /a \"{varName}=((({varName})&255)^128)-128\"");
          break;
        case IrTypeKind.U16:
          lines.Add($"set /a \"{varName}=({varName})&65535\"");
          break;
        case IrTypeKind.I16:
          lines.Add($"set /a \"{varName}=((({varName})&65535)^32768)-32768\"");
          break;
      }
    }

  }

}
