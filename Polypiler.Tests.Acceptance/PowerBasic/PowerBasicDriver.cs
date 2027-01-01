using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Polypiler.Core;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// Runs the calls of a translated module under the pinned PB-Compiler and DOSBox-X through the
/// PowerBASIC runner (#248): one program, the module followed by a main part that reads the argument
/// images of every call from <c>PLYIN.TXT</c>, one hex line per argument, pokes them into variables of
/// the parameter types, calls the procedure under <c>ON ERROR</c> and prints the bytes of the result and
/// of every array argument as hex - or the run-time error that stopped it. The images come back as the
/// outcome <see cref="PrototypeFixture.Outcome"/> shows.
/// </summary>
internal static class PowerBasicDriver {

  /// <summary>The file the argument images are read from.</summary>
  public const string InputFile = "PLYIN.TXT";

  /// <summary>The program that holds the module and the driver.</summary>
  public const string Program = "PLYMAIN.BAS";

  /// <summary>Whether the driver can carry a call: a public procedure of numbers, truth values, strings of single-byte characters and arrays of those.</summary>
  public static bool Crosses(IrModule module, PrototypeCall call, IReadOnlyDictionary<string, string> names) {
    var function = module.Functions.FirstOrDefault(candidate => candidate.Name == call.Method);
    return function is { IsPublic: true } && names.ContainsKey(call.Method)
      && function.Parameters.All(parameter => Simple(parameter.Type)) && (function.ReturnType == IrType.Void || Simple(function.ReturnType))
      && call.Arguments.All(argument => argument is not string text || text.All(character => character <= '\u00FF'));
  }

  private static bool Simple(IrType type) => StorageOf(type) is not null || (type.IsArray && type.Element is { } element && !element.IsArray && StorageOf(element) is not null);

  /// <summary>The PowerBASIC type and its size in bytes of a scalar IR type, as the backend keeps it (0 for a string): a <c>ulong</c> a <c>QWORD</c> where the dialect has one.</summary>
  internal static (string Type, int Size)? StorageOf(IrType type, bool qword = false) => type switch {
    { Kind: IrTypeKind.U64 } when qword => ("QWORD", 8),
    { Kind: IrTypeKind.Bool } => ("INTEGER", 2),
    { Kind: IrTypeKind.U8 } => ("BYTE", 1),
    { Kind: IrTypeKind.I8 or IrTypeKind.I16 } => ("INTEGER", 2),
    { Kind: IrTypeKind.U16 } => ("WORD", 2),
    { Kind: IrTypeKind.I32 } => ("LONG", 4),
    { Kind: IrTypeKind.U32 } => ("DWORD", 4),
    { Kind: IrTypeKind.I64 or IrTypeKind.U64 } => ("QUAD", 8),
    { Kind: IrTypeKind.F32 } => ("SINGLE", 4),
    { Kind: IrTypeKind.F64 } => ("DOUBLE", 8),
    { IsString: true } => ("STRING", 0),
    _ => null
  };

  /// <summary>The most procedures one driver program calls: PB-Compiler's DOS programs of more code than that do not start.</summary>
  public const int ProceduresPerProgram = 24;

