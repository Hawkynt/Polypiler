using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.BinaryFormats.Pe;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.BinaryFormats;

/// <summary>Compares Windows images and COFF objects against independent LLVM tools.</summary>
[TestFixture, Layer("native"), Category("Acceptance"), Category("EndToEnd")]
[RequiresToolchain("clang"), RequiresToolchain("lld"), RequiresToolchain("llvm")]
public sealed partial class PeCodecAcceptanceTests {

  [TestCase("i686-pc-windows-msvc", "x86", "protected32", "x86", 0x14c, 0x10b)]
  [TestCase("x86_64-pc-windows-msvc", "x64", "long64", "x64", 0x8664, 0x20b)]
  [TestCase("thumbv7-pc-windows-msvc", "arm32", "thumb", "arm", 0x1c4, 0x10b)]
  [TestCase("aarch64-pc-windows-msvc", "aarch64", "a64", "arm64", 0xaa64, 0x20b)]
  public void ImageMatchesHeadersSectionsAndRelocations(string triple, string isa, string mode, string machine, int machineCode, int magic) {
    using var fixture = new PeFixture();
    var leaf = fixture.Link("leaf.exe", machine, fixture.Compile("leaf.c", triple), "/entry:start");
    var image = CompareImage(leaf, fixture.Oracle(leaf), isa, mode, machineCode, magic);
    Assert.That(image.Imports, Is.Empty);
    Assert.That(image.Exports, Is.Empty);
    Assert.That(image.Relocations, Is.Empty);
    if (isa == "arm32")
      Assert.That(image.EntryPointRva, Is.EqualTo(0x1001U));
    if (isa is "arm32" or "aarch64")
      return;

    var calls = fixture.Link("calls.exe", machine, fixture.Compile("calls.c", triple), "/entry:start");
    image = CompareImage(calls, fixture.Oracle(calls), isa, mode, machineCode, magic);
    Assert.That(image.Relocations.Select(item => item.RawType), Does.Contain(magic == 0x10b ? 3 : 10));
    var data = image.Sections.Single(section => section.Name == ".data");
    Assert.That(data.Size, Is.GreaterThan((ulong)data.Bytes.Length));
    Assert.That(image.ByteAt(data.Address + data.Size - 1), Is.Zero);
  }

  [TestCase("i686-pc-windows-msvc", "x86", "x86", "protected32", "i386", 0x14c, 0x10b, 4)]
  [TestCase("x86_64-pc-windows-msvc", "x64", "x64", "long64", "i386:x86-64", 0x8664, 0x20b, 8)]
  public void ImportsAtActualSlotsAndForwardedExports(string triple, string machine, string isa, string mode, string libraryMachine,
      int machineCode, int magic, int width) {
    using var fixture = new PeFixture();
    var import = fixture.Link("imports.exe", machine, fixture.Compile("imports.c", triple), "/entry:start",
      fixture.ImportLibrary("kernel32", machine, libraryMachine), fixture.ImportLibrary("ordinal", machine, libraryMachine));
    var oracle = fixture.Oracle(import);
    var image = CompareImage(import, oracle, isa, mode, machineCode, magic);
    var expected = Blocks(oracle, "Import").SelectMany(block => ImportFields().Matches(block).Select((match, index) => {
      var library = Field(block, "Name");
      var name = match.Groups["symbol"].Value.Trim();
      var number = int.Parse(match.Groups["hint"].Value, CultureInfo.InvariantCulture);
      var slot = image.PreferredImageBase!.Value + Number(Field(block, "ImportAddressTableRVA")) + (uint)(index * width);
      return new ImageImport(slot, name, library, name.Length == 0 ? number : null);
    })).ToArray();
    Assert.That(image.Imports, Is.EqualTo(expected));
    Assert.That(image.Imports.Select(link => (link.Library, link.Symbol, link.Ordinal)), Is.EqualTo(new[] {
      ("KERNEL32.dll", "GetTickCount", (int?)null), ("ORDINALS.dll", string.Empty, (int?)7)
    }));

    var library = fixture.Link("exports.dll", machine, fixture.Compile("calls.c", triple), "/dll", "/noentry", fixture.Exports);
    var libraryImage = CompareImage(library, fixture.Oracle(library), isa, mode, machineCode, magic);
    var forwarded = libraryImage.Exports.Single(export => export.Forwarder is not null);
    Assert.That(forwarded.Forwarder, Is.EqualTo("KERNEL32.GetTickCount"));
    Assert.That(libraryImage.Exports.Select(export => (export.Ordinal, export.Name)),
      Is.EqualTo(new[] { (3U, "start"), (7U, (string?)null), (9U, "Forwarded"), (10U, "helper_pointer") }));
    Assert.That(libraryImage.Imports.Single(), Has.Property(nameof(ImageImport.IsForwardedExport)).True);
    Assert.That(libraryImage.Imports.Single().Symbol, Is.EqualTo("GetTickCount"));
    Assert.That(libraryImage.Symbols.Select(symbol => (symbol.Name, symbol.Kind)),
      Is.EqualTo(new[] { ("start", SymbolKind.Function), ("#7", SymbolKind.Function), ("helper_pointer", SymbolKind.Data) }));
    Assert.That(libraryImage.Entries, Has.Length.EqualTo(2));
  }

