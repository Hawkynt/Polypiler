using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;

namespace Polypiler.Tests.BinaryFormats;

/// <summary>Relocation kinds and implicit addends of the i386, AMD64, AAELF32 and AAELF64 psABIs, read from built files.</summary>
[TestFixture]
public sealed class ElfRelocationTests {

  private const int Relocatable = 1;
  private const int Executable = 2;
  private const int Alloc = 2;
  private const int ExecutableCode = 4;
  private const int Tls = 0x400;

  [TestCase(3, 1, RelocationKind.Absolute)]
  [TestCase(3, 2, RelocationKind.PcRelative)]
  [TestCase(3, 4, RelocationKind.PcRelative)]
  [TestCase(3, 6, RelocationKind.ImportSlot)]
  [TestCase(3, 7, RelocationKind.ImportSlot)]
  [TestCase(3, 8, RelocationKind.BaseRelative)]
  [TestCase(3, 10, RelocationKind.Unsupported)]
  [TestCase(62, 1, RelocationKind.Absolute)]
  [TestCase(62, 10, RelocationKind.Absolute)]
  [TestCase(62, 11, RelocationKind.Absolute)]
  [TestCase(62, 2, RelocationKind.PcRelative)]
  [TestCase(62, 4, RelocationKind.PcRelative)]
  [TestCase(62, 6, RelocationKind.ImportSlot)]
  [TestCase(62, 7, RelocationKind.ImportSlot)]
  [TestCase(62, 8, RelocationKind.BaseRelative)]
  [TestCase(62, 3, RelocationKind.Unsupported)]
  [TestCase(40, 2, RelocationKind.Absolute)]
  [TestCase(40, 3, RelocationKind.PcRelative)]
  [TestCase(40, 10, RelocationKind.PcRelative)]
  [TestCase(40, 28, RelocationKind.PcRelative)]
  [TestCase(40, 29, RelocationKind.PcRelative)]
  [TestCase(40, 30, RelocationKind.PcRelative)]
  [TestCase(40, 21, RelocationKind.ImportSlot)]
  [TestCase(40, 22, RelocationKind.ImportSlot)]
  [TestCase(40, 23, RelocationKind.BaseRelative)]
  [TestCase(40, 1, RelocationKind.Unsupported)]
  [TestCase(183, 257, RelocationKind.Absolute)]
  [TestCase(183, 277, RelocationKind.Absolute)]
  [TestCase(183, 275, RelocationKind.PcRelative)]
  [TestCase(183, 282, RelocationKind.PcRelative)]
  [TestCase(183, 283, RelocationKind.PcRelative)]
  [TestCase(183, 1025, RelocationKind.ImportSlot)]
  [TestCase(183, 1026, RelocationKind.ImportSlot)]
  [TestCase(183, 1027, RelocationKind.BaseRelative)]
  [TestCase(183, 258, RelocationKind.Unsupported)]
  public void EachTypeHasTheKindItsPsAbiGivesIt(int machine, int type, RelocationKind kind) {
    var elf = new ElfObject(machine, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, new byte[8]);
    elf.Relocate(text, withAddends: true, (0, type, 5));
    var image = Read(elf.Build());
    var relocation = image.Value!.Relocations.Single();
    Assert.That((relocation.Kind, relocation.Symbol, relocation.Addend, relocation.RawType, relocation.TargetSection),
      Is.EqualTo((kind, "target", 5L, type, ".text")));
    Assert.That(image.Problems.Select(warning => warning.Code), kind == RelocationKind.Unsupported ? Has.Exactly(1).Items : Is.Empty);
    Assert.That(image.Value.Imports.Select(import => import.Symbol), kind == RelocationKind.ImportSlot ? Is.EqualTo(new[] { "target" }) : Is.Empty);
  }

