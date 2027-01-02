using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Support;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// Whole folders of CompressionWorkbench as one import (#4568): the pinned files, unchanged, with the usings
/// their project has, interpreted and held against the C# compiler's build of the same files. It needs the
/// imported corpus, which the job layer-corpus of ci.yml has and the fast tier does not.
/// </summary>
[TestFixture]
public sealed class CSharpFolderTests {

  private const int Inputs = 300;

  private delegate byte[] Compressor(ReadOnlySpan<byte> source);
  private delegate byte[] LeveledCompressor(ReadOnlySpan<byte> source, int level);
  private delegate byte[] SizedDecompressor(ReadOnlySpan<byte> source, int size);

  private static List<CSharpSource> Folder(string fixture) {
    var folder = Path.GetDirectoryName(CorpusFixture.Open(fixture))!;
    return [.. Directory.GetFiles(folder, "*.cs").Where(file => !file.EndsWith("BuildingBlock.cs", StringComparison.Ordinal)).Select(file => new CSharpSource(Path.GetFileName(file), File.ReadAllText(file)))];
  }

  private static IrModule Import(List<CSharpSource> files) {
    var options = new CSharpImportOptions { ImplicitUsings = true };
    var result = CSharpFrontend.Import(files, options);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Is.Empty);
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(IrModuleFormat.Write(CSharpFrontend.Import([.. files.AsEnumerable().Reverse()], options).Module!), Is.EqualTo(IrModuleFormat.Write(result.Module!)), "the order of the files");
    return result.Module!;
  }

  /// <summary>The original: the C# compiler's build of the files, with the usings the SDK writes.</summary>
  private static Assembly Original(List<CSharpSource> files) {
    const string usings = "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;";
    var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)).Select(path => MetadataReference.CreateFromFile(path));
    using var image = new MemoryStream();
    var built = CSharpCompilation.Create("Folder" + Guid.NewGuid().ToString("N"), files.Select(file => CSharpSyntaxTree.ParseText(file.Text)).Append(CSharpSyntaxTree.ParseText(usings)), references, new(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release)).Emit(image);
    Assert.That(built.Success, Is.True, string.Join('\n', built.Diagnostics));
    return Assembly.Load(image.ToArray());
  }

  private static T Method<T>(Assembly original, string type, string name) where T : Delegate {
    var parameters = typeof(T).GetMethod("Invoke")!.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
    var method = original.GetExportedTypes().Single(exported => exported.Name == type).GetMethods().First(method => method.Name == name && method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameters, new Underlying()));
    return method.CreateDelegate<T>();
  }

  /// <summary>An enum passes for its integer type, as a delegate lets it.</summary>
  private sealed class Underlying : IEqualityComparer<Type> {

    private static Type Of(Type type) => type.IsEnum ? type.GetEnumUnderlyingType() : type;

    public bool Equals(Type? x, Type? y) => Of(x!) == Of(y!);

    public int GetHashCode(Type type) => Of(type).GetHashCode();

  }

  /// <summary>Bytes of a fixed seed: noise, runs and repeated phrases of 0 to 400 bytes, by turns.</summary>
  private static byte[] Input(int index) {
    var random = new Random(4568 + index);
    var bytes = new byte[index < 20 ? index : random.Next(401)];
    random.NextBytes(bytes);
    if (index % 3 != 0)
      for (var i = 0; i < bytes.Length; ++i)
        bytes[i] = index % 3 == 1 ? (byte)(i / 23) : i < 11 ? bytes[i] : bytes[i - 7 - i / 90 % 4];
    return bytes;
  }

  /// <summary>Compresses every input in the module and in the original, and gives the stream back to both.</summary>
  private static void Agrees(IrModule module, Func<int, byte[], (string Function, object[] Others, byte[] Expected)> compress, string decompress, Func<byte[], byte[], (object[] Others, byte[] Expected)> expand) {
    var differ = new List<string>();
    for (var index = 0; index < Inputs; ++index) {
      var input = Input(index);
      var (function, rest, expected) = compress(index, input);
      if (!((byte[])IrInterpreter.Call(module, function, [input, .. rest])!).AsSpan().SequenceEqual(expected))
        differ.Add($"{function} of input {index}");
      var (sizes, expanded) = expand(expected, input);
      if (!expanded.AsSpan().SequenceEqual(input) || !((byte[])IrInterpreter.Call(module, decompress, [expected, .. sizes])!).AsSpan().SequenceEqual(expanded))
        differ.Add($"{decompress} of input {index}");
    }

    Assert.That(differ, Is.Empty);
  }

  /// <summary>Test design 1: the Lz4 folder, whose compressor needs the constants, the levels and the thorough search of the files beside it.</summary>
  [Test, Layer("corpus"), Category("EndToEnd")]
  public void TheLz4Folder_DoesWhatTheOriginalDoes() {
    var files = Folder("cwb.dictionary.lz4");
    Assert.That(files, Has.Count.EqualTo(5));
    var module = Import(files);
    var original = Original(files);
    var compress = Method<LeveledCompressor>(original, "Lz4BlockCompressor", "Compress");
    var decompress = Method<SizedDecompressor>(original, "Lz4BlockDecompressor", "Decompress");
    var levels = original.GetExportedTypes().Single(type => type.Name == "Lz4CompressionLevel").GetEnumValues().Cast<object>().Select(level => (int)level).ToArray();
    Agrees(module, (index, input) => ("Compress", [levels[index % levels.Length]], compress(input, levels[index % levels.Length])),
      "Lz4BlockDecompressor_Decompress", (stream, input) => ([input.Length], decompress(stream, input.Length)));
  }

  /// <summary>Test design 1: the Snappy folder.</summary>
  [Test, Layer("corpus"), Category("EndToEnd")]
  public void TheSnappyFolder_DoesWhatTheOriginalDoes() {
    var files = Folder("cwb.dictionary.snappy");
    Assert.That(files, Has.Count.EqualTo(3));
    var module = Import(files);
    var original = Original(files);
    var compress = Method<Compressor>(original, "SnappyCompressor", "Compress");
    var decompress = Method<Compressor>(original, "SnappyDecompressor", "Decompress");
    Agrees(module, (_, input) => ("Compress", [], compress(input)), "SnappyDecompressor_Decompress", (stream, _) => ([], decompress(stream)));
  }

  /// <summary>Test design 1 of #4569: <c>translate</c> on the Lz4 folder; node gives what the original gives.</summary>
  [Test, Layer("corpus"), Category("EndToEnd")]
  public void TheLz4Folder_TranslatedByTheCommand_DoesWhatTheOriginalDoes() {
    var folder = Path.GetDirectoryName(CorpusFixture.Open("cwb.dictionary.lz4"))!;
    var original = Original(Folder("cwb.dictionary.lz4"));
    var compress = Method<LeveledCompressor>(original, "Lz4BlockCompressor", "Compress");
    var levels = original.GetExportedTypes().Single(type => type.Name == "Lz4CompressionLevel").GetEnumValues().Cast<object>().Select(level => (int)level).ToArray();
    var calls = new List<PrototypeCall>();
    var expected = new List<string>();
    for (var index = 0; index < Inputs; ++index) {
      var input = Input(index);
      var level = levels[index % levels.Length];
      var stream = compress(input, level);
      calls.Add(new("Compress", [input, level]));
      expected.Add(PrototypeFixture.Outcome(stream, [input]));
      calls.Add(new("Lz4BlockDecompressor_Decompress", [stream, input.Length]));
      expected.Add(PrototypeFixture.Outcome(input, [stream]));
    }

    var output = Directory.CreateTempSubdirectory("polypiler-lz4-folder-").FullName;
    try {
      using var written = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", folder, "--exclude", "*BuildingBlock.cs", "--implicit-usings", "--from", "csharp", "--to", "javascript", "--output", output], written, error), Is.Zero, error.ToString());
      Assert.That(Toolchain.NodeOutcomes(output, "Lz4BlockCompressor.mjs", calls), Is.EqualTo(expected));
    } finally {
      Directory.Delete(output, true);
    }
  }

  /// <summary>
  /// Test design 1 of #4570: LZRLE by the project file of CompressionWorkbench, whose match finder is in
  /// another folder; node gives what the original gives.
  /// </summary>
  [Test, Layer("corpus"), Category("EndToEnd")]
  public void TheCoreProject_TranslatedForOneCodec_DoesWhatTheOriginalDoes() {
    var project = CorpusFixture.Open("cwb.project.core");
    var output = Directory.CreateTempSubdirectory("polypiler-core-project-").FullName;
    try {
      using var written = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", project, "--entry", "LzrleCompressor", "--entry", "LzrleDecompressor", "--from", "csharp", "--to", "javascript", "--output", output], written, error), Is.Zero, error.ToString());
      var root = Path.GetDirectoryName(Path.GetDirectoryName(project))!;
      string[] needed = ["Dictionary/Lzrle/LzrleCompressor.cs", "Dictionary/Lzrle/LzrleConstants.cs", "Dictionary/Lzrle/LzrleDecompressor.cs", "Dictionary/MatchFinders/HashChainMatchFinder.cs", "Dictionary/MatchFinders/IMatchFinder.cs", "Dictionary/MatchFinders/Match.cs", "Simd/SimdMatchLength.cs"];
      var manifest = ManifestReader.Read(Path.Combine(output, Manifest.FileName), new DiagnosticBag())!;

      // By name: a manifest keeps no folders of an input that shares none with the output. The eighth file is the global using of a referenced project.
      Assert.That(manifest.Inputs.Select(input => Path.GetFileName(input.Path)).Where(name => name.EndsWith(".cs", StringComparison.Ordinal)), Is.EquivalentTo(needed.Select(Path.GetFileName).Append("GlobalUsings.cs")));

      var original = Original([.. needed.Select(file => new CSharpSource(file, File.ReadAllText(Path.Combine(root, "Compression.Core", file))))]);
      var compress = Method<Compressor>(original, "LzrleCompressor", "Compress");
      var calls = new List<PrototypeCall>();
      var expected = new List<string>();
      for (var index = 0; index < Inputs; ++index) {
        var input = Input(index);
        var stream = compress(input);
        calls.Add(new("Compress", [input]));
        expected.Add(PrototypeFixture.Outcome(stream, [input]));
        calls.Add(new("LzrleDecompressor_Decompress", [stream]));
        expected.Add(PrototypeFixture.Outcome(input, [stream]));
      }

      Assert.That(Toolchain.NodeOutcomes(output, "LzrleCompressor.mjs", calls), Is.EqualTo(expected));
    } finally {
      Directory.Delete(output, true);
    }
  }

}
