using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// A DIR function as bytes, and back, in the manner of <see cref="IrModuleFormat"/>: a magic, a version
/// that a reader of another version refuses, the content, and a SHA-256 of the content that refuses
/// damaged bytes instead of reading them as another function.
/// <para>
/// The bytes keep the function exactly: every value with its number, kind, type and name, every block
/// with its name, parameters, instructions and terminator as written, and every alias that
/// <see cref="DirFunction.ReplaceUses"/> recorded, so that a function read back prints as the one written
/// and numbers its values and blocks as it did. Types are written by their names (<see cref="DirSyntax.TypeName"/>).
/// </para>
/// </summary>
public static class DirFormat {

  /// <summary>The version of the layout; bytes of another version are refused.</summary>
  public const int Version = 3;

  private static readonly byte[] _magic = "PLYDIRFN"u8.ToArray();

  private const int HashSize = 32;

  private enum OperationTag : byte {
    Binary, Unary, Convert, Intrinsic, Call, LoadElement, StoreElement, Host, ArrayLength, NewArray
  }

  private enum TerminatorTag : byte {
    None, Jump, Branch, Switch, IndirectJump, Return, Trap
  }

  /// <summary>Writes a function as bytes.</summary>
  /// <param name="function">The function; every type has a text form (<see cref="DirSyntax.IsWritable"/>).</param>
  /// <returns>The bytes, which <see cref="Read"/> turns back into the same function.</returns>
  /// <exception cref="ArgumentException">A type or an operation has no form in DIR.</exception>
  public static byte[] Write(DirFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    using var content = new MemoryStream();
    using (var writer = new BinaryWriter(content, Encoding.UTF8, leaveOpen: true))
      WriteContent(writer, function);

    var body = content.ToArray();
    using var output = new MemoryStream();
    output.Write(_magic);
    Span<byte> version = stackalloc byte[sizeof(int)];
    BinaryPrimitives.WriteInt32LittleEndian(version, Version);
    output.Write(version);
    output.Write(body);
    output.Write(SHA256.HashData(body));
    return output.ToArray();
  }

  /// <summary>Reads a function that <see cref="Write"/> wrote.</summary>
  /// <param name="bytes">The bytes.</param>
  /// <returns>The function.</returns>
  /// <exception cref="InvalidDataException">The bytes are no DIR function, of another version, or damaged.</exception>
  public static DirFunction Read(ReadOnlySpan<byte> bytes) {
    var header = _magic.Length + sizeof(int);
    if (bytes.Length < header + HashSize || !bytes[.._magic.Length].SequenceEqual(_magic))
      throw new InvalidDataException("The bytes are no DIR function.");

    var version = BinaryPrimitives.ReadInt32LittleEndian(bytes[_magic.Length..header]);
    if (version != Version)
      throw new InvalidDataException($"The DIR function has version {version}; this build reads version {Version}.");

    var body = bytes[header..^HashSize];
    if (!SHA256.HashData(body).AsSpan().SequenceEqual(bytes[^HashSize..]))
      throw new InvalidDataException("The DIR function is damaged: its hash does not match its content.");

    using var reader = new BinaryReader(new MemoryStream(body.ToArray()), Encoding.UTF8);
    try {
      var function = ReadContent(reader);
      if (reader.BaseStream.Position != reader.BaseStream.Length)
        throw new InvalidDataException("The DIR function has bytes after its end.");
      return function;
    } catch (Exception exception) when (exception is EndOfStreamException or ArgumentException or InvalidOperationException) {
      throw new InvalidDataException("The DIR function is not valid: " + exception.Message, exception);
    }
  }

  private static void WriteContent(BinaryWriter writer, DirFunction function) {
    writer.Write(function.Name);
    writer.Write(DirSyntax.TypeName(function.ReturnType));

    var blocks = function.Blocks;
    writer.Write(blocks.Count);
    foreach (var block in blocks)
      WriteName(writer, function.NameOf(block));

    writer.Write(function.ValueCount);
    for (var index = 0; index < function.ValueCount; ++index) {
      var value = new DirValue(index);
      var kind = function.KindOf(value);
      writer.Write((byte)kind);
      writer.Write(DirSyntax.TypeName(function.TypeOf(value)));
      switch (kind) {
        case DirValueKind.Constant:
          writer.Write(function.ConstantBits(value));
          break;
        case DirValueKind.Parameter:
          WriteName(writer, function.NameOf(value));
          writer.Write(function.BlockOf(value)?.Index ?? -1);
          break;
        default:
          WriteName(writer, function.NameOf(value));
          writer.Write(function.BlockOf(value)?.Index ?? -1);
          WriteOperation(writer, function.InstructionOf(value).Operation);
          WriteValues(writer, function.RawArguments(value));
          break;
      }
    }

    foreach (var block in blocks)
      WriteTerminator(writer, function.RawTerminator(block));

    for (var index = 0; index < function.ValueCount; ++index)
      writer.Write(function.AliasOf(new DirValue(index))?.Index ?? -1);
  }