  [TestCase(3, false, 2, "FCFFFFFF", -4L)]
  [TestCase(3, false, 1, "10000000", 16L)]
  [TestCase(62, false, 2, "FCFFFFFF", -4L)]
  [TestCase(62, false, 10, "FCFFFFFF", 4294967292L)]
  [TestCase(62, false, 1, "F8FFFFFFFFFFFFFF", -8L)]
  [TestCase(62, false, 8, "0800000000000000", 8L)]
  [TestCase(40, false, 2, "20000000", 32L)]
  [TestCase(40, true, 2, "00000020", 32L)]
  [TestCase(40, false, 28, "FEFFFFEB", -8L)]
  [TestCase(40, false, 29, "FEFFFFFB", -6L)]
  [TestCase(40, false, 10, "FFF7FEFF", -4L)]
  [TestCase(40, true, 30, "F7FFFFFE", -4L)]
  [TestCase(183, false, 257, "0001000000000000", 256L)]
  [TestCase(183, true, 257, "0000000000000100", 256L)]
  [TestCase(183, false, 1025, "0200000000000000", 2L)]
  [TestCase(183, false, 275, "000000B0", 1L)]
  [TestCase(183, true, 277, "00400091", 16L)]
  [TestCase(183, false, 282, "FFFFFF97", -4L)]
  [TestCase(183, false, 283, "01000094", 4L)]
  public void ARelocationWithoutAnAddendReadsItFromItsField(int machine, bool big, int type, string field, long addend) {
    var elf = new ElfObject(machine, big, Relocatable);
    var bytes = Convert.FromHexString(field);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, [0, 0, 0, 0, .. bytes]);
    elf.Relocate(text, withAddends: false, (4, type, 0));
    Assert.That(Read(elf.Build()).Value!.Relocations.Single().Addend, Is.EqualTo(addend));
  }

  [Test]
  public void ABe8ImageKeepsItsThumbInstructionsLittleEndian() {
    var elf = new ElfObject(40, big: true, Relocatable) { Flags = 0x00800000 };
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, Convert.FromHexString("FFF7FEFF"));
    elf.Relocate(text, withAddends: false, (0, 10, 0));
    Assert.That(Read(elf.Build()).Value!.Relocations.Single().Addend, Is.EqualTo(-4L));
  }

  [TestCase(3, 6)]
  [TestCase(62, 7)]
  [TestCase(3, 10)]
  public void ImportSlotsOfTheX86AndUnsupportedTypesHaveNoImplicitAddend(int machine, int type) {
    var elf = new ElfObject(machine, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, [1, 2, 3, 4, 5, 6, 7, 8]);
    elf.Relocate(text, withAddends: false, (0, type, 0));
    Assert.That(Read(elf.Build()).Value!.Relocations.Single().Addend, Is.Zero);
  }

  [TestCase(4, 0)]
  [TestCase(5, -1)]
  [TestCase(9, -1)]
  public void AFieldMustLieWithinItsTargetSection(int offset, int addend) {
    var elf = new ElfObject(3, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, [0, 0, 0, 0, 0, 0, 0, 0]);
    elf.Relocate(text, withAddends: false, (offset, 1, 0));
    var result = Read(elf.Build());
    if (addend == 0) {
      Assert.That(result.Value!.Relocations.Single().Addend, Is.Zero);
      return;
    }

    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Problems.Single().Message, Does.Contain("extends beyond its target"));
  }

  [Test]
  public void AnExecutableFindsTheFieldInTheAllocatedSectionAtItsAddress() {
    var elf = new ElfObject(3, big: false, Executable);
    elf.Section(".note", 7, 0, 0x1000, [9, 9, 9, 9]);
    elf.Section(".tdata", 1, Alloc | Tls, 0x1000, [8, 8, 8, 8]);
    var data = elf.Section(".data", 1, Alloc, 0x1000, [0, 0, 0, 0, 0x2A, 0, 0, 0]);
    elf.Relocate(data, withAddends: false, (0x1004, 1, 0));
    var relocation = Read(elf.Build()).Value!.Relocations.Single();
    Assert.That((relocation.Addend, relocation.TargetSection), Is.EqualTo((42L, (string?)null)));
  }

  [Test]
  public void AFieldInAnUninitialisedSectionHasNoImplicitAddend() {
    var elf = new ElfObject(3, big: false, Executable);
    var bss = elf.Section(".bss", 8, Alloc, 0x2000, [], size: 16);
    elf.Relocate(bss, withAddends: false, (0x2004, 1, 0));
    Assert.That(Read(elf.Build()).Value!.Relocations.Single().Addend, Is.Zero);
  }

  [TestCase(0x3004, 0x07L)]
  [TestCase(0x300C, 0L)]
  public void AnExecutableWithoutAnAllocatedSectionReadsTheLoadSegment(int address, long addend) {
    var elf = new ElfObject(3, big: false, Executable);
    var blob = elf.Section(".blob", 1, 0, 0, [0, 0, 0, 0, 7, 0, 0, 0]);
    elf.Segment(4, blob, 0x3000, 8, 8);
    elf.Segment(1, blob, 0x5000, 8, 8);
    elf.Segment(1, blob, 0x3000, 8, 16);
    elf.Relocate(blob, withAddends: false, (address, 1, 0));
    Assert.That(Read(elf.Build()).Value!.Relocations.Single().Addend, Is.EqualTo(addend));
  }

  [TestCase(0x3006, "extends beyond its target")]
  [TestCase(0x4000, "has no target section or load segment")]
  [TestCase(0x2FFF, "has no target section or load segment")]
  public void AnExecutableFieldMustLieInALoadSegment(int address, string fragment) {
    var elf = new ElfObject(3, big: false, Executable);
    var blob = elf.Section(".blob", 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0]);
    elf.Segment(1, blob, 0x3000, 8, 8);
    elf.Relocate(blob, withAddends: false, (address, 1, 0));
    var result = Read(elf.Build());
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Problems.Single().Message, Does.Contain(fragment));
  }

  [Test]
  public void AFieldThatStraddlesTheEndOfTheFileBytesOfASegmentIsRefused() {
    var elf = new ElfObject(3, big: false, Executable);
    var blob = elf.Section(".blob", 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0]);
    elf.Segment(1, blob, 0x3000, 6, 16);
    elf.Relocate(blob, withAddends: false, (0x3004, 1, 0));
    var result = Read(elf.Build());
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Problems.Single().Message, Does.Contain("extends beyond its target"));
  }

  [Test]
  public void ARelocationIntoAThreadLocalSectionIsUnsupported() {
    var elf = new ElfObject(3, big: false, Relocatable);
    var tdata = elf.Section(".tdata", 1, Alloc | Tls, 0, [0, 0, 0, 0]);
    elf.Relocate(tdata, withAddends: true, (0, 1, 0));
    var result = Read(elf.Build());
    Assert.That(result.Value!.Relocations.Single().Kind, Is.EqualTo(RelocationKind.Unsupported));
    Assert.That(result.Problems, Has.Exactly(1).Items);
  }

  [TestCase(1, RelocationKind.Absolute)]
  [TestCase(2, RelocationKind.Unsupported)]
  public void AVersionedSymbolIsUnsupported(int version, RelocationKind kind) {
    var elf = new ElfObject(3, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, [0, 0, 0, 0]);
    elf.Relocate(text, withAddends: true, (0, 1, 0));
    elf.Versions = [0, 0, (byte)version, 0];
    Assert.That(Read(elf.Build()).Value!.Relocations.Single().Kind, Is.EqualTo(kind));
  }

  [Test]
  public void AVersionTableMustHaveAnEntryForTheSymbol() {
    var elf = new ElfObject(3, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, [0, 0, 0, 0]);
    elf.Relocate(text, withAddends: true, (0, 1, 0));
    elf.Versions = [0, 0];
    var result = Read(elf.Build());
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Problems.Single().Message, Does.Contain("has no entry for symbol 1"));
  }

  [Test]
  public void ASymbolIndexPastTheSymbolTableIsRefused() {
    var elf = new ElfObject(3, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0, [0, 0, 0, 0]);
    elf.Relocate(text, withAddends: true, (0, 1, 0));
    elf.Symbol = 2;
    var result = Read(elf.Build());
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Problems.Single().Message, Does.Contain("out-of-range symbol index 2"));
  }

  [Test]
  public void SymbolsTakeTheirKindFromTheirTypeAndThreadLocalOnesAreLeftOut() {
    var elf = new ElfObject(40, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0x100, new byte[16]);
    elf.Define("thumb", 0x105, 2, text);
    elf.Define("arm", 0x108, 2, text);
    elf.Define("table", 0x10C, 1, text);
    elf.Define("label", 0x100, 0, text);
    elf.Define("file", 0, 4, text);
    elf.Define("local", 0x104, 6, text);
    elf.Define("resolver", 0x104, 10, text);
    var symbols = Read(elf.Build()).Value!.Symbols;
    Assert.That(symbols.Select(symbol => (symbol.Name, symbol.Address, symbol.Kind, symbol.Mode)), Is.EqualTo(new[] {
      ("thumb", 0x104UL, SymbolKind.Function, (string?)"thumb"),
      ("arm", 0x108UL, SymbolKind.Function, null),
      ("table", 0x10CUL, SymbolKind.Data, null),
      ("label", 0x100UL, SymbolKind.Label, null),
      ("file", 0UL, SymbolKind.Unknown, null)
    }));
  }

  [Test]
  public void MappingSymbolsSplitTheirSectionIntoModeRanges() {
    var elf = new ElfObject(40, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0x100, new byte[12]);
    var tdata = elf.Section(".tdata", 1, Alloc | Tls, 0x200, new byte[4]);
    elf.Define("$t.1", 0x104, 0, text);
    elf.Define("$a", 0x100, 0, text);
    elf.Define("$d", 0x108, 0, text);
    elf.Define("$x", 0x10C, 0, text);
    elf.Define("$q", 0x100, 0, text);
    elf.Define("$ab", 0x100, 0, text);
    elf.Define("$", 0x100, 0, text);
    elf.Define("main", 0x100, 0, text);
    elf.Define("$a", 0x200, 0, tdata);
    Assert.That(Read(elf.Build()).Value!.ModeRanges, Is.EqualTo(new[] {
      new ImageModeRange(0x100, 4, "arm", ".text"),
      new ImageModeRange(0x104, 4, "thumb", ".text"),
      new ImageModeRange(0x108, 4, "data", ".text")
    }));
  }

  [Test]
  public void AnA64MappingSymbolNamesTheA64Mode() {
    var elf = new ElfObject(183, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0x100, new byte[8]);
    elf.Define("$x", 0x100, 0, text);
    Assert.That(Read(elf.Build()).Value!.ModeRanges, Is.EqualTo(new[] { new ImageModeRange(0x100, 8, "a64", ".text") }));
  }

  [TestCase(0x0FF, 0x104, "is outside section")]
  [TestCase(0x10D, 0x10E, "is outside section")]
  [TestCase(0x100, 0x200, "extends outside section")]
  public void AMappingSymbolMustLieInItsSection(int first, int second, string fragment) {
    var elf = new ElfObject(40, big: false, Relocatable);
    var text = elf.Section(".text", 1, Alloc | ExecutableCode, 0x100, new byte[12]);
    elf.Define("$a", first, 0, text);
    elf.Define("$t", second, 0, text);
    var result = Read(elf.Build());
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Problems.Single().Message, Does.Contain(fragment));
  }

  private static BinaryResult<BinaryImage> Read(byte[] data) {
    var codec = BinaryCodecRegistry.CreateDefault().Find("elf");
    return codec!.Read(data, null);
  }

  /// <summary>Lays out an ELF file: the header, every section's bytes, the program headers and the section headers.</summary>
  private sealed class ElfObject(int machine, bool big, int type) {

    private readonly bool _wide = machine is 62 or 183;
    private readonly List<(string Name, int Type, int Flags, long Address, byte[] Bytes, long Size, int Link, int Info, int Entry)> _sections =
      [("", 0, 0, 0, [], 0, 0, 0, 0)];
    private readonly List<(int Type, int Section, long Address, long FileSize, long MemorySize)> _segments = [];
    private readonly List<(string Name, long Value, int Type, int Section)> _symbols = [("target", 0, 0, 0)];
    private (int Target, bool WithAddends, (long Offset, int Type, long Addend)[] Entries)? _relocations;

    public int Flags { get; init; }

    /// <summary>The bytes of a GNU symbol version table for the symbol table, or none.</summary>
    public byte[]? Versions { get; set; }

    /// <summary>The symbol index every relocation names.</summary>
    public int Symbol { get; set; } = 1;

    /// <summary>Defines a global symbol after the undefined <c>target</c>, which is symbol 1.</summary>
    public void Define(string name, long value, int symbolType, int section) => this._symbols.Add((name, value, symbolType, section));

    public int Section(string name, int sectionType, int flags, long address, byte[] bytes, long size = -1) {
      this._sections.Add((name, sectionType, flags, address, bytes, size < 0 ? bytes.Length : size, 0, 0, 0));
      return this._sections.Count - 1;
    }

    public void Segment(int segmentType, int section, long address, long fileSize, long memorySize)
      => this._segments.Add((segmentType, section, address, fileSize, memorySize));

    public void Relocate(int target, bool withAddends, params (long Offset, int Type, long Addend)[] entries)
      => this._relocations = (target, withAddends, entries);

    public byte[] Build() {
      var sections = this._sections.ToList();
      var strings = new List<byte> { 0 };
      var symbolSize = this._wide ? 24 : 16;
      var symbols = new byte[(this._symbols.Count + 1) * symbolSize];
      for (var index = 0; index < this._symbols.Count; ++index) {
        var (name, value, symbolType, section) = this._symbols[index];
        var at = (index + 1) * symbolSize;
        this.Put32(symbols, at, strings.Count);
        strings.AddRange(System.Text.Encoding.ASCII.GetBytes(name));
        strings.Add(0);
        symbols[at + (this._wide ? 4 : 12)] = (byte)(0x10 | symbolType);
        this.Put16(symbols, at + (this._wide ? 6 : 14), section);
        this.PutWord(symbols, at + (this._wide ? 8 : 4), value);
      }

      sections.Add((".strtab", 3, 0, 0, strings.ToArray(), strings.Count, 0, 0, 0));
      sections.Add((".symtab", 2, 0, 0, symbols, symbols.Length, sections.Count - 1, 1, symbolSize));
      var symbolTable = sections.Count - 1;
      if (this.Versions is { } versions)
        sections.Add((".gnu.version", 0x6FFFFFFF, Alloc, 0, versions, versions.Length, symbolTable, 0, 2));
      if (this._relocations is var (target, withAddends, entries)) {
        var entrySize = (this._wide ? 16 : 8) + (withAddends ? (this._wide ? 8 : 4) : 0);
        var table = new byte[entries.Length * entrySize];
        for (var index = 0; index < entries.Length; ++index) {
          var (offset, relocationType, addend) = entries[index];
          var at = index * entrySize;
          this.PutWord(table, at, offset);
          if (this._wide)
            this.PutWord(table, at + 8, ((long)this.Symbol << 32) | (uint)relocationType);
          else
            this.Put32(table, at + 4, (this.Symbol << 8) | relocationType);
          if (withAddends)
            this.PutWord(table, at + (this._wide ? 16 : 8), addend);
        }

        sections.Add((withAddends ? ".rela" : ".rel", withAddends ? 4 : 9, 0x40, 0, table, table.Length, symbolTable, target, entrySize));
      }

      var names = new List<byte> { 0 };
      var nameOffsets = new int[sections.Count + 1];
      for (var index = 1; index < sections.Count; ++index) {
        nameOffsets[index] = names.Count;
        names.AddRange(System.Text.Encoding.ASCII.GetBytes(sections[index].Name));
        names.Add(0);
      }

      nameOffsets[sections.Count] = names.Count;
      names.AddRange(".shstrtab\0"u8.ToArray());
      sections.Add((".shstrtab", 3, 0, 0, names.ToArray(), names.Count, 0, 0, 0));

      var headerSize = this._wide ? 64 : 52;
      var positions = new int[sections.Count];
      var position = headerSize;
      for (var index = 1; index < sections.Count; ++index) {
        position = (position + 7) & ~7;
        positions[index] = position;
        position += sections[index].Bytes.Length;
      }

      var programSize = this._wide ? 56 : 32;
      var programs = (position + 7) & ~7;
      var sectionSize = this._wide ? 64 : 40;
      var sectionHeaders = programs + this._segments.Count * programSize;
      var data = new byte[sectionHeaders + sections.Count * sectionSize];

      "\u007fELF"u8.CopyTo(data);
      data[4] = this._wide ? (byte)2 : (byte)1;
      data[5] = big ? (byte)2 : (byte)1;
      data[6] = 1;
      this.Put16(data, 16, type);
      this.Put16(data, 18, machine);
      this.Put32(data, 20, 1);
      if (this._segments.Count > 0)
        this.PutWord(data, this._wide ? 32 : 28, programs);
      this.PutWord(data, this._wide ? 40 : 32, sectionHeaders);
      this.Put32(data, this._wide ? 48 : 36, this.Flags);
      this.Put16(data, this._wide ? 52 : 40, headerSize);
      this.Put16(data, this._wide ? 54 : 42, programSize);
      this.Put16(data, this._wide ? 56 : 44, this._segments.Count);
      this.Put16(data, this._wide ? 58 : 46, sectionSize);
      this.Put16(data, this._wide ? 60 : 48, sections.Count);
      this.Put16(data, this._wide ? 62 : 50, sections.Count - 1);

      for (var index = 0; index < this._segments.Count; ++index) {
        var (segmentType, section, address, fileSize, memorySize) = this._segments[index];
        var at = programs + index * programSize;
        this.Put32(data, at, segmentType);
        if (this._wide) {
          this.Put32(data, at + 4, 4);
          this.PutWord(data, at + 8, positions[section]);
          this.PutWord(data, at + 16, address);
          this.PutWord(data, at + 24, address);
          this.PutWord(data, at + 32, fileSize);
          this.PutWord(data, at + 40, memorySize);
        } else {
          this.PutWord(data, at + 4, positions[section]);
          this.PutWord(data, at + 8, address);
          this.PutWord(data, at + 12, address);
          this.PutWord(data, at + 16, fileSize);
          this.PutWord(data, at + 20, memorySize);
          this.Put32(data, at + 24, 4);
        }
      }

      for (var index = 1; index < sections.Count; ++index) {
        var (_, sectionType, flags, address, bytes, size, link, info, entry) = sections[index];
        bytes.CopyTo(data, positions[index]);
        var at = sectionHeaders + index * sectionSize;
        var word = this._wide ? 8 : 4;
        this.Put32(data, at, nameOffsets[index]);
        this.Put32(data, at + 4, sectionType);
        this.PutWord(data, at + 8, flags);
        this.PutWord(data, at + 8 + word, address);
        this.PutWord(data, at + 8 + 2 * word, sectionType == 8 ? 0 : positions[index]);
        this.PutWord(data, at + 8 + 3 * word, size);
        this.Put32(data, at + 8 + 4 * word, link);
        this.Put32(data, at + 12 + 4 * word, info);
        this.PutWord(data, at + 16 + 4 * word, 1);
        this.PutWord(data, at + 16 + 5 * word, entry);
      }

      return data;
    }

    private void PutWord(byte[] data, int offset, long value) {
      if (!this._wide)
        this.Put32(data, offset, unchecked((int)value));
      else if (big)
        BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(offset), value);
      else
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(offset), value);
    }

    private void Put16(byte[] data, int offset, int value) {
      if (big)
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), (ushort)value);
      else
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)value);
    }

    private void Put32(byte[] data, int offset, int value) {
      if (big)
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);
      else
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
    }

  }

}