  [TestCase("i686-pc-windows-msvc", "x86", "protected32", 0x14c, 20, "_helper")]
  [TestCase("x86_64-pc-windows-msvc", "x64", "long64", 0x8664, 4, "helper")]
  public void ObjectMatchesSymbolsAndSectionRelocations(string triple, string isa, string mode, int machineCode, int relativeType, string helper) {
    using var fixture = new PeFixture();
    var path = fixture.Compile("calls.c", triple);
    var oracle = fixture.Oracle(path);
    var image = Read(path);
    CompareCommon(path, image, oracle, isa, mode, machineCode);
    Assert.That(image.ObjectType, Is.EqualTo("COFF"));
    Assert.That(image.PreferredImageBase, Is.Zero);
    Assert.That(image.Entries, Is.Empty);
    Assert.That(image.Sections.All(section => !section.IsMapped), Is.True);
    var expectedSymbols = Blocks(oracle, "Symbol").ToArray();
    Assert.That(image.Symbols, Has.Length.EqualTo(expectedSymbols.Length));
    var symbolIndex = 0;
    for (var index = 0; index < expectedSymbols.Length; ++index) {
      var symbol = image.Symbols[index];
      var expected = expectedSymbols[index];
      var sectionNumber = (short)NumericSuffix(Field(expected, "Section"));
      var type = (ushort)(NumericSuffix(Field(expected, "BaseType")) | NumericSuffix(Field(expected, "ComplexType")) << 4);
      var storage = (byte)NumericSuffix(Field(expected, "StorageClass"));
      var aux = (byte)Number(Field(expected, "AuxSymbolCount"));
      Assert.That((symbol.Name, symbol.Address, symbol.CoffRecord), Is.EqualTo((Field(expected, "Name"),
        Number(Field(expected, "Value")), new CoffSymbolRecord(symbolIndex, sectionNumber, type, storage, aux))));
      Assert.That(symbol.Section, Is.EqualTo(sectionNumber > 0 ? image.Sections[sectionNumber - 1].Name : null));
      symbolIndex += aux + 1;
    }

    var expectedRelocations = RelocationSections().Matches(oracle).SelectMany(section =>
      Blocks(section.Groups["body"].Value, "Relocation").Select(item => (section.Groups["name"].Value,
        Number(Field(item, "Offset")), NumericSuffix(Field(item, "Type")), Field(item, "Symbol"), (uint)Number(Field(item, "SymbolIndex")))));
    Assert.That(image.Relocations.Select(item => (item.TargetSection, item.Address, item.RawType, item.Symbol, item.CoffSymbolIndex!.Value)),
      Is.EqualTo(expectedRelocations));
    Assert.That(image.Relocations.Any(item => item.Symbol == helper && item.RawType == relativeType && item.Kind == RelocationKind.PcRelative
      && item.Addend == -4), Is.True);
    Assert.That(image.Relocations.Any(item => item.Symbol == helper && item.Kind == RelocationKind.Absolute), Is.True);
    if (isa == "x64")
      Assert.That(image.Relocations.Any(item => item.RawType == 3 && item.Kind == RelocationKind.ImageRelative), Is.True);
  }

