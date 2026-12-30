using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The inline assembler (#2776): each instruction computed on the registers of <c>REG</c> by the helpers of
/// <see cref="PbAsmHelpers"/>, a variable it names read and written as the program's own, a place in
/// memory as <c>PEEK</c> and <c>POKE</c> see it, and an <c>INT</c> answered as <c>CALL INTERRUPT</c>
/// answers it. The parser has made the jumps <c>IF</c>s with a <c>GOTO</c> already.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The number of an instruction of two operands, or of one, in the helpers' <c>PlyAsmOp&amp;</c>.</summary>
  private static readonly Dictionary<string, int> _asmOperations = new() {
    ["ADD"] = 0, ["ADC"] = 1, ["SUB"] = 2, ["CMP"] = 2, ["SBB"] = 3, ["AND"] = 4, ["TEST"] = 4, ["OR"] = 5, ["XOR"] = 6,
    ["INC"] = 7, ["DEC"] = 8, ["NEG"] = 9, ["SHL"] = 10, ["SAL"] = 10, ["SHR"] = 11, ["SAR"] = 12, ["ROL"] = 13, ["ROR"] = 14
  };

  private static int AsmArity(string mnemonic) => mnemonic switch {
    "CBW" or "CWD" or "NOP" or "CLC" or "STC" or "CMC" => 0,
    "INC" or "DEC" or "NEG" or "NOT" or "MUL" or "IMUL" or "DIV" or "IDIV" or "PUSH" or "POP" or "INT" or "CALL" => 1,
    _ => 2
  };

  /// <summary>The most strings the string manager's handles name.</summary>
  private const int StringHandles = 255;

  /// <summary>Whether the program calls the string manager, whose pointers <c>PEEK</c>, <c>POKE</c> and the inline assembler then follow (#3878).</summary>
  private bool _callsStrings;

  /// <summary>The keys of the main program's variables an instruction names.</summary>
  private readonly HashSet<string> _asmNames = new(StringComparer.Ordinal);

  /// <summary>The handles of the main program's strings that instructions name, by the variable's key.</summary>
  private readonly Dictionary<string, int> _mainHandles = new(StringComparer.Ordinal);

  /// <summary>The strings of a procedure that its instructions name, with their handles.</summary>
  private readonly Dictionary<PbScope, List<(int Handle, PbSlot Variable)>> _localHandles = [];

  private int _handles;

  /// <summary>The variables the inline assembler of the program names, before any statement is lowered.</summary>
  private void FindAsmNames(IReadOnlyList<PbStatement> statements) {
    foreach (var asm in statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement])).OfType<PbAsm>()) {
      this._callsStrings |= asm.Mnemonic == "CALL";
      foreach (var name in AsmNames(asm))
        this._asmNames.Add(this.MainKey(name.Name, name.Suffix, null, name.At));
    }
  }

  /// <summary>The variables an instruction names; what a <c>CALL</c> names is none.</summary>
  private static IEnumerable<PbName> AsmNames(PbAsm asm)
    => asm.Mnemonic == "CALL" ? [] : asm.Operands.Select(operand => operand.Variable).OfType<PbName>();

  private int NewHandle(PbAt at)
    => ++this._handles <= StringHandles ? this._handles : throw this.Unsupported(at, $"inline assembler on more than {StringHandles} strings");

  /// <summary>
  /// A string of the main program that an instruction names, <see langword="null"/> for any other variable:
  /// it is the string of its handle, so every instruction, <c>PEEK</c> and <c>POKE</c> of the program
  /// reaches its characters.
  /// </summary>
  private PbSlot? HandledVariable(string name, PbType type, PbAt at) {
    var key = PbScope.Key(name, type);
    if (type.Kind != PbKind.String || !this._asmNames.Contains(key))
      return null;
    var handle = this._mainHandles[key] = this.NewHandle(at);
    return new PbSlot(type, null, null) { Memory = this.HandledString(handle) };
  }

  /// <summary>The string of a handle.</summary>
  private PbElementPlace HandledString(int handle) => new(this.FileTable("PLYTHSTR", "$"), Int32(handle));

  /// <summary>
  /// The strings of the procedure being lowered that its instructions name. They are variables of one
  /// call, so an instruction that reaches memory or the string manager finds copies of them.
  /// </summary>
  private List<(int Handle, PbSlot Variable)> LocalHandles() {
    if (this._scope.IsMain)
      return [];
    if (this._localHandles.TryGetValue(this._scope, out var handles))
      return handles;
    this._localHandles[this._scope] = handles = [];
    foreach (var name in Walk(this._scope.Signature!.Source.Body).OfType<PbAsm>().SelectMany(AsmNames))
      if (this.PlaceOf(name) is PbSlotPlace { Type.Kind: PbKind.String, Slot: var variable } && handles.All(handle => handle.Variable != variable))
        handles.Add((this.NewHandle(name.At), variable));
    return handles;
  }

  /// <summary>
  /// An instruction. One that reaches memory or the string manager finds the procedure's strings in their
  /// handles, and what it writes there is theirs after it; outside the procedure their handles are none.
  /// </summary>
  private void Asm(PbAsm asm, List<IrStmt> into) {
    var (mnemonic, operands, at) = (asm.Mnemonic, asm.Operands, asm.At);
    if (asm.Error is { } error)
      throw this.Unresolved(at, error);
    if (operands.Count != AsmArity(mnemonic))
      throw this.Unresolved(at, $"{mnemonic} takes {AsmArity(mnemonic)} operand(s), not {operands.Count}");
    if (mnemonic is "PUSH" or "POP" && operands[0].Bits == 8)
      throw this.Unresolved(at, $"{mnemonic} of 8 bits: the stack holds words");
    var memory = operands.Any(operand => operand.Kind == PbAsmOperandKind.Memory);
    var strings = this._callsStrings && (memory || mnemonic == "CALL") ? this.LocalHandles() : [];
    foreach (var (handle, variable) in strings)
      into.Add(this.HandledString(handle).Store(variable.Load()));
    this.AsmInstruction(mnemonic, operands, at, into);
    foreach (var (handle, variable) in strings) {
      if (memory)
        into.Add(variable.Store(this.HandledString(handle).Load()));
      into.Add(this.HandledString(handle).Store(new IrStrConst("")));
    }
  }

  private void AsmInstruction(string mnemonic, IReadOnlyList<PbAsmOperand> operands, PbAt at, List<IrStmt> into) {
    PbValue Long(IrExpr value) => new(value, PbType.Long);
    switch (mnemonic) {
      case "CALL":
        this.AsmCall(operands[0], at, into);
        return;
      case "NOP":
        return;
      case "CBW" or "CWD":
        this.Helper(into, mnemonic == "CBW" ? "PlyAsmCbw" : "PlyAsmCwd");
        return;
      case "CLC" or "STC" or "CMC":
        this.Helper(into, "PlyAsmCarry", Long(Int32(mnemonic == "CLC" ? 0 : mnemonic == "STC" ? 1 : 2)));
        return;
      case "INT": {
        if (operands[0] is not { Kind: PbAsmOperandKind.Immediate, Value: var vector } || !_interrupts.Contains(vector & 0xFF))
          throw this.Unsupported(at, "INT of a vector the run time does not answer");
        this.Helper(into, "PlyInterrupt", Long(Int32((int)vector)));
        return;
      }
      case "PUSH":
        this.Helper(into, "PlyAsmPush", Long(this.AsmRead(operands[0], 16, at, into)));
        return;
      case "POP":
        this.AsmWrite(operands[0], this.CallHelper("PlyAsmPop").Expr, 16, at, into);
        return;
    }

    var bits = this.AsmBits(_asmOperations.TryGetValue(mnemonic, out var shift) && shift >= 10 ? [operands[0]] : operands, mnemonic, at);
    switch (mnemonic) {
      case "MOV":
        this.AsmWrite(operands[0], this.AsmRead(operands[1], bits, at, into), bits, at, into);
        return;
      case "XCHG": {
        var first = this._scope.Temporary(IrType.I32);
        into.Add(new IrAssign(first, this.AsmRead(operands[0], bits, at, into)));
        this.AsmWrite(operands[0], this.AsmRead(operands[1], bits, at, into), bits, at, into);
        this.AsmWrite(operands[1], new IrLocalRef(first), bits, at, into);
        return;
      }
      case "NOT":
        this.AsmWrite(operands[0], new IrBinary(IrBinaryOp.Xor, this.AsmRead(operands[0], bits, at, into), Int32(bits == 8 ? 0xFF : 0xFFFF)), bits, at, into);
        return;
      case "MUL" or "IMUL" or "DIV" or "IDIV":
        this.Helper(into, mnemonic.EndsWith("MUL") ? "PlyAsmMul" : "PlyAsmDiv", Long(Int32(mnemonic[0] == 'I' ? -1 : 0)), Long(this.AsmRead(operands[0], bits, at, into)), Long(Int32(bits)));
        return;
    }

    var operation = _asmOperations[mnemonic];
    var source = operands.Count == 2 ? this.AsmRead(operands[1], operation >= 10 ? 8 : bits, at, into) : Int32(0);
    var result = this.CallHelper("PlyAsmOp", Long(Int32(operation)), Long(this.AsmRead(operands[0], bits, at, into)), Long(source), Long(Int32(bits)));
    if (mnemonic is "CMP" or "TEST")
      into.Add(new IrExprStmt(result.Expr));
    else
      this.AsmWrite(operands[0], result.Expr, bits, at, into);
  }

  /// <summary>The width of an instruction's operands: a register's, else <c>BYTE PTR</c>'s or <c>WORD PTR</c>'s, else a variable's.</summary>
  private int AsmBits(IReadOnlyList<PbAsmOperand> operands, string mnemonic, PbAt at) {
    var stated = operands.Select(operand => operand.Bits).Where(bits => bits != 0).ToList();
    if (stated.Distinct().Count() > 1)
      throw this.Unresolved(at, $"{mnemonic} of operands of {stated[0]} and {stated[1]} bits");
    if (stated.Count > 0)
      return stated[0];
    foreach (var operand in operands)
      if (operand is { Kind: PbAsmOperandKind.Variable, Variable: { } variable })
        return this.AsmVariableBits(variable, at);
    throw this.Unresolved(at, "the width of the operands is not known: name a register, or write BYTE PTR or WORD PTR");
  }

  /// <summary>
  /// <c>CALL</c> of the string manager's <c>GetStrLoc</c> or <c>GetStrLen</c> (and <c>GET$LOC</c>, <c>GET$LEN</c>),
  /// which pop a handle; its <c>GetStrAlloc</c> and <c>RlsStrAlloc</c>, and anything else, are refused.
  /// </summary>
  private void AsmCall(PbAsmOperand target, PbAt at, List<IrStmt> into) {
    var name = target.Kind == PbAsmOperandKind.Variable ? ((PbName)target.Variable!).Name.ToUpperInvariant() + ((PbName)target.Variable!).Suffix : "";
    switch (name) {
      case "GETSTRLOC" or "GET$LOC" or "GETSTRLEN" or "GET$LEN":
        this.Helper(into, "PlyAsmStrings", new PbValue(Int32(name.EndsWith("LOC", StringComparison.Ordinal) ? 1 : 0), PbType.Long));
        return;
      case "GETSTRALLOC" or "GET$ALLOC" or "RLSSTRALLOC" or "RLS$ALLOC":
        throw this.Unsupported(at, $"CALL {name}, a handle no variable owns");
      default:
        throw this.Unsupported(at, $"CALL {(name.Length > 0 ? name : "of a place")}");
    }
  }

  /// <summary>The handle of a string variable, 0 while it is empty.</summary>
  private IrExpr AsmHandle(PbExpr variable, PbPlace place) {
    // the parser names a variable of the inline assembler by a PbName, never an element or a field
    var name = (PbName)variable;
    var handle = place is PbSlotPlace { Slot: var slot }
      ? this.LocalHandles().First(local => local.Variable == slot).Handle
      : this._mainHandles[this.MainKey(name.Name, name.Suffix, null, name.At)];
    return this.CallHelper("PlyAsmHandle", new PbValue(Int32(handle), PbType.Long), new PbValue(place.Load(), PbType.String)).Expr;
  }

  /// <summary>The width of a variable an instruction names: a <c>BYTE</c> is 8 bits, an <c>INTEGER</c> or a <c>WORD</c> 16; any other is refused.</summary>
  private int AsmVariableBits(PbExpr variable, PbAt at) {
    var type = this.AsmTarget(variable, at).Type;
    return type.Kind switch {
      PbKind.Byte => 8,
      PbKind.Integer or PbKind.Word => 16,
      _ => throw this.Unsupported(at, $"inline assembler on a {type} variable")
    };
  }

  /// <summary>
  /// The variable an instruction names. A parameter passed by reference is refused: its name is the slot
  /// of a far pointer on the stack there, not the value, and PB-Compiler binds no such name either.
  /// </summary>
  private PbPlace AsmTarget(PbExpr variable, PbAt at) {
    var place = this.Target(variable);
    if (variable is PbName name && this._scope.Signature is { IsDefFn: false } signature
      && signature.Parameters.Any(parameter => !parameter.Source.ByVal && parameter.Type == place.Type && parameter.Source.Name.Equals(name.Name, StringComparison.OrdinalIgnoreCase)))
      throw this.Unsupported(at, $"inline assembler on {name.Name}{name.Suffix}, a parameter passed by reference");
    return place;
  }

  /// <summary>The offset of a place in memory: its displacement and the base registers, in 16 bits.</summary>
  private IrExpr AsmOffset(PbAsmOperand operand) {
    IrExpr offset = Int32((int)operand.Value);
    foreach (var register in operand.Bases)
      offset = new IrBinary(IrBinaryOp.Add, offset, this.CallHelper("PlyAsmGet", new PbValue(Int32(register), PbType.Long), new PbValue(Int32(0), PbType.Long)).Expr);
    return offset;
  }

  private IrExpr AsmSegment(PbAsmOperand operand)
    => operand.Segment == PbAsm.StackSegment ? Int32(-1) : this.CallHelper("PlyAsmGet", new PbValue(Int32(operand.Segment), PbType.Long), new PbValue(Int32(0), PbType.Long)).Expr;

  /// <summary>The value of an operand, unsigned, in an <c>i32</c>.</summary>
  private IrExpr AsmRead(PbAsmOperand operand, int bits, PbAt at, List<IrStmt> into) {
    PbValue Long(IrExpr value) => new(value, PbType.Long);
    switch (operand.Kind) {
      case PbAsmOperandKind.Register:
        return this.CallHelper("PlyAsmGet", Long(Int32(operand.Register)), Long(Int32(operand.Part))).Expr;
      case PbAsmOperandKind.Immediate:
        return Int32((int)(operand.Value & (bits == 8 ? 0xFF : 0xFFFF)));
      case PbAsmOperandKind.Memory:
        return this.CallHelper("PlyAsmPeek", Long(this.AsmSegment(operand)), Long(this.AsmOffset(operand)), Long(Int32(bits))).Expr;
      default: {
        if (this.AsmTarget(operand.Variable!, at) is { Type.Kind: PbKind.String } text)
          return this.AsmHandle(operand.Variable!, text);
        var width = this.AsmVariableBits(operand.Variable!, at);
        var value = this.Converted(this.Expression(operand.Variable!), PbType.Long, at);
        into.AddRange(this.TakePending());
        return new IrBinary(IrBinaryOp.And, value, Int32(width == 8 ? 0xFF : 0xFFFF));
      }
    }
  }

  /// <summary>Writes a value of an instruction to its first operand.</summary>
  private void AsmWrite(PbAsmOperand operand, IrExpr value, int bits, PbAt at, List<IrStmt> into) {
    PbValue Long(IrExpr expression) => new(expression, PbType.Long);
    switch (operand.Kind) {
      case PbAsmOperandKind.Register:
        this.Helper(into, "PlyAsmSet", Long(Int32(operand.Register)), Long(Int32(operand.Part)), Long(value));
        return;
      case PbAsmOperandKind.Immediate:
        throw this.Unresolved(at, "a number is no place an instruction can write");
      case PbAsmOperandKind.Memory:
        this.Helper(into, "PlyAsmPoke", Long(this.AsmSegment(operand)), Long(this.AsmOffset(operand)), Long(value), Long(Int32(bits)));
        return;
      default: {
        var place = this.AsmTarget(operand.Variable!, at);
        if (place.Type.Kind == PbKind.String)
          throw this.Unsupported(at, "a handle written to a STRING variable");
        var width = this.AsmVariableBits(operand.Variable!, at);
        // a byte written to a word is its low one
        if (bits < width)
          value = new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.And, this.AsmRead(operand, width, at, into), Int32(0xFF00)), new IrBinary(IrBinaryOp.And, value, Int32(0xFF)));
        // the bits of the register, as the variable's type reads them
        var stored = place.Type.Kind == PbKind.Integer ? this.CallHelper("PlyAsmSigned", Long(value), Long(Int32(width))) : Long(new IrBinary(IrBinaryOp.And, value, Int32(width == 8 ? 0xFF : 0xFFFF)));
        this.Store(place, stored, at, into);
        return;
      }
    }
  }

  /// <summary>The condition of a jump of the inline assembler.</summary>
  private PbValue AsmCondition(PbAsmCondition condition)
    => this.CallHelper(condition.Loop ? "PlyAsmLoop" : "PlyAsmCond", new PbValue(Int32(condition.Condition), PbType.Long));
}