  private static DirFunction ReadContent(BinaryReader reader) {
    var name = reader.ReadString();
    var returnType = ReadType(reader);
    var blockCount = Count(reader);
    if (blockCount == 0)
      throw new InvalidDataException("The DIR function has no entry block.");
    var function = new DirFunction(name, returnType, ReadName(reader));
    for (var b = 1; b < blockCount; ++b)
      function.AddBlock(ReadName(reader));

    var valueCount = Count(reader);
    var arguments = new List<(DirValue Value, IReadOnlyList<DirValue> Arguments)>();
    for (var index = 0; index < valueCount; ++index) {
      var kind = (DirValueKind)reader.ReadByte();
      var type = ReadType(reader);
      DirValue value;
      switch (kind) {
        case DirValueKind.Constant:
          value = function.Constant(type, reader.ReadInt64());
          break;
        case DirValueKind.Parameter: {
          var parameterName = ReadName(reader);
          var block = reader.ReadInt32();
          value = block >= 0 ? function.AddParameter(new DirBlock(block), type, parameterName) : function.AddDetachedParameter(type, parameterName);
          break;
        }
        case DirValueKind.Instruction: {
          var instructionName = ReadName(reader);
          var block = reader.ReadInt32();
          var operation = ReadOperation(reader);
          value = block >= 0 ? function.Append(new DirBlock(block), operation, type, [], instructionName) : function.AddDetachedInstruction(operation, type, instructionName);
          arguments.Add((value, ReadValues(reader)));
          break;
        }
        default:
          throw new InvalidDataException($"The DIR function has a value of unknown kind {(int)kind}.");
      }
      if (value.Index != index)
        throw new InvalidDataException($"The DIR function defines value {index} twice.");
    }

    foreach (var (value, values) in arguments)
      function.SetArguments(value, values);

    for (var b = 0; b < blockCount; ++b)
      if (ReadTerminator(reader) is { } terminator)
        function.SetTerminator(new DirBlock(b), terminator);

    for (var index = 0; index < valueCount; ++index)
      if (reader.ReadInt32() is >= 0 and var alias)
        function.SetAlias(new DirValue(index), new DirValue(alias));

    for (var index = 0; index < valueCount; ++index)
      if (!IsAcyclic(function, new DirValue(index), valueCount))
        throw new InvalidDataException($"The aliases of the DIR function form a cycle through value {index}.");
    return function;
  }

  private static bool IsAcyclic(DirFunction function, DirValue value, int limit) {
    for (var steps = 0; steps <= limit; ++steps) {
      if (function.AliasOf(value) is not { } next)
        return true;
      value = next;
    }
    return false;
  }

  private static void WriteOperation(BinaryWriter writer, DirOperation operation) {
    switch (operation) {
      case DirBinary binary:
        writer.Write((byte)OperationTag.Binary);
        writer.Write((int)binary.Op);
        break;
      case DirUnary unary:
        writer.Write((byte)OperationTag.Unary);
        writer.Write((int)unary.Op);
        break;
      case DirConvert convert:
        writer.Write((byte)OperationTag.Convert);
        writer.Write((int)convert.Mode);
        break;
      case DirIntrinsic intrinsic:
        writer.Write((byte)OperationTag.Intrinsic);
        writer.Write((int)intrinsic.Op);
        break;
      case DirCall call:
        writer.Write((byte)OperationTag.Call);
        writer.Write(call.Callee);
        break;
      case DirLoadElement:
        writer.Write((byte)OperationTag.LoadElement);
        break;
      case DirStoreElement:
        writer.Write((byte)OperationTag.StoreElement);
        break;
      case DirArrayLength:
        writer.Write((byte)OperationTag.ArrayLength);
        break;
      case DirNewArray:
        writer.Write((byte)OperationTag.NewArray);
        break;
      default:
        writer.Write((byte)OperationTag.Host);
        writer.Write((int)((DirHost)operation).Op);
        break;
    }
  }

  private static DirOperation ReadOperation(BinaryReader reader) => (OperationTag)reader.ReadByte() switch {
    OperationTag.Binary => new DirBinary(Defined<IrBinaryOp>(reader.ReadInt32())),
    OperationTag.Unary => new DirUnary(Defined<IrUnaryOp>(reader.ReadInt32())),
    OperationTag.Convert => new DirConvert(Defined<IrConversion>(reader.ReadInt32())),
    OperationTag.Intrinsic => new DirIntrinsic(Defined<IrIntrinsicOp>(reader.ReadInt32())),
    OperationTag.Call => new DirCall(reader.ReadString()),
    OperationTag.LoadElement => DirLoadElement.Instance,
    OperationTag.StoreElement => DirStoreElement.Instance,
    OperationTag.Host => new DirHost(Defined<IrHostOp>(reader.ReadInt32())),
    OperationTag.ArrayLength => DirArrayLength.Instance,
    OperationTag.NewArray => DirNewArray.Instance,
    var tag => throw new InvalidDataException($"The DIR function has an operation of unknown kind {(int)tag}.")
  };

