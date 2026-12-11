using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

// The harness of the CLR oracle (#867): it loads a fixture assembly, invokes one static method once per
// input image and prints one line per call, the output image in lower-case hexadecimal or
// `!raw <exception type>` when an exception escaped (the oracle maps the type to its trap class).
//
//   MsilHarness describe <assembly> <export>
//     prints the parameters and the result as image types: `<name> <in|inout> <type> ... -> <result>`,
//     a Span<T> inout, every other parameter in;
//     exit 3 with `unsupported <index> <type>` on standard error for a method it cannot invoke.
//   MsilHarness call <assembly> <export> <parameter>... -> <result>
//     a parameter is `<in|inout>:<image type>`; reads one hexadecimal input image per line of stdin.
//
// Exit 2 is a protocol error (bad arguments, an image that does not fit, a signature that does not fit
// the method), exit 3 an unsupported method. Only the method runs in the call; everything else is the
// harness. Values are the value images of the verification library: little-endian integers, IEEE bit
// patterns, `bool` as one byte, `seq<T>` as a u32 count and the elements, `opt<T>` as a presence byte.

internal static class Program {

  private static readonly Dictionary<Type, string> _scalars = new() {
    [typeof(bool)] = "bool", [typeof(char)] = "char16",
    [typeof(sbyte)] = "i8", [typeof(byte)] = "u8", [typeof(short)] = "i16", [typeof(ushort)] = "u16",
    [typeof(int)] = "i32", [typeof(uint)] = "u32", [typeof(long)] = "i64", [typeof(ulong)] = "u64",
    [typeof(nint)] = "i64", [typeof(nuint)] = "u64", [typeof(float)] = "f32", [typeof(double)] = "f64"
  };

  private sealed class ProtocolException(string message) : Exception(message);

  private sealed class UnsupportedException(string index, Type type) : Exception($"unsupported {index} {type.FullName ?? type.Name}");

  public static int Main(string[] args) {
    try {
      if (args.Length >= 3 && args[0] == "describe") {
        Console.Out.Write(Describe(Find(args[1], args[2])) + "\n");
        return 0;
      }

      if (args.Length >= 4 && args[0] == "call") {
        Call(Find(args[1], args[2]), args[3..]);
        return 0;
      }

      throw new ProtocolException("usage: MsilHarness describe <assembly> <export> | call <assembly> <export> <parameter>... -> <result>");
    } catch (UnsupportedException exception) {
      Console.Error.Write(exception.Message + "\n");
      return 3;
    } catch (ProtocolException exception) {
      Console.Error.Write(exception.Message + "\n");
      return 2;
    }
  }

  /// <summary>The method of an export <c>Namespace.Type::Method</c> or <c>Namespace.Type::Method(T1,T2)</c>.</summary>
  private static MethodInfo Find(string assemblyPath, string export) {
    var separator = export.IndexOf("::", StringComparison.Ordinal);
    if (separator <= 0)
      throw new ProtocolException($"the export '{export}' is not <type>::<method>");

    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
    var typeName = export[..separator];
    var type = assembly.GetType(typeName, false) ?? throw new ProtocolException($"the assembly has no type '{typeName}'");
    var member = export[(separator + 2)..];
    var open = member.IndexOf('(');
    var name = open < 0 ? member : member[..open];
    string[]? parameterTypes = open < 0 ? null : member[(open + 1)..].TrimEnd(')').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var candidates = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
      .Where(method => method.Name == name)
      .Where(method => parameterTypes is null || method.GetParameters().Select(parameter => parameter.ParameterType.FullName ?? parameter.ParameterType.Name).SequenceEqual(parameterTypes))
      .ToList();
    return candidates.Count switch {
      0 => throw new ProtocolException($"the type '{typeName}' has no method '{member}'"),
      1 => candidates[0],
      _ => throw new ProtocolException($"'{member}' is overloaded; name the parameter types: {name}(<type>,…)")
    };
  }