  /// <summary>
  /// The outcome of every call, in order, in the form of <see cref="PrototypeFixture.Outcome"/>: one
  /// program per <see cref="ProceduresPerProgram"/> procedures the calls are for.
  /// </summary>
  /// <param name="runner">The runner.</param>
  /// <param name="files">The translated module.</param>
  /// <param name="module">The emitted module, which gives the types.</param>
  /// <param name="names">The PowerBASIC name of each function.</param>
  /// <param name="calls">The calls, each of which <see cref="Crosses"/>.</param>
  /// <param name="profile">The profile, which names the dialect.</param>
  /// <param name="passes">The target passes the files were written with, which a program cut to a batch is written with again; all by default.</param>
  public static IReadOnlyList<string> Outcomes(PowerBasicRunner runner, IReadOnlyList<GeneratedFile> files, IrModule module, IReadOnlyDictionary<string, string> names, IReadOnlyList<PrototypeCall> calls, string profile, TargetPassOptions? passes = null) {
    var functions = calls.Select(call => module.Functions.First(function => function.Name == call.Method)).ToList();
    var outcomes = new string[calls.Count];
    var pending = new Stack<IrFunction[]>(functions.Distinct().Chunk(ProceduresPerProgram).Reverse());
    var dialect = PowerBasicProfile.Parse(profile);
    while (pending.TryPop(out var batch)) {
      var indexes = Enumerable.Range(0, calls.Count).Where(index => batch.Contains(functions[index])).ToList();
      // The module cut to what the batch reaches, so that a program holds no procedure nothing calls:
      // PB-Compiler builds a standalone program into one 64 KiB segment, and a large module fills it.
      var pruned = Pruned(module, batch);
      var (batchFiles, batchNames) = pruned.Functions.Count == module.Functions.Count ? (files, names)
        : (PowerBasicEmitter.Emit(pruned, dialect, passes ?? TargetPassOptions.Default).Files, PowerBasicEmitter.FunctionNames(pruned, dialect));
      var lines = Run(runner, batchFiles, batch, batchNames, [.. indexes.Select(index => calls[index])], [.. indexes.Select(index => functions[index])], profile);
      if (lines is null) {
        // Too large a program to run: its procedures go into two programs.
        pending.Push(batch[(batch.Length / 2)..]);
        pending.Push(batch[..(batch.Length / 2)]);
        continue;
      }

      for (var position = 0; position < indexes.Count; ++position)
        outcomes[indexes[position]] = Decode(lines[position], functions[indexes[position]], calls[indexes[position]]);
    }

    return outcomes;
  }

  /// <summary>The functions nodes call or take as values (#3744).</summary>
  private static IEnumerable<string> Callees(IEnumerable<IrExpr> nodes)
    => nodes.Select(node => node switch { IrCall call => call.Function, IrFunctionRef reference => reference.Function, _ => null }).OfType<string>();

  /// <summary>The module with only the functions the procedures of a batch, the initializers of its globals and its initializer call, directly or not.</summary>
  internal static IrModule Pruned(IrModule module, IEnumerable<IrFunction> batch) {
    var byName = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var roots = batch.Select(function => function.Name)
      .Concat(module.Globals.Where(global => global.Initializer is not null).SelectMany(global => Callees(IrTree.Nodes(global.Initializer!))))
      .Concat(module.Initializer is { } initializer ? [initializer] : [])
      // The members of a class or an interface, which the module declares whether a procedure calls them or not.
      .Concat(module.Types.OfType<IrClassType>().SelectMany(type => type.Functions))
      .Concat(module.Types.OfType<IrInterfaceType>().SelectMany(type => type.Functions));
    var kept = new HashSet<string>(StringComparer.Ordinal);
    var pending = new Stack<string>(roots);
    while (pending.TryPop(out var name))
      if (byName.TryGetValue(name, out var function) && kept.Add(name))
        foreach (var callee in Callees(IrTree.Nodes(function.Body)))
          pending.Push(callee);

    return module with {
      Functions = [.. module.Functions.Where(function => kept.Contains(function.Name))],
      Implementations = [.. module.Implementations.Where(pair => kept.Contains(pair.Function))]
    };
  }

  /// <summary>
  /// The largest program the driver runs: PB-Compiler's executables above 64 KiB printed nothing or hung
  /// (Hawkynt/PB-Compiler#918), which it now refuses to build; one of 64,015 bytes still ran.
  /// </summary>
  public const int LargestProgram = 64_000;