  private static void WriteTerminator(BinaryWriter writer, DirTerminator? terminator) {
    switch (terminator) {
      case null:
        writer.Write((byte)TerminatorTag.None);
        break;
      case DirJump jump:
        writer.Write((byte)TerminatorTag.Jump);
        WriteEdge(writer, jump.Target);
        break;
      case DirBranch branch:
        writer.Write((byte)TerminatorTag.Branch);
        writer.Write(branch.Condition.Index);
        WriteEdge(writer, branch.Then);
        WriteEdge(writer, branch.Else);
        break;
      case DirSwitch @switch:
        writer.Write((byte)TerminatorTag.Switch);
        writer.Write(@switch.Value.Index);
        writer.Write(@switch.Cases.Count);
        foreach (var @case in @switch.Cases) {
          writer.Write(@case.Label);
          WriteEdge(writer, @case.Edge);
        }
        WriteEdge(writer, @switch.Default);
        break;
      case DirIndirectJump indirect:
        writer.Write((byte)TerminatorTag.IndirectJump);
        writer.Write(indirect.Target.Index);
        writer.Write(indirect.Targets is null ? -1 : indirect.Targets.Count);
        foreach (var edge in indirect.Edges)
          WriteEdge(writer, edge);
        break;
      case DirReturn @return:
        writer.Write((byte)TerminatorTag.Return);
        writer.Write(@return.Value?.Index ?? -1);
        break;
      default:
        writer.Write((byte)TerminatorTag.Trap);
        break;
    }
  }

  private static DirTerminator? ReadTerminator(BinaryReader reader) {
    switch ((TerminatorTag)reader.ReadByte()) {
      case TerminatorTag.None:
        return null;
      case TerminatorTag.Jump:
        return new DirJump(ReadEdge(reader));
      case TerminatorTag.Branch:
        return new DirBranch(new DirValue(reader.ReadInt32()), ReadEdge(reader), ReadEdge(reader));
      case TerminatorTag.Switch: {
        var value = new DirValue(reader.ReadInt32());
        var cases = new DirSwitchCase[Count(reader)];
        for (var c = 0; c < cases.Length; ++c)
          cases[c] = new DirSwitchCase(reader.ReadInt64(), ReadEdge(reader));
        return new DirSwitch(value, cases, ReadEdge(reader));
      }
      case TerminatorTag.IndirectJump: {
        var target = new DirValue(reader.ReadInt32());
        var count = reader.ReadInt32();
        if (count < 0)
          return new DirIndirectJump(target, null);
        var edges = new DirEdge[count];
        for (var e = 0; e < count; ++e)
          edges[e] = ReadEdge(reader);
        return new DirIndirectJump(target, edges);
      }
      case TerminatorTag.Return:
        return new DirReturn(reader.ReadInt32() is >= 0 and var returned ? new DirValue(returned) : null);
      case TerminatorTag.Trap:
        return DirTrap.Instance;
      case var tag:
        throw new InvalidDataException($"The DIR function has a terminator of unknown kind {(int)tag}.");
    }
  }

  private static void WriteEdge(BinaryWriter writer, DirEdge edge) {
    writer.Write(edge.Target.Index);
    WriteValues(writer, edge.Arguments);
  }

  private static DirEdge ReadEdge(BinaryReader reader) => new(new DirBlock(reader.ReadInt32()), ReadValues(reader));

  private static void WriteValues(BinaryWriter writer, IReadOnlyList<DirValue> values) {
    writer.Write(values.Count);
    foreach (var value in values)
      writer.Write(value.Index);
  }

  private static DirValue[] ReadValues(BinaryReader reader) {
    var values = new DirValue[Count(reader)];
    for (var i = 0; i < values.Length; ++i)
      values[i] = new DirValue(reader.ReadInt32());
    return values;
  }

  private static void WriteName(BinaryWriter writer, string? name) {
    writer.Write(name is not null);
    if (name is not null)
      writer.Write(name);
  }

  private static string? ReadName(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

  private static IrType ReadType(BinaryReader reader) {
    var name = reader.ReadString();
    return DirSyntax.ParseType(name) ?? throw new InvalidDataException($"'{name}' is not a DIR type.");
  }

  private static int Count(BinaryReader reader) {
    var count = reader.ReadInt32();
    return count >= 0 && count <= reader.BaseStream.Length - reader.BaseStream.Position ? count : throw new InvalidDataException($"The DIR function has a count of {count}, more than its bytes hold.");
  }

  private static T Defined<T>(int value) where T : struct, Enum
    => Enum.IsDefined(typeof(T), value) ? (T)(object)value : throw new InvalidDataException($"{value} is not a {typeof(T).Name}.");

}