  /// <summary>The image type of a parameter type, or why the harness cannot pass it.</summary>
  private static string ImageType(Type type, string index) {
    if (type.IsByRef || type.IsPointer || type.ContainsGenericParameters)
      throw new UnsupportedException(index, type);
    if (_scalars.TryGetValue(type, out var scalar))
      return scalar;
    if (type.IsArray && type.GetArrayRank() == 1 && _scalars.TryGetValue(type.GetElementType()!, out var element))
      return $"seq<{element}>";
    if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Span<>) || type.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>))
        && _scalars.TryGetValue(type.GetGenericArguments()[0], out var spanned))
      return $"seq<{spanned}>";

    throw new UnsupportedException(index, type);
  }

  /// <summary>The method's parameters and result as image types, refusing what the harness cannot invoke.</summary>
  private static string Describe(MethodInfo method) {
    if (!method.IsStatic)
      throw new UnsupportedException("this", method.DeclaringType!);

    var parameters = method.GetParameters();
    if (method.ContainsGenericParameters) {
      var generic = parameters.FirstOrDefault(parameter => parameter.ParameterType.ContainsGenericParameters);
      throw generic is null ? new UnsupportedException("generic", method.GetGenericArguments()[0]) : new UnsupportedException(generic.Position.ToString(CultureInfo.InvariantCulture), generic.ParameterType);
    }

    var text = new StringBuilder();
    foreach (var parameter in parameters) {
      var type = parameter.ParameterType;
      var mode = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Span<>) ? "inout" : "in";
      text.Append(parameter.Name).Append(' ').Append(mode).Append(' ').Append(ImageType(type, parameter.Position.ToString(CultureInfo.InvariantCulture))).Append(' ');
    }
    text.Append("-> ").Append(method.ReturnType == typeof(void) ? "void" : ImageType(method.ReturnType, "result"));
    return text.ToString();
  }

  private sealed record Parameter(bool InOut, bool Optional, string Type);

  /// <summary>Invokes the method once per input line.</summary>
  private static void Call(MethodInfo method, string[] signature) {
    var described = Describe(method).Split(' ');
    var arrow = Array.IndexOf(signature, "->");
    if (arrow < 0 || arrow != signature.Length - 2)
      throw new ProtocolException("the signature must end in '-> <result>'");

    var parameters = signature[..arrow].Select(Parse).ToArray();
    var native = method.GetParameters();
    if (parameters.Length != native.Length)
      throw new ProtocolException($"the signature has {parameters.Length} parameter(s), the method {native.Length}");
    for (var index = 0; index < native.Length; ++index) {
      var expected = described[index * 3 + 2];
      if (parameters[index].Type != expected)
        throw new ProtocolException($"parameter {index} is {Spell(parameters[index])} in the signature, but the method takes {expected}");
      if (parameters[index].InOut && !parameters[index].Type.StartsWith("seq<", StringComparison.Ordinal))
        throw new ProtocolException($"parameter {index} is a scalar and cannot be inout");
      if (parameters[index].InOut && native[index].ParameterType.IsGenericType && native[index].ParameterType.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>))
        throw new ProtocolException($"parameter {index} is a read-only span and cannot be inout");
    }

    var result = signature[^1];
    if (result != described[^1])
      throw new ProtocolException($"the result is {result} in the signature, but the method returns {described[^1]}");

    var output = new StringBuilder();
    // One line per call; the empty line is the image of a call without arguments.
    while (Console.In.ReadLine() is { } line) {
      byte[] image;
      try {
        image = Convert.FromHexString(line);
      } catch (FormatException) {
        throw new ProtocolException($"'{line}' is not a hexadecimal image");
      }

      output.Append(Invoke(method, parameters, result, image)).Append('\n');
    }

    Console.Out.Write(output.ToString());
  }

  private static string Spell(Parameter parameter) => (parameter.InOut ? "inout " : "") + (parameter.Optional ? $"opt<{parameter.Type}>" : parameter.Type);

  private static Parameter Parse(string token) {
    var colon = token.IndexOf(':');
    if (colon < 0)
      throw new ProtocolException($"the parameter '{token}' is not <in|inout>:<type>");

    var mode = token[..colon];
    if (mode is not ("in" or "inout"))
      throw new ProtocolException($"the mode of '{token}' is neither in nor inout");

    var type = token[(colon + 1)..];
    var optional = type.StartsWith("opt<seq<", StringComparison.Ordinal) && type.EndsWith(">>", StringComparison.Ordinal);
    return new(mode == "inout", optional, optional ? type[4..^1] : type);
  }

  /// <summary>One call: decodes the arguments, invokes, encodes the result and the inout arrays.</summary>
  private static string Invoke(MethodInfo method, Parameter[] parameters, string result, byte[] image) {
    var reader = new Reader(image);
    var native = method.GetParameters();
    var arrays = new Array?[parameters.Length];
    var arguments = new object?[parameters.Length];
    for (var index = 0; index < parameters.Length; ++index) {
      var parameter = parameters[index];
      var type = native[index].ParameterType;
      if (parameter.Optional && reader.Byte() == 0) {
        if (type.IsGenericType)
          throw new ProtocolException($"parameter {index} is a span and cannot be absent");
        continue;
      }

      if (parameter.Type.StartsWith("seq<", StringComparison.Ordinal)) {
        var elementType = type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0];
        var array = reader.Array(elementType);
        arrays[index] = array;
        arguments[index] = type.IsArray ? array : null;
      } else {
        arguments[index] = reader.Scalar(type);
      }
    }

    if (!reader.AtEnd)
      throw new ProtocolException($"the input image has {reader.Remaining} byte(s) more than the signature takes");

    object? returned;
    try {
      returned = native.Any(parameter => parameter.ParameterType.IsGenericType)
        ? InvokeWithSpans(method, native, arguments, arrays)
        : method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, CultureInfo.InvariantCulture);
    } catch (Exception exception) {
      return "!raw " + (exception.GetType().FullName ?? exception.GetType().Name);
    }

    var writer = new MemoryStream();
    if (result != "void")
      Write(writer, returned!);
    for (var index = 0; index < parameters.Length; ++index) {
      if (!parameters[index].InOut)
        continue;
      if (parameters[index].Optional) {
        writer.WriteByte(arrays[index] is null ? (byte)0 : (byte)1);
        if (arrays[index] is null)
          continue;
      }

      WriteArray(writer, arrays[index]!);
    }

    return Convert.ToHexStringLower(writer.ToArray());
  }

  /// <summary>
  /// A method with span parameters cannot be invoked through reflection: a dynamic method takes the
  /// arguments with an array in place of each span, wraps the array in its span and calls the method.
  /// </summary>
  private static object? InvokeWithSpans(MethodInfo method, ParameterInfo[] native, object?[] arguments, Array?[] arrays) {
    var trampoline = new System.Reflection.Emit.DynamicMethod("Call", typeof(object), [typeof(object?[])], typeof(Program).Module, true);
    var il = trampoline.GetILGenerator();
    for (var index = 0; index < native.Length; ++index) {
      var type = native[index].ParameterType;
      il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
      il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4, index);
      il.Emit(System.Reflection.Emit.OpCodes.Ldelem_Ref);
      if (type.IsGenericType) {
        var array = type.GetGenericArguments()[0].MakeArrayType();
        il.Emit(System.Reflection.Emit.OpCodes.Castclass, array);
        il.Emit(System.Reflection.Emit.OpCodes.Newobj, type.GetConstructor([array])!);
      } else {
        il.Emit(System.Reflection.Emit.OpCodes.Unbox_Any, type);
      }
    }

    il.Emit(System.Reflection.Emit.OpCodes.Call, method);
    if (method.ReturnType == typeof(void))
      il.Emit(System.Reflection.Emit.OpCodes.Ldnull);
    else
      il.Emit(System.Reflection.Emit.OpCodes.Box, method.ReturnType);
    il.Emit(System.Reflection.Emit.OpCodes.Ret);
    var call = trampoline.CreateDelegate<Func<object?[], object?>>();
    return call([.. arguments.Select((argument, index) => native[index].ParameterType.IsGenericType ? arrays[index] : argument)]);
  }

  private static void Write(Stream stream, object value) {
    Span<byte> buffer = stackalloc byte[8];
    switch (value) {
      case bool flag: stream.WriteByte(flag ? (byte)1 : (byte)0); return;
      case byte number: stream.WriteByte(number); return;
      case sbyte number: stream.WriteByte(unchecked((byte)number)); return;
      case char number: BinaryPrimitives.WriteUInt16LittleEndian(buffer, number); stream.Write(buffer[..2]); return;
      case short number: BinaryPrimitives.WriteInt16LittleEndian(buffer, number); stream.Write(buffer[..2]); return;
      case ushort number: BinaryPrimitives.WriteUInt16LittleEndian(buffer, number); stream.Write(buffer[..2]); return;
      case int number: BinaryPrimitives.WriteInt32LittleEndian(buffer, number); stream.Write(buffer[..4]); return;
      case uint number: BinaryPrimitives.WriteUInt32LittleEndian(buffer, number); stream.Write(buffer[..4]); return;
      case long number: BinaryPrimitives.WriteInt64LittleEndian(buffer, number); stream.Write(buffer); return;
      case ulong number: BinaryPrimitives.WriteUInt64LittleEndian(buffer, number); stream.Write(buffer); return;
      case nint number: BinaryPrimitives.WriteInt64LittleEndian(buffer, number); stream.Write(buffer); return;
      case nuint number: BinaryPrimitives.WriteUInt64LittleEndian(buffer, number); stream.Write(buffer); return;
      case float number: BinaryPrimitives.WriteUInt32LittleEndian(buffer, BitConverter.SingleToUInt32Bits(number)); stream.Write(buffer[..4]); return;
      case double number: BinaryPrimitives.WriteUInt64LittleEndian(buffer, BitConverter.DoubleToUInt64Bits(number)); stream.Write(buffer); return;
      default: throw new ProtocolException($"the method returned a {value.GetType()}, which has no image");
    }
  }

  private static void WriteArray(Stream stream, Array array) {
    Span<byte> count = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(count, (uint)array.Length);
    stream.Write(count);
    foreach (var element in array)
      Write(stream, element!);
  }

  /// <summary>Reads the values of an input image in order.</summary>
  private sealed class Reader(byte[] image) {

    private int _position;

    public bool AtEnd => this._position == image.Length;

    public int Remaining => image.Length - this._position;

    private ReadOnlySpan<byte> Take(int count) {
      if (image.Length - this._position < count)
        throw new ProtocolException($"the input image ends {count - (image.Length - this._position)} byte(s) early");

      var span = image.AsSpan(this._position, count);
      this._position += count;
      return span;
    }

    public byte Byte() => this.Take(1)[0];

    public object Scalar(Type type) {
      if (type == typeof(bool)) {
        var value = this.Byte();
        return value <= 1 ? value == 1 : throw new ProtocolException($"{value:x2} is not a bool");
      }
      if (type == typeof(byte)) return this.Byte();
      if (type == typeof(sbyte)) return unchecked((sbyte)this.Byte());
      if (type == typeof(char)) return (char)BinaryPrimitives.ReadUInt16LittleEndian(this.Take(2));
      if (type == typeof(short)) return BinaryPrimitives.ReadInt16LittleEndian(this.Take(2));
      if (type == typeof(ushort)) return BinaryPrimitives.ReadUInt16LittleEndian(this.Take(2));
      if (type == typeof(int)) return BinaryPrimitives.ReadInt32LittleEndian(this.Take(4));
      if (type == typeof(uint)) return BinaryPrimitives.ReadUInt32LittleEndian(this.Take(4));
      if (type == typeof(long)) return BinaryPrimitives.ReadInt64LittleEndian(this.Take(8));
      if (type == typeof(ulong)) return BinaryPrimitives.ReadUInt64LittleEndian(this.Take(8));
      if (type == typeof(nint)) return (nint)BinaryPrimitives.ReadInt64LittleEndian(this.Take(8));
      if (type == typeof(nuint)) return (nuint)BinaryPrimitives.ReadUInt64LittleEndian(this.Take(8));
      if (type == typeof(float)) return BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(this.Take(4)));
      if (type == typeof(double)) return BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(this.Take(8)));
      throw new ProtocolException($"{type} has no image");
    }

    public Array Array(Type elementType) {
      var count = BinaryPrimitives.ReadUInt32LittleEndian(this.Take(4));
      if (count > (uint)this.Remaining)
        throw new ProtocolException($"a sequence of {count} elements does not fit the {this.Remaining} byte(s) left");

      var array = System.Array.CreateInstance(elementType, (int)count);
      for (var index = 0; index < count; ++index)
        array.SetValue(this.Scalar(elementType), index);
      return array;
    }

  }

}
