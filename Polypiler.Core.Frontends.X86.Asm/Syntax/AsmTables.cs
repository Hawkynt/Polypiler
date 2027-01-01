using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.Frontends.X86.Asm.Syntax;

/// <summary>The kinds of register the operand grammar tells apart.</summary>
public enum AsmRegisterKind {

  /// <summary>A general-purpose register of 8, 16, 32 or 64 bits.</summary>
  General,

  /// <summary>A segment register: <c>es cs ss ds fs gs</c>.</summary>
  Segment,

  /// <summary>The instruction pointer <c>rip</c>, which only addresses memory.</summary>
  InstructionPointer,

}

/// <summary>A register: its width in bits, its kind and whether only 64-bit mode has it.</summary>
/// <param name="Width">The width in bits.</param>
/// <param name="Kind">The kind.</param>
/// <param name="LongModeOnly">Whether only <c>bits 64</c> has it: the 64-bit registers, <c>r8</c>-<c>r15</c> in every width, <c>spl bpl sil dil</c> and <c>rip</c>.</param>
public sealed record AsmRegister(int Width, AsmRegisterKind Kind, bool LongModeOnly);

/// <summary>
/// The names of the operand grammar: the mnemonic table, the registers, the prefixes and size
/// keywords, and the names outside the accepted subset. All of them are matched without regard to
/// case. The mnemonics are the decoder's group table (<c>spec/binary/x86/instructions.yaml</c>, the
/// verified subset) read as it stands, with the alternate mnemonics Intel's SDM volume 2 lists for
/// the same opcodes of Jcc, SETcc, CMOVcc and LOOPcc.
/// </summary>
public static class AsmTables {

  /// <summary>The alternate condition mnemonics of the SDM (Jcc, SETcc, CMOVcc: "Jump if Condition Is Met"), each with the condition it spells.</summary>
  private static readonly (string Alternate, string Condition)[] _conditionAliases = [
    ("nbe", "a"), ("nb", "ae"), ("nc", "ae"), ("c", "b"), ("nae", "b"), ("na", "be"), ("z", "e"), ("nle", "g"),
    ("nl", "ge"), ("nge", "l"), ("ng", "le"), ("nz", "ne"), ("po", "np"), ("pe", "p")
  ];

  /// <summary>The mnemonics, in lower case.</summary>
  public static FrozenSet<string> Mnemonics { get; } = LoadMnemonics();

  /// <summary>The registers by lower-case name.</summary>
  public static FrozenDictionary<string, AsmRegister> Registers { get; } = BuildRegisters();

  /// <summary>The instruction prefixes NASM writes as words: <c>rep repe repz repne repnz lock</c>.</summary>
  public static FrozenSet<string> Prefixes { get; } = new[] { "rep", "repe", "repz", "repne", "repnz", "lock" }.ToFrozenSet(StringComparer.Ordinal);

  /// <summary>The size keywords of the subset.</summary>
  public static FrozenSet<string> Sizes { get; } = new[] { "byte", "word", "dword", "qword" }.ToFrozenSet(StringComparer.Ordinal);

  /// <summary>
  /// The names of NASM's language outside the accepted subset (NASM manual 3.2, chapters 7 and 8):
  /// directives and pseudo-instructions, the larger size keywords and the operators of segments.
  /// </summary>
  public static FrozenSet<string> RefusedWords { get; } = new[] {
    "incbin", "struc", "endstruc", "istruc", "iend", "at", "absolute", "common", "default", "cpu", "float", "warning", "static", "required",
    "sectalign", "alignb", "use16", "use32", "use64", "dt", "do", "dy", "dz", "rest", "reso", "resy", "resz", "tword", "oword", "yword", "zword",
    "far", "seg", "wrt", "strict", "abs"
  }.ToFrozenSet(StringComparer.Ordinal);

  /// <summary>The words of the grammar's own directives and operand keywords.</summary>
  private static readonly FrozenSet<string> _keywords = new[] {
    "bits", "org", "section", "segment", "global", "extern", "align", "db", "dw", "dd", "dq", "resb", "resw", "resd", "resq", "equ", "times",
    "ptr", "short", "near", "rel"
  }.ToFrozenSet(StringComparer.Ordinal);

