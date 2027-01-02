using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// Pointers (#2358): <c>VARPTR</c>, <c>VARSEG</c> and <c>VARPTR32</c>, variables declared <c>AS type PTR</c>,
/// <c>@p</c>, <c>@p[index]</c>, <c>@p.field</c> and a pointer passed <c>BYVAL</c> for a parameter passed by
/// reference. A variable or an array of the main program whose address the program takes lies in the
/// megabyte that stands in for DOS's (<see cref="PbMemoryHelpers"/>), each at offset 0 of a segment of its
/// own: a variable from segment <c>&amp;H1000</c>, an array from <c>&amp;H4000</c> where its <c>DIM</c> runs.
/// A pointer is a <c>DWORD</c> of the segment in its high word and the offset in its low one, as
/// <c>VARPTR32</c> forms it, so <c>DEF SEG = VARSEG(x)</c> and <c>PEEK(VARPTR(x))</c> read the bytes the
/// variable holds, an array's elements the first subscript fastest, and adding to a pointer moves its offset.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The functions that give the address of a place.</summary>
  private static readonly HashSet<string> _addressFunctions = new(StringComparer.OrdinalIgnoreCase) { "VARPTR", "VARSEG", "VARPTR32" };

  /// <summary>The functions that give the address of a label.</summary>
  private static readonly HashSet<string> _codeFunctions = new(StringComparer.OrdinalIgnoreCase) { "CODEPTR", "CODEPTR32" };

  /// <summary>The first segment of the variables whose address is taken, and the first the arrays are allocated from.</summary>
  private const int VariableSegments = 0x1000, ArraySegments = 0x4000;

  /// <summary>The names of the variables and of the arrays an address function names, wherever it stands.</summary>
  private readonly HashSet<string> _addressedNames = new(StringComparer.OrdinalIgnoreCase), _addressedArrays = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The type each pointer variable points at.</summary>
  private readonly Dictionary<PbSlot, PbType> _pointees = [];

  /// <summary>The segment the next variable whose address is taken lies at.</summary>
  private int _nextSegment = VariableSegments;

  /// <summary>Notes the variables and the arrays whose address the program takes, which lie in memory.</summary>
  private void FindAddressed(IEnumerable<PbStatement> statements) {
    foreach (var call in statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement])).SelectMany(Expressions).SelectMany(Descendants).OfType<PbCall>()) {
      if (call is not { Target: PbName { Name: var name }, Arguments: [var argument] } || !_addressFunctions.Contains(name))
        continue;
      var root = argument;
      while (root is PbMember member)
        root = member.Target;
      if (root is PbName variable)
        this._addressedNames.Add(variable.Name);
      else if (root is PbCall { Target: PbName array })
        this._addressedArrays.Add(array.Name);
    }
  }

  /// <summary>Whether a value of a type can lie in memory: a number other than <c>EXT</c>, a string of a size of its own, or a record of them.</summary>
  private static bool LiesInMemory(PbType type)
    => type.Record is { } record ? record.Ordered.All(field => LiesInMemory(field.Type)) : type.IsSized || type.IsNumeric && type.Kind is not (PbKind.Ext or PbKind.Bcd);

  /// <summary>A variable of the main program whose address the program takes, in a segment of its own; <see langword="null"/> for any other.</summary>
  private PbSlot? AddressedVariable(string name, PbType type, PbAt at) {
    if (!this._addressedNames.Contains(name) || !LiesInMemory(type))
      return null;
    var segment = this._nextSegment;
    this._nextSegment += (SizeOfField(type) + 15) / 16;
    if (this._nextSegment > ArraySegments)
      throw this.Unsupported(at, $"variables whose address is taken of more than {(ArraySegments - VariableSegments) * 16 / 1024} KB");
    return this.MemorySlot(type, segment, 0);
  }

  /// <summary>The variable of a type at a segment and offset: one per field of a record, laid out as PowerBASIC lays it.</summary>
  private PbSlot MemorySlot(PbType type, int segment, int offset) {
    if (type.Record is { } record) {
      var fields = new Dictionary<string, PbSlot>(StringComparer.OrdinalIgnoreCase);
      foreach (var (name, field) in record.Ordered) {
        fields[name] = this.MemorySlot(field, segment, offset);
        offset += SizeOfField(field);
      }

      return new PbSlot(type, null, null) { Fields = fields };
    }

    // memory starts zeroed, as a variable of every type starts
    return new PbSlot(type, null, null) { Memory = this.MemoryAt(type, Int32(segment), Int32(offset)) };
  }

  /// <summary>The place of a value of a type at a segment and offset: the fields of a record at theirs.</summary>
  private PbPlace MemoryAt(PbType type, IrExpr segment, IrExpr offset) {
    if (type.Record is { } record) {
      var fields = new Dictionary<string, PbPlace>(StringComparer.OrdinalIgnoreCase);
      var at = 0;
      foreach (var (name, field) in record.Ordered) {
        fields[name] = this.MemoryAt(field, segment, Add(offset, Int32(at)));
        at += SizeOfField(field);
      }

      return new PbRecordPlace(type, fields);
    }

    var where = new PbValue(segment, PbType.Long);
    var from = new PbValue(offset, PbType.Long);
    return new PbMemoryPlace(type, this.Peeked(where, from, type, default).Expr,
      value => new IrExprStmt(this.CallHelper("PlyPokeAt", where, from, new PbValue(this.Bytes(new PbValue(value, type)), PbType.String)).Expr)) {
      Segment = segment,
      Offset = offset
    };
  }

  /// <summary>The segment of new zeroed bytes for the elements of an array that lies in memory.</summary>
  private IrExpr Allocation(PbArray array, IrExpr length)
    => this.CallHelper("PlyAlloc", new PbValue(Multiply(length, Int32(SizeOf(array.Element))), PbType.Long)).Expr;

  /// <summary>Notes what a variable declared <c>AS type PTR</c> points at.</summary>
  private void NotePointer(PbSlot slot, string name, PbTypeRef? declared, PbAt at) {
    if (this.Unaliased(declared) is { IsPointer: true } pointer)
      this._pointees[slot] = this.TypeOf(name, "", pointer with { IsPointer = false }, at).Stored;
  }

  /// <summary><c>VARPTR</c>, <c>VARSEG</c> or <c>VARPTR32</c> of a place, or <see langword="null"/> for another name.</summary>
  private PbValue? AddressFunction(string full, IReadOnlyList<PbExpr> arguments, PbAt at) {
    if (!_addressFunctions.Contains(full))
      return null;
    if (arguments.Count != 1)
      throw this.Unresolved(at, $"{full} takes 1 argument(s), not {arguments.Count}");
    var (segment, offset) = this.AddressOf(arguments[0], full.ToUpperInvariant(), at);
    return full.ToUpperInvariant() switch {
      "VARPTR" => new(this.Converted(new PbValue(offset, PbType.Long), PbType.Word, at), PbType.Word),
      // a segment past &H7FFF is a negative INTEGER, as PowerBASIC gives it
      "VARSEG" => new(new IrConvert(IrType.I16, new IrConditional(new IrBinary(IrBinaryOp.Greater, segment, Int32(32767)), Subtract(segment, Int32(65536)), segment)), PbType.Integer),
      _ => new(Pointer(segment, offset), PbType.Dword)
    };
  }

  /// <summary>The <c>DWORD</c> of a segment and an offset: the segment in its high word.</summary>
  private static IrExpr Pointer(IrExpr segment, IrExpr offset)
    => new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, new IrConvert(IrType.U32, segment), new IrConst(IrType.U32, 65536)), new IrConvert(IrType.U32, offset));

  /// <summary>The segment and the offset of a place in memory: of a record, of its first field.</summary>
  private (IrExpr Segment, IrExpr Offset) AddressOf(PbExpr argument, string full, PbAt at) {
    var place = this.PlaceOf(argument) ?? throw this.Unresolved(argument.At, $"{full} takes a variable, an element of an array or a field");
    while (place.Fields is { } fields)
      place = fields[place.Type.Record!.Ordered[0].Name];
    if (place is PbMemoryPlace { Segment: { } segment, Offset: { } offset })
      return (segment, offset);
    throw place.Type.Kind == PbKind.String
      ? this.Unsupported(at, $"{full} of a dynamic STRING")
      : this.Unsupported(at, $"{full} of a variable of a procedure, a parameter, an EXT or a field of a UNION");
  }

  /// <summary>
  /// <c>@p</c>, <c>@p[index]</c>: the value of the pointer's type at its segment and offset, the element
  /// <c>index</c> values of that type after it. The offset wraps within the segment.
  /// </summary>
  private PbPlace Deref(PbDeref deref) {
    var slot = this.Variable(deref.Pointer.Name, deref.Pointer.Suffix, deref.Pointer.At);
    if (!this._pointees.TryGetValue(slot, out var type))
      throw this.Unresolved(deref.At, $"'{deref.Pointer.Name}' is no pointer: @ takes a variable declared AS type PTR");
    return this.Dereferenced(new PbValue(slot.Load(), slot.Type), type, deref.Index, deref.At);
  }

  /// <summary>The place a pointer value points at, of a type, or the element <paramref name="index"/> after it.</summary>
  private PbPlace Dereferenced(PbValue pointer, PbType type, PbExpr? index, PbAt at) {
    if (!LiesInMemory(type))
      throw this.Unsupported(at, $"a pointer to a {type}");
    var value = this._scope.Temporary(IrType.U32);
    this._pending.Add(new IrAssign(value, this.Converted(pointer, PbType.Dword, at)));
    var segment = new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.ShiftRightLogical, new IrLocalRef(value), new IrConst(IrType.I32, 16)));
    IrExpr offset = new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.And, new IrLocalRef(value), new IrConst(IrType.U32, 65535)));
    if (index is not null)
      offset = Add(offset, Multiply(this.Index(index), Int32(SizeOfField(type))));
    return this.MemoryAt(type, segment, offset);
  }

  /// <summary>
  /// An argument written <c>BYVAL</c> for a parameter passed by reference: of a pointer, the place it
  /// points at, as the type of the parameter, which PowerBASIC passes the address of; <see langword="null"/>
  /// for any other value, which is passed as a value.
  /// </summary>
  private PbPlace? Overridden(PbExpr argument, PbType type) {
    if (argument is not PbParenthesized { ByVal: true, Inner: var inner })
      return null;
    var pointer = inner is PbName name && this._pointees.ContainsKey(this.Variable(name.Name, name.Suffix, name.At))
      || inner is PbCall { Target: PbName { Name: var function } } && function.Equals("VARPTR32", StringComparison.OrdinalIgnoreCase);
    return pointer ? this.Dereferenced(this.Expression(inner), type, null, argument.At) : null;
  }

  /// <summary>
  /// <c>CODEPTR</c> and <c>CODEPTR32</c> of a label of the body, or <see langword="null"/> for another name: the
  /// number of the label's section in the body's state machine, which <c>GOTO DWORD</c> and
  /// <c>GOSUB DWORD</c> go to. Code has no address in memory here, so the number is no address either.
  /// </summary>
  private PbValue? CodePointer(string full, IReadOnlyList<PbExpr> arguments, PbAt at) {
    if (!_codeFunctions.Contains(full))
      return null;
    if (arguments is not [PbName { Name: var label }])
      throw this.Unresolved(at, $"{full} takes a label");
    if (this._machine?.Labels.TryGetValue(label, out var id) != true)
      throw this.Unsupported(at, $"{full} of '{label}', which is no label of this procedure");
    var type = full.Length == "CODEPTR".Length ? PbType.Word : PbType.Dword;
    return new(new IrConst(type.Ir, id), type);
  }

  /// <summary><c>GOTO DWORD</c> and <c>GOSUB DWORD</c>: to the label of the body whose number the address is, error 5 for any other.</summary>
  private void JumpTo(PbJumpTo jump, PbMachine machine) {
    var address = this.Converted(this.Expression(jump.Address), PbType.Quad, jump.At);
    var here = machine.Here;
    here.AddRange(this.TakePending());
    var target = this._scope.Temporary(IrType.I64);
    here.Add(new IrAssign(target, address));
    var back = jump.GoSub ? machine.NewId() : -1;
    foreach (var id in machine.Labels.Values.Distinct().Order()) {
      IrStmt[] go = jump.GoSub ? [.. this.Push(back), .. machine.Goto(id)] : machine.Goto(id);
      here.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(target), new IrConst(IrType.I64, id)), new IrBlock(go), null));
    }

    here.Add(new IrExprStmt(this.CallHelper("PlyError", new PbValue(Int32(5), PbType.Long)).Expr));
    if (jump.GoSub)
      machine.Place(back);
  }

  /// <summary>A place in memory passed by reference: a temporary of its value, which is written back after the call.</summary>
  private IrExpr Copied(PbPlace place, List<IrStmt> after) {
    var temporary = this._scope.Temporary(place.Type.Ir);
    this._pending.Add(new IrAssign(temporary, place.Load()));
    after.Add(place.Store(new IrLocalRef(temporary)));
    return new IrRef(new IrLocalRef(temporary));
  }

}