  internal static BinaryImage CompareImage(string path, string oracle, string isa, string mode, int machineCode, int magic) {
    var image = Read(path);
    CompareCommon(path, image, oracle, isa, mode, machineCode);
    Assert.That(image.ObjectType, Is.EqualTo(magic == 0x10b ? "PE32" : "PE32+"));
    Assert.That(Number(Field(oracle, "Magic")), Is.EqualTo(magic));
    var imageBase = Number(Field(oracle, "ImageBase"));
    var entry = (uint)Number(Field(oracle, "AddressOfEntryPoint"));
    Assert.That((image.PreferredImageBase, image.EntryPointRva), Is.EqualTo(((ulong?)imageBase, (uint?)entry)));
    if (entry != 0)
      Assert.That(image.Entries[0], Is.EqualTo(imageBase + (isa == "arm32" ? entry & ~1u : entry)));

    var expectedRelocations = Blocks(oracle, "Entry").Select(block => (imageBase + Number(Field(block, "Address")), Field(block, "Type") switch {
      "ABSOLUTE" => 0,
      "HIGHLOW" => 3,
      "DIR64" => 10,
      var type => throw new InvalidOperationException($"Unexpected LLVM base relocation '{type}'")
    }));
    Assert.That(image.Relocations.Select(relocation => (relocation.Address, relocation.RawType)), Is.EqualTo(expectedRelocations));
    var expectedExports = Blocks(oracle, "Export").Where(block => OptionalField(block, "RVA") != "0x0")
      .Select(block => ((uint)Number(Field(block, "Ordinal")), Field(block, "Name"), OptionalField(block, "RVA"), OptionalField(block, "ForwardedTo")));
    Assert.That(image.Exports.Select(export => (export.Ordinal, export.Name ?? string.Empty,
      export.Forwarder is null ? $"0x{export.RelativeVirtualAddress:X}" : null, export.Forwarder)), Is.EqualTo(expectedExports).IgnoreCase);
    foreach (var export in image.Exports)
      Assert.That(export.Address, Is.EqualTo(imageBase + export.RelativeVirtualAddress));
    return image;
  }

  private static void CompareCommon(string path, BinaryImage image, string oracle, string isa, string mode, int machineCode) {
    Assert.That((image.Isa, image.Mode), Is.EqualTo((isa, mode)));
    Assert.That(NumericSuffix(Field(oracle, "Machine")), Is.EqualTo(machineCode));
    var sections = Blocks(oracle, "Section").ToArray();
    Assert.That(image.Sections, Has.Length.EqualTo(sections.Length));
    var file = File.ReadAllBytes(path);
    for (var index = 0; index < sections.Length; ++index) {
      var section = image.Sections[index];
      var expected = sections[index];
      var nameField = Field(expected, "Name");
      var name = nameField[..nameField.LastIndexOf(" (", StringComparison.Ordinal)];
      var characteristics = (uint)NumericSuffix(Field(expected, "Characteristics ["));
      var rawSize = (uint)Number(Field(expected, "RawDataSize"));
      var rawOffset = (int)Number(Field(expected, "PointerToRawData"));
      Assert.That((section.Name, section.Address, section.VirtualSize, section.DeclaredRawSize, section.Characteristics),
        Is.EqualTo((name, image.PreferredImageBase + Number(Field(expected, "VirtualAddress")),
          Number(Field(expected, "VirtualSize")), (uint?)rawSize, (uint?)characteristics)));
      Assert.That((section.Readable, section.Writable, section.Executable),
        Is.EqualTo(((characteristics & 0x40000000) != 0, (characteristics & 0x80000000) != 0, (characteristics & 0x20000000) != 0)));
      var bytes = rawOffset == 0 ? [] : file.AsSpan(rawOffset, (int)rawSize).ToArray();
      Assert.That(section.Bytes.ToArray(), Is.EqualTo(bytes));
    }
  }

