using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The scenarios of <c>tests/fixtures/ir/host/files.json</c> (#1760) as modules of the IR, and what CPython
/// did with them (<c>golden/files.golden.json</c>). A module's <c>Run</c> takes each step in a try and
/// writes a line of its outcome to standard output: <c>-</c> for none, <c>true</c> or <c>false</c>,
/// <c>s:</c> and the UTF-16 code units of a string read in hex, <c>b:</c> and the bytes read in hex,
/// <c>l:</c> and the names of a directory, each in hex, joined by commas, <c>n:</c> and the size of a file,
/// <c>!</c> and the kind and path of an <see cref="IrExceptionClass.IoError"/>, and <c>!closed</c> and
/// <c>!unsupported</c> for the two traps.
/// </summary>
internal static class HostFilesScenarios {

  /// <summary>The folder of the fixture.</summary>
  public static string Folder { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "ir", "host");

  private static readonly Lazy<JsonElement> _scenarios = new(() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "files.json"))).RootElement.GetProperty("scenarios"));

  private static readonly Lazy<JsonElement> _golden = new(() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "golden", "files.golden.json"))).RootElement);

  /// <summary>The names of the scenarios, in their order.</summary>
  public static IEnumerable<string> Names => _scenarios.Value.EnumerateArray().Select(scenario => scenario.GetProperty("name").GetString()!);

  /// <summary>What CPython wrote, as the lines of a module's output, and the files it left, each with its bytes in hex, on a host.</summary>
  /// <param name="name">The scenario.</param>
  /// <param name="host">The host, <c>linux</c> or <c>windows</c>.</param>
  /// <param name="ofUtf8">Whether the steps are left out whose text has no form where a string is UTF-8 (<see cref="HasHalfAPair"/>), which leave no file changed.</param>
  /// <returns>The output and the files.</returns>
  public static (string Output, IReadOnlyDictionary<string, string> Files) Expected(string name, string host, bool ofUtf8 = false) {
    var recorded = _golden.Value.GetProperty("hosts").GetProperty(host).GetProperty(name);
    var lines = recorded.GetProperty("steps").EnumerateArray().Zip(Scenario(name).GetProperty("steps").EnumerateArray()).Where(pair => !ofUtf8 || !HasHalfAPair(pair.Second)).Select(pair => Line(pair.First));
    var files = recorded.GetProperty("files").EnumerateObject().ToDictionary(file => file.Name, file => file.Value.GetString()!, StringComparer.Ordinal);
    return (string.Concat(lines.Select(line => line + "\n")), files);
  }

  /// <summary>The line of the output of a step CPython recorded.</summary>
  private static string Line(JsonElement step) {
    if (step.TryGetProperty("error", out var error))
      return error.GetString() switch {
        "closed" => "!closed",
        "unsupported" => "!unsupported",
        var kind => $"!{(int)Enum.Parse<IrIoErrorKind>(kind!)}:{(step.TryGetProperty("path", out var path) ? path.GetString() : "")}"
      };

    var value = step.GetProperty("value");
    return value.ValueKind switch {
      JsonValueKind.Null => "-",
      JsonValueKind.True => "true",
      JsonValueKind.False => "false",
      JsonValueKind.String => "s:" + Units(value.GetString()!),
      _ when value.TryGetProperty("names", out var names) => "l:" + string.Join(",", names.EnumerateArray().Select(name => Units(name.GetString()!))),
      _ when value.TryGetProperty("size", out var size) => "n:" + size.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
      _ => "b:" + value.GetProperty("bytes").GetString()
    };
  }

  /// <summary>The UTF-16 code units of a text in hex, 4 digits each.</summary>
  private static string Units(string text) => string.Concat(text.Select(unit => ((int)unit).ToString("x4")));

  /// <summary>The hex of each name of a list, joined by commas, as a function of the module.</summary>
  private static IrFunction NamesFunction() {
    var names = new IrLocal("names", IrType.List(IrType.String));
    var index = new IrLocal("index", IrType.I32);
    var joined = new IrLocal("joined", IrType.String);
    var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(names)]);
    var name = new IrCollection(IrCollectionOp.ListGet, IrType.String, [new IrLocalRef(names), new IrLocalRef(index)]);
    return new IrFunction("Names", false, IrType.String, [names], [index, joined], new IrBlock([
      new IrDeclare(joined, S("")),
      new IrDeclare(index, I(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), count), new IrBlock([
        new IrAssign(joined, Concat(new IrLocalRef(joined), new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(index), I(0)), S(""), S(",")), new IrCall("Hex", IrType.String, [name]))),
        new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), I(1)))
      ])),
      new IrReturn(new IrLocalRef(joined))
    ]));
  }

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrStrConst S(string text) => new(text);

  private static IrExpr Concat(params IrExpr[] parts) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts);

  private static IrStmt Out(IrExpr text) => new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, text));

  /// <summary>The hex of each element of a string's code units or of bytes, 4 or 2 digits each, as a function of the module.</summary>
  private static IrFunction Hex(string name, IrType type, int digits) {
    var value = new IrLocal("value", type);
    var index = new IrLocal("index", IrType.I32);
    var hex = new IrLocal("hex", IrType.String);
    IrExpr length = type == IrType.String ? new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrLocalRef(value)]) : new IrArrayLength(new IrLocalRef(value));
    IrExpr element = type == IrType.String
      ? new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [new IrLocalRef(value), new IrLocalRef(index)])
      : new IrArrayLoad(new IrLocalRef(value), new IrLocalRef(index));
    var digit = new IrIntrinsic(IrIntrinsicOp.FormatRadix, IrType.String, [new IrConvert(IrType.I32, element), I(16), I(digits), new IrConst(IrType.Bool, 0), I(0)]);
    return new IrFunction(name, false, IrType.String, [value], [index, hex], new IrBlock([
      new IrDeclare(hex, S("")),
      new IrDeclare(index, I(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), length), new IrBlock([
        new IrAssign(hex, Concat(new IrLocalRef(hex), digit)),
        new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), I(1)))
      ])),
      new IrReturn(new IrLocalRef(hex))
    ]));
  }

  /// <summary>The module of a scenario: <c>Run</c> takes its steps, each in a try that writes its outcome.</summary>
  /// <param name="name">The scenario.</param>
  /// <param name="ofUtf8">Whether the steps are left out whose text has no form where a string is UTF-8 (<see cref="HasHalfAPair"/>).</param>
  /// <returns>The module.</returns>
  public static IrModule Module(string name, bool ofUtf8 = false) => Module(Scenario(name), ofUtf8);

  private static JsonElement Scenario(string name) => _scenarios.Value.EnumerateArray().Single(candidate => candidate.GetProperty("name").GetString() == name);

  /// <summary>Whether a step writes half of a surrogate pair, which only a text given by its code units does.</summary>
  private static bool HasHalfAPair(JsonElement step) => step.TryGetProperty("units", out _);

  /// <summary>The module of the steps of a scenario of the fixture's form.</summary>
  /// <param name="scenario">The scenario, an object with its <c>steps</c>.</param>
  /// <param name="ofUtf8">Whether the steps are left out whose text has no form where a string is UTF-8.</param>
  /// <returns>The module.</returns>
  public static IrModule Module(JsonElement scenario, bool ofUtf8 = false) {
    var files = new Dictionary<string, IrLocal>(StringComparer.Ordinal);
    var error = new IrLocal("error", IrType.Object(IrExceptionClass.IoError));
    var body = new List<IrStmt>();
    foreach (var step in scenario.GetProperty("steps").EnumerateArray().Where(step => !ofUtf8 || !HasHalfAPair(step)))
      body.Add(Attempt(Step(step, files)));

    var locals = files.Values.Append(error).ToArray();
    return new IrModule("HostFiles", [
      Hex("Hex", IrType.String, 4),
      Hex("HexBytes", IrHostFiles.Bytes, 2),
      NamesFunction(),
      new IrFunction("Run", true, IrType.Void, [], locals, new IrBlock([
        .. files.Values.Select(file => new IrDeclare(file, new IrNull(file.Type))),
        .. body,
        new IrReturn(null)
      ]))
    ], []);

    IrStmt Attempt(IrStmt step) => new IrTry(new IrBlock([step]), [
      new IrCatch(IrExceptionClass.IoError, error, null, new IrBlock([Out(Concat(
        S("!"),
        new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrFieldLoad(new IrLocalRef(error), IrExceptionClass.Kind)]),
        S(":"),
        new IrConditional(new IrIsNull(new IrFieldLoad(new IrLocalRef(error), IrExceptionClass.Path)), S(""), new IrFieldLoad(new IrLocalRef(error), IrExceptionClass.Path)),
        S("\n")))])),
      new IrCatch(IrExceptionClass.InvalidOperationException, null, null, new IrBlock([Out(S("!closed\n"))])),
      new IrCatch(IrExceptionClass.NotSupportedException, null, null, new IrBlock([Out(S("!unsupported\n"))]))
    ], null);
  }

  /// <summary>A step and the write of its outcome.</summary>
  private static IrStmt Step(JsonElement step, Dictionary<string, IrLocal> files) {
    IrExpr Path() => S(step.GetProperty("path").GetString()!);
    IrLocal File(bool binary) {
      var name = step.GetProperty("file").GetString()!;
      if (!files.TryGetValue(name, out var file))
        files[name] = file = new IrLocal("file_" + name, IrHostFiles.TypeOf(binary));

      return file;
    }

    IrLocal Opened() => files[step.GetProperty("file").GetString()!];
    IrStmt Done(IrStmt statement) => new IrBlock([statement, Out(S("-\n"))]);
    switch (step.GetProperty("op").GetString()) {
      case "open":
        var binary = step.TryGetProperty("binary", out var flag) && flag.GetBoolean();
        var mode = step.GetProperty("mode").GetString() switch { "r" => IrHostMode.Read, "w" => IrHostMode.Write, "a" => IrHostMode.Append, _ => IrHostMode.Exclusive };
        var how = binary ? IrFileOpen.Bytes(mode) : IrFileOpen.Text(mode, Encoding(step.GetProperty("encoding").GetString()!), Enum.Parse<IrNewline>(step.GetProperty("newline").GetString()!, true));
        return Done(new IrAssign(File(binary), IrHost.Open(Path(), how)));
      case "read" or "readline":
        var file = Opened();
        var read = IrHost.Of(step.GetProperty("op").GetString() == "read" ? IrHostOp.Read : IrHostOp.ReadLine, new IrLocalRef(file));
        return file.Type == IrHostFiles.BinaryFileType
          ? Out(Concat(S("b:"), new IrCall("HexBytes", IrType.String, [read]), S("\n")))
          : Out(Concat(S("s:"), new IrCall("Hex", IrType.String, [read]), S("\n")));
      case "write":
        IrExpr value = step.TryGetProperty("bytes", out var bytes)
          ? new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrHostFiles.Bytes, [.. Convert.FromHexString(bytes.GetString()!).Select(octet => (IrExpr)new IrConst(IrType.U8, octet))])
          : S(step.TryGetProperty("units", out var units) ? new string([.. Convert.FromHexString(units.GetString()!).Chunk(2).Select(pair => (char)(pair[0] << 8 | pair[1]))]) : step.GetProperty("text").GetString()!);
        return Done(new IrExprStmt(IrHost.Of(IrHostOp.WriteFile, new IrLocalRef(Opened()), value)));
      case "close":
        return Done(new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrLocalRef(Opened()))));
      case "rename":
        return Done(new IrExprStmt(IrHost.Of(IrHostOp.Rename, Path(), S(step.GetProperty("to").GetString()!))));
      case "isdir":
        return Out(new IrConditional(IrHost.Of(IrHostOp.IsDirectory, Path()), S("true\n"), S("false\n")));
      case "exists":
        return Out(new IrConditional(IrHost.Of(IrHostOp.Exists, Path()), S("true\n"), S("false\n")));
      case "mkdir":
        return Done(new IrExprStmt(IrHost.Of(IrHostOp.MakeDirectory, Path())));
      case "rmdir":
        return Done(new IrExprStmt(IrHost.Of(IrHostOp.RemoveDirectory, Path())));
      case "listdir":
        return Out(Concat(S("l:"), new IrCall("Names", IrType.String, [IrHost.Of(IrHostOp.List, Path())]), S("\n")));
      case "size":
        return Out(Concat(S("n:"), new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [IrHost.Of(IrHostOp.Size, Path())]), S("\n")));
      default:
        return Done(new IrExprStmt(IrHost.Of(IrHostOp.Remove, Path())));
    }
  }

  /// <summary>The encoding Python names.</summary>
  public static IrTextEncoding Encoding(string name) => name switch {
    "utf-8" => IrTextEncoding.Utf8,
    "utf-8-sig" => IrTextEncoding.Utf8Sig,
    "latin-1" => IrTextEncoding.Latin1,
    "ascii" => IrTextEncoding.Ascii,
    _ => IrTextEncoding.Utf16
  };

  /// <summary>Runs a scenario's module against a fixed host of a platform: its output and the files it left, each with its bytes in hex.</summary>
  /// <param name="module">The module.</param>
  /// <param name="platform">The platform, <c>linux</c> or <c>windows</c>.</param>
  /// <returns>The output and the files.</returns>
  public static (string Output, IReadOnlyDictionary<string, string> Files) Interpret(IrModule module, string platform) {
    var problems = IrVerifier.Verify(module);
    if (problems.Count > 0)
      throw new InvalidOperationException(string.Join("\n", problems.Select(problem => problem.Message)));

    var host = new FixedHost([], new Dictionary<string, string>(), platform);
    IrInterpreter.InstantiateHosted(module, host).Call("Run", []);
    return (host.Output, host.Files.ToDictionary(file => file.Key, file => Convert.ToHexStringLower(file.Value), StringComparer.Ordinal));
  }

}