  /// <summary>Whether a lower-case name is a register of a file outside the subset: the FPU stack, MMX, SSE/AVX, mask, control, debug, test and bound registers.</summary>
  public static bool IsRefusedRegister(string name) {
    ArgumentNullException.ThrowIfNull(name);
    return Numbered(name, "st", 7) || Numbered(name, "mm", 7) || Numbered(name, "xmm", 31) || Numbered(name, "ymm", 31) || Numbered(name, "zmm", 31)
      || Numbered(name, "k", 7) || Numbered(name, "cr", 15) || Numbered(name, "dr", 15) || Numbered(name, "tr", 7) || Numbered(name, "bnd", 3);
  }

  private static bool Numbered(string name, string stem, int last) {
    if (!name.StartsWith(stem, StringComparison.Ordinal))
      return false;

    var digits = name[stem.Length..];
    return digits.Length is 1 or 2 && digits.All(AsmLexer.IsDigit) && (digits.Length == 1 || digits[0] != '0')
      && int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) <= last;
  }

  /// <summary>Whether a lower-case name is one of the grammar's words, so that no symbol may be spelled so.</summary>
  public static bool IsReserved(string name)
    => Mnemonics.Contains(name) || Registers.ContainsKey(name) || Prefixes.Contains(name) || Sizes.Contains(name) || RefusedWords.Contains(name)
      || _keywords.Contains(name) || IsRefusedRegister(name);

  private static FrozenSet<string> LoadMnemonics() {
    using var stream = typeof(AsmTables).Assembly.GetManifestResourceStream("X86Instructions.yaml")!;
    using var reader = new StreamReader(stream);
    var yaml = new YamlStream();
    yaml.Load(reader);
    var root = (YamlMappingNode)yaml.Documents[0].RootNode;
    var groups = (YamlSequenceNode)((YamlMappingNode)root.Children[new YamlScalarNode("spec")]).Children[new YamlScalarNode("groups")];
    var mnemonics = new HashSet<string>(StringComparer.Ordinal);
    foreach (var group in groups.Children.Cast<YamlMappingNode>()) {
      if (group.Children.TryGetValue(new YamlScalarNode("mnemonics"), out var list))
        mnemonics.UnionWith(((YamlSequenceNode)list).Children.Select(node => ((YamlScalarNode)node).Value!));
    }

    foreach (var (alternate, condition) in _conditionAliases)
      foreach (var stem in new[] { "j", "set", "cmov" })
        if (mnemonics.Contains(stem + condition))
          mnemonics.Add(stem + alternate);

    mnemonics.Add("loopz");
    mnemonics.Add("loopnz");
    return mnemonics.ToFrozenSet(StringComparer.Ordinal);
  }

  private static FrozenDictionary<string, AsmRegister> BuildRegisters() {
    var registers = new Dictionary<string, AsmRegister>(StringComparer.Ordinal);
    void Add(int width, bool longMode, params string[] names) {
      foreach (var name in names)
        registers[name] = new AsmRegister(width, AsmRegisterKind.General, longMode);
    }

    Add(8, false, "al", "cl", "dl", "bl", "ah", "ch", "dh", "bh");
    Add(8, true, "spl", "bpl", "sil", "dil");
    Add(16, false, "ax", "cx", "dx", "bx", "sp", "bp", "si", "di");
    Add(32, false, "eax", "ecx", "edx", "ebx", "esp", "ebp", "esi", "edi");
    Add(64, true, "rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi");
    for (var number = 8; number <= 15; number++) {
      Add(64, true, $"r{number}");
      Add(32, true, $"r{number}d");
      Add(16, true, $"r{number}w");
      Add(8, true, $"r{number}b");
    }

    foreach (var name in new[] { "es", "cs", "ss", "ds", "fs", "gs" })
      registers[name] = new AsmRegister(16, AsmRegisterKind.Segment, false);

    registers["rip"] = new AsmRegister(64, AsmRegisterKind.InstructionPointer, true);
    return registers.ToFrozenDictionary(StringComparer.Ordinal);
  }

}