  private static BinaryImage Read(string path) {
    var file = File.ReadAllBytes(path);
    var codec = BinaryCodecRegistry.CreateDefault().Detect(file);
    Assert.That(codec, Is.TypeOf<PeCodec>());
    var result = codec!.Read(file, null, path);
    Assert.That(result.Problems, Is.Empty, string.Join(Environment.NewLine, result.Problems.Select(problem => problem.Message)));
    return result.Value!;
  }

  private static IEnumerable<string> Blocks(string output, string name)
    => Regex.Matches(output, $@"(?m)^(?<indent>[ ]*){name} \{{\r?\n(?<body>[\s\S]*?)^\k<indent>\}}\r?$")
      .Select(match => match.Groups["body"].Value);

  private static string Field(string block, string name)
    => OptionalField(block, name) ?? throw new InvalidOperationException($"Missing LLVM field '{name}' in:{Environment.NewLine}{block}");

  private static string? OptionalField(string block, string name) {
    var separator = name.EndsWith('[') ? "" : ":";
    var match = Regex.Match(block, $@"(?m)^[ ]*{Regex.Escape(name)}{separator}[ ]*(?<value>[^\r\n]*)");
    return match.Success ? match.Groups["value"].Value.Trim() : null;
  }

  private static ulong Number(string value) => value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
    ? ulong.Parse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
    : ulong.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);

  private static int NumericSuffix(string value) {
    var token = value.AsSpan(value.LastIndexOf('(') + 1).TrimEnd(')');
    return token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
      ? int.Parse(token[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
      : int.Parse(token, NumberStyles.Integer, CultureInfo.InvariantCulture);
  }

  [GeneratedRegex(@"(?m)^[ ]*Symbol:[ ]*(?<symbol>[^\r\n(]*)\((?<hint>[0-9]+)\)\r?$")]
  private static partial Regex ImportFields();

  [GeneratedRegex(@"(?m)^  Section \([0-9]+\) (?<name>[^\r\n]+?) \{\r?\n(?<body>[\s\S]*?)^  \}\r?$")]
  private static partial Regex RelocationSections();

  internal sealed class PeFixture : IDisposable {

    private static readonly string _sources = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "mach-bin-pe", "src");
    private readonly string _directory = Directory.CreateTempSubdirectory("polypiler-pe-").FullName;

    internal string Exports => $"/def:{Path.Combine(_sources, "exports.def")}";

    internal string Compile(string source, string triple) {
      var path = Path.Combine(this._directory, $"{Path.GetFileNameWithoutExtension(source)}.obj");
      Run("clang", $"--target={triple}", "-fno-stack-protector", "-c", Path.Combine(_sources, source), "-o", path);
      return path;
    }

    internal string Link(string image, string machine, string obj, params string[] options) {
      var path = Path.Combine(this._directory, image);
      Run("lld", ["-flavor", "link", $"/machine:{machine}", "/subsystem:console", "/nodefaultlib", "/timestamp:0", $"/out:{path}", obj, .. options]);
      return path;
    }

    internal string ImportLibrary(string name, string machine, string libraryMachine) {
      var path = Path.Combine(this._directory, $"{name}.lib");
      Run("llvm-dlltool", "-m", libraryMachine, "-k", "-d", Path.Combine(_sources, $"{name}-{machine}.def"), "-l", path);
      return path;
    }

    internal string Oracle(string path)
      => Run("llvm-readobj", "--file-headers", "--sections", "--coff-imports", "--coff-basereloc", "--coff-exports",
        "--symbols", "--relocs", "--expand-relocs", path);

    private static string Run(string tool, params string[] arguments) {
      var result = new ProcessRunner().Run([tool, .. arguments], TimeSpan.FromSeconds(30));
      Assert.That(result.TimedOut, Is.False, tool);
      Assert.That(result.ExitCode, Is.Zero, result.StandardError);
      return result.StandardOutput;
    }

    public void Dispose() => Directory.Delete(this._directory, recursive: true);

  }

}