  /// <summary>
  /// Builds and runs the program of the procedures of one batch: the lines it printed, one per call;
  /// <see langword="null"/> for a program of more than one procedure above <see cref="LargestProgram"/>.
  /// </summary>
  private static List<string>? Run(PowerBasicRunner runner, IReadOnlyList<GeneratedFile> files, IReadOnlyList<IrFunction> procedures, IReadOnlyDictionary<string, string> names, IReadOnlyList<PrototypeCall> calls, IReadOnlyList<IrFunction> functions, string profile) {
    var source = string.Join("\r\n", files.Select(file => file.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal)))
      + "\r\n" + DriverSource(procedures, names, PowerBasicProfile.Parse(profile).CarriesQword);
    var input = new StringBuilder();
    for (var index = 0; index < calls.Count; ++index) {
      input.Append((procedures.ToList().IndexOf(functions[index]) + 1).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
      for (var position = 0; position < functions[index].Parameters.Count; ++position)
        Argument(input, Convert.ToHexString(Image(functions[index].Parameters[position].Type, calls[index].Arguments[position])));
    }

    var program = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) {
      [Program] = Encoding.Latin1.GetBytes(source),
      [InputFile] = Encoding.ASCII.GetBytes(input.ToString())
    };
    var built = runner.Compile(new RunnerInput(program, "main", new CallSignature([], null), profile, TrustLevel.Trusted));
    if (built.Outcome != RunOutcome.Completed && procedures.Count > 1 && built.Diagnostics.Any(diagnostic => $"{diagnostic}: {diagnostic.Cause}".Contains("fit in the single near segment", StringComparison.Ordinal)))
      return null;
    if (built.Outcome != RunOutcome.Completed)
      throw new InvalidOperationException($"the driver did not build: {built.Outcome}\n{string.Join("\n", built.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}"))}\n{source}");
    if (procedures.Count > 1 && new FileInfo(Path.Combine(built.Directory, Path.ChangeExtension(Program, ".EXE"))).Length > LargestProgram)
      return null;

    var run = runner.Execute(built, []);
    var lines = Encoding.Latin1.GetString(run.Stdout.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r', ' ')).ToList();
    if (lines.Count != calls.Count)
      throw new InvalidOperationException($"the driver printed {lines.Count} lines for {calls.Count} calls ({run.Outcome}, exit {run.ExitCode}):\n{string.Join("\n", lines)}");

    return lines;
  }

  /// <summary>An argument as lines: the number of its bytes, then their hex digits in lines of at most <see cref="LineDigits"/>, because <c>LINE INPUT</c> reads at most 255 characters.</summary>
  private static void Argument(StringBuilder input, string hex) {
    input.Append((hex.Length / 2).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
    foreach (var chunk in hex.Chunk(LineDigits).Select(chunk => new string(chunk)))
      input.Append(chunk).Append("\r\n");
  }

  /// <summary>The most hex digits of a line of <see cref="InputFile"/>.</summary>
  private const int LineDigits = 200;

  /// <summary>
  /// The driver: one <c>SUB</c> per procedure that reads the arguments, calls and prints, and a main
  /// loop that reads the number of the procedure a call is for and calls its <c>SUB</c>; the error handler
  /// prints the error and resumes the loop. Every string is a local of a procedure: PB-Compiler does not
  /// free the old value of a shared string a procedure assigns, and a <c>LINE INPUT</c> leaks the old value
  /// of its variable unless that is empty. The work is in procedures because PB-Compiler's build time
  /// grows faster than the length of the main part, and the jump is a run of <c>IF</c> lines because
  /// PB-Compiler cannot lower a <c>SELECT CASE</c> after a label <c>RESUME</c> reaches.
  /// </summary>
  private static string DriverSource(IReadOnlyList<IrFunction> functions, IReadOnlyDictionary<string, string> names, bool qword) {
    var lines = new List<string> {
      "' The Polypiler test driver.",
      "DECLARE FUNCTION PlyBytes$()",
      "DECLARE FUNCTION PlyNext&()",
      "DECLARE FUNCTION PlyHex$(BYVAL n AS LONG)",
      "DIM plyCall AS LONG, plyE AS INTEGER"
    };
    var procedures = new List<string>();
    for (var index = 0; index < functions.Count; ++index) {
      var function = functions[index];
      var number = (index + 1).ToString(CultureInfo.InvariantCulture);
      lines.Insert(1, $"DECLARE SUB PlyF{number}()");
      var locals = new List<string> { "plyI AS LONG", "plyJ AS LONG", "plyK AS LONG", "plyN AS LONG", "plyLn AS STRING", "plyBuf AS STRING" };
      var body = new List<string>();
      var arguments = new List<string>();
      for (var position = 0; position < function.Parameters.Count; ++position) {
        var type = function.Parameters[position].Type;
        var variable = "plyA" + position.ToString(CultureInfo.InvariantCulture);
        if (type.IsArray) {
          // An array goes byte by byte from the lines into its elements: a string of it would take time quadratic in its length.
          var (element, size) = StorageOf(type.Element!, qword)!.Value;
          locals.Add($"{variable}() AS {element}");
          body.AddRange([
            "plyLn = \"\"",
            "LINE INPUT #1, plyLn",
            "plyN = VAL(plyLn)",
            $"REDIM {variable}(0 TO plyN \\ {size} - 1) AS {element}",
            "plyI = 0",
            "DO WHILE plyI < plyN",
            "  plyLn = \"\"",
            "  LINE INPUT #1, plyLn",
            "  FOR plyK = 1 TO LEN(plyLn) STEP 2",
            $"    plyJ = plyI \\ {size}",
            $"    DEF SEG = VARSEG({variable}(plyJ))",
            $"    POKE VARPTR({variable}(plyJ)) + plyI MOD {size}, VAL(\"&H\" + MID$(plyLn, plyK, 2))",
            "    DEF SEG",
            "    plyI = plyI + 1",
            "  NEXT plyK",
            "LOOP"
          ]);
          arguments.Add(variable + "()");
        } else if (type.IsString) {
          locals.Add($"{variable} AS STRING");
          body.Add($"{variable} = PlyBytes$");
          arguments.Add(variable);
        } else {
          locals.Add($"{variable} AS {StorageOf(type, qword)!.Value.Type}");
          // Cleared first: pb36 keeps a BYTE in a word whose high byte a POKE of the low one would leave as it was.
          body.AddRange([
            "plyBuf = PlyBytes$",
            $"{variable} = 0",
            $"DEF SEG = VARSEG({variable})",
            "FOR plyK = 0 TO LEN(plyBuf) - 1",
            $"  POKE VARPTR({variable}) + plyK, ASC(MID$(plyBuf, plyK + 1, 1))",
            "NEXT plyK",
            "DEF SEG"
          ]);
          arguments.Add(variable);
        }
      }

      var name = names[function.Name];
      var call = arguments.Count == 0 ? name : $"{name}({string.Join(", ", arguments)})";
      if (function.ReturnType == IrType.Void) {
        body.AddRange([$"CALL {call}", "PRINT \"R\";"]);
      } else if (function.ReturnType.IsArray) {
        // The SUB of a function that returns an array fills one more array parameter, given one element first.
        locals.Add($"plyR() AS {StorageOf(function.ReturnType.Element!, qword)!.Value.Type}");
        body.AddRange(["REDIM plyR(0 TO 0)", $"CALL {name}({string.Join(", ", arguments.Append("plyR()"))})", "PRINT \"R\";"]);
        Encode(body, function.ReturnType, "plyR");
      } else {
        locals.Add($"plyR AS {StorageOf(function.ReturnType, qword)!.Value.Type}");
        body.AddRange([$"plyR = {call}", "PRINT \"R\";"]);
        Encode(body, function.ReturnType, "plyR");
      }

      for (var position = 0; position < function.Parameters.Count; ++position)
        if (function.Parameters[position].Type.IsArray)
          Encode(body, function.Parameters[position].Type, "plyA" + position.ToString(CultureInfo.InvariantCulture));
      body.Add("PRINT");
      procedures.Add($"SUB PlyF{number}()");
      procedures.Add("  LOCAL " + string.Join(", ", locals));
      procedures.AddRange(body.Select(line => "  " + line));
      procedures.Add("END SUB");
    }

    procedures.AddRange([
      "FUNCTION PlyBytes$()",
      "  LOCAL plyI AS LONG, plyK AS LONG, plyLn AS STRING, plyN AS LONG, plyBuf AS STRING",
      "  plyLn = \"\"",
      "  LINE INPUT #1, plyLn",
      "  plyN = VAL(plyLn)",
      "  DO WHILE LEN(plyBuf) < plyN",
      "    plyLn = \"\"",
      "    LINE INPUT #1, plyLn",
      "    FOR plyK = 1 TO LEN(plyLn) STEP 2",
      "      plyBuf = plyBuf + CHR$(VAL(\"&H\" + MID$(plyLn, plyK, 2)))",
      "    NEXT plyK",
      "  LOOP",
      "  PlyBytes$ = plyBuf",
      "END FUNCTION",
      "FUNCTION PlyNext&()",
      "  LOCAL plyLn AS STRING",
      "  plyLn = \"\"",
      "  LINE INPUT #1, plyLn",
      "  PlyNext& = VAL(plyLn)",
      "END FUNCTION",
      "FUNCTION PlyHex$(BYVAL n AS LONG)",
      "  PlyHex$ = LCASE$(RIGHT$(\"0\" + HEX$(n), 2))",
      "END FUNCTION"
    ]);
    lines.AddRange(procedures);
    lines.AddRange([
      $"OPEN \"{InputFile}\" FOR INPUT AS #1",
      "ON ERROR GOTO PlyTrap",
      "PlyLoop:",
      "IF EOF(1) THEN GOTO PlyDone",
      "plyCall = PlyNext&"
    ]);
    for (var index = 0; index < functions.Count; ++index)
      lines.Add($"IF plyCall = {(index + 1).ToString(CultureInfo.InvariantCulture)} THEN CALL PlyF{(index + 1).ToString(CultureInfo.InvariantCulture)}");
    lines.AddRange([
      "GOTO PlyLoop",
      "PlyDone:",
      "CLOSE #1",
      "END",
      "PlyTrap:",
      "plyE = ERR",
      "PRINT \"T \" + LTRIM$(STR$(plyE))",
      "RESUME PlyLoop"
    ]);
    return string.Join("\r\n", lines) + "\r\n";
  }

  /// <summary>Prints a space, the bytes of a value as hex and a full stop, without ending the line.</summary>
  private static void Encode(List<string> body, IrType type, string variable) {
    body.Add("PRINT \" \";");
    if (type.IsArray) {
      var size = StorageOf(type.Element!)!.Value.Size;
      body.AddRange([
        $"FOR plyI = LBOUND({variable}) TO UBOUND({variable})",
        $"  DEF SEG = VARSEG({variable}(plyI))",
        $"  FOR plyK = 0 TO {size - 1}",
        $"    plyN = PEEK(VARPTR({variable}(plyI)) + plyK)",
        "    PRINT PlyHex$(plyN);",
        "  NEXT plyK",
        "  DEF SEG",
        "NEXT plyI",
        "PRINT \".\";"
      ]);
      return;
    }

    if (type.IsString) {
      body.AddRange([$"FOR plyK = 1 TO LEN({variable})", $"  PRINT PlyHex$(ASC(MID$({variable}, plyK, 1)));", "NEXT plyK", "PRINT \".\";"]);
      return;
    }

    body.AddRange([
      $"DEF SEG = VARSEG({variable})",
      $"FOR plyK = 0 TO {StorageOf(type)!.Value.Size - 1}",
      $"  plyN = PEEK(VARPTR({variable}) + plyK)",
      "  PRINT PlyHex$(plyN);",
      "NEXT plyK",
      "DEF SEG",
      "PRINT \".\";"
    ]);
  }

  /// <summary>The bytes of an argument as a value of its parameter type keeps them, little-endian; the characters of a string.</summary>
  internal static byte[] Image(IrType type, object argument) {
    if (type.IsArray)
      return [.. ((Array)argument).Cast<object>().SelectMany(element => Image(type.Element!, element))];
    if (type.IsString)
      return Encoding.Latin1.GetBytes((string)argument);

    return type.Kind switch {
      IrTypeKind.Bool => BitConverter.GetBytes((short)((bool)argument ? -1 : 0)),
      IrTypeKind.U8 => [Convert.ToByte(argument, CultureInfo.InvariantCulture)],
      IrTypeKind.I8 or IrTypeKind.I16 => BitConverter.GetBytes(Convert.ToInt16(argument, CultureInfo.InvariantCulture)),
      IrTypeKind.U16 => BitConverter.GetBytes(argument is char unit ? unit : Convert.ToUInt16(argument, CultureInfo.InvariantCulture)),
      IrTypeKind.I32 => BitConverter.GetBytes(Convert.ToInt32(argument, CultureInfo.InvariantCulture)),
      IrTypeKind.U32 => BitConverter.GetBytes(Convert.ToUInt32(argument, CultureInfo.InvariantCulture)),
      IrTypeKind.I64 => BitConverter.GetBytes(Convert.ToInt64(argument, CultureInfo.InvariantCulture)),
      IrTypeKind.U64 => BitConverter.GetBytes(Convert.ToUInt64(argument, CultureInfo.InvariantCulture)),
      IrTypeKind.F32 => BitConverter.GetBytes(Convert.ToSingle(argument, CultureInfo.InvariantCulture)),
      IrTypeKind.F64 => BitConverter.GetBytes(Convert.ToDouble(argument, CultureInfo.InvariantCulture)),
      _ => throw new ArgumentException($"no image of type '{type}'", nameof(type))
    };
  }

  /// <summary>A printed line as an outcome: the trap of a run-time error, or the result and the arrays.</summary>
  private static string Decode(string line, IrFunction function, PrototypeCall call) {
    if (line.StartsWith("T ", StringComparison.Ordinal)) {
      var error = int.Parse(line[2..], CultureInfo.InvariantCulture);
      var trap = PowerBasicEmitter.ErrorNumbers.FirstOrDefault(pair => pair.Value == error);
      return trap.Value == error ? PrototypeFixture.Trap(trap.Key) : $"error {error}";
    }

    var parts = line.Split(' ').Skip(1).Select(part => part.TrimEnd('.')).ToList();
    var index = 0;
    object? result = null;
    if (function.ReturnType != IrType.Void)
      result = Value(function.ReturnType, Convert.FromHexString(parts[index++]), call.Returns);

    var arrays = new List<object>();
    for (var position = 0; position < function.Parameters.Count; ++position)
      if (function.Parameters[position].Type.IsArray)
        arrays.Add(Value(function.Parameters[position].Type, Convert.FromHexString(parts[index++]), call.Arguments[position].GetType())!);
    return PrototypeFixture.Outcome(result, arrays);
  }

  /// <summary>A value of a type from its bytes, as the .NET type the oracle shows when one is known.</summary>
  private static object? Value(IrType type, byte[] bytes, Type? shown) {
    if (type.IsString)
      return Encoding.Latin1.GetString(bytes);
    if (type.IsArray) {
      var size = StorageOf(type.Element!)!.Value.Size;
      var element = shown?.GetElementType();
      var values = Enumerable.Range(0, bytes.Length / size).Select(index => Value(type.Element!, bytes[(index * size)..((index + 1) * size)], element)).ToArray();
      // An empty array shows the .NET type of its elements too, the one a value of them has.
      var array = Array.CreateInstance(element ?? Value(type.Element!, new byte[size], null)!.GetType(), values.Length);
      for (var index = 0; index < values.Length; ++index)
        array.SetValue(values[index], index);
      return array;
    }

    object value = type.Kind switch {
      IrTypeKind.Bool => BitConverter.ToInt16(bytes) != 0,
      IrTypeKind.U8 => bytes[0],
      IrTypeKind.I8 => (sbyte)BitConverter.ToInt16(bytes),
      IrTypeKind.I16 => BitConverter.ToInt16(bytes),
      IrTypeKind.U16 => BitConverter.ToUInt16(bytes),
      IrTypeKind.I32 => BitConverter.ToInt32(bytes),
      IrTypeKind.U32 => BitConverter.ToUInt32(bytes),
      IrTypeKind.I64 => BitConverter.ToInt64(bytes),
      IrTypeKind.U64 => BitConverter.ToUInt64(bytes),
      IrTypeKind.F32 => BitConverter.ToSingle(bytes),
      IrTypeKind.F64 => BitConverter.ToDouble(bytes),
      _ => throw new ArgumentException($"no value of type '{type}'", nameof(type))
    };
    return shown == typeof(char) && value is ushort unit ? (char)unit : value;
  }

}
