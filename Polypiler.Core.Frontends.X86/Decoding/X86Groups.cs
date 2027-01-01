using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Iced.Intel;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.Frontends.X86;

/// <summary>Protected32 mnemonic membership and support policy from the embedded instruction table.</summary>
public static class X86Groups {

  private sealed record Group(string Name, bool Opaque, string[] Names, string[] FeaturePrefixes);

  private static readonly Group[] _groups = ReadTable();
  private static readonly Dictionary<string, Group> _byName = _groups.ToDictionary(group => group.Name, StringComparer.Ordinal);
  private static readonly Dictionary<string, Group> _byMnemonic = _groups
    .SelectMany(group => group.Names.Select(mnemonic => (mnemonic, group)))
    .ToDictionary(pair => pair.mnemonic, pair => pair.group, StringComparer.Ordinal);
  private static readonly Group[] _featureGroups = _groups.Where(group => group.FeaturePrefixes.Length > 0).ToArray();
  private static readonly Lazy<Dictionary<string, Group>> _featureMnemonics = new(ReadFeatureMnemonics);

  /// <summary>The group assigned to a mnemonic by the protected32 table.</summary>
  public static string? Of(X86Mnemonic mnemonic)
    => _byMnemonic.TryGetValue(mnemonic.Name, out var group) ? group.Name : _featureMnemonics.Value.GetValueOrDefault(mnemonic.Name)?.Name;

  internal static (string Name, bool Opaque)? Classify(in Instruction instruction, X86Mnemonic mnemonic,
      ImmutableArray<X86Operand> operands, ReadOnlySpan<byte> prefixes) {
    Group? group;
    if (prefixes.Contains((byte)0x67)) {
      group = _byName["legacy-addressing"];
    } else if (instruction.HasLockPrefix) {
      group = _byName["atomic"];
    } else if (instruction.SegmentPrefix is Register.FS or Register.GS || instruction.IsJmpFar || instruction.IsCallFar
        || instruction.IsJmpFarIndirect || instruction.IsCallFarIndirect || IsSegmentRegister(instruction)) {
      group = _byName["segment"];
    } else if (mnemonic.Name == "enter" && operands[1] is X86Operand.Immediate { Value: > 0 }) {
      group = _byName["legacy"];
    } else if (IsSystemRegister(instruction)) {
      group = _byName["system"];
    } else if (IsString(instruction)) {
      group = _byName[mnemonic.Name.StartsWith("ins", StringComparison.Ordinal) || mnemonic.Name.StartsWith("outs", StringComparison.Ordinal) ? "io-string" : "string"];
    } else if (instruction.Code is Code.Bswap_r16) {
      group = _byName["undefined-result"];
    } else if (mnemonic.Name is "bt" or "bts" or "btr" or "btc" && instruction.Op0Kind == OpKind.Memory && instruction.Op1Kind == OpKind.Register) {
      group = _byName["bit-string"];
    } else if (!_byMnemonic.TryGetValue(mnemonic.Name, out group) || group.Name is "string" or "io-string") {
      // MOVSD and CMPSD also name SSE instructions, which are not string instructions.
      group = FeatureGroup(instruction.CpuidFeatures);
    }
    return group is null ? null : (group.Name, group.Opaque);
  }

  // The string forms address memory through ESI and ES:EDI (or SI and ES:DI).
  private static bool IsString(in Instruction instruction) {
    for (var index = 0; index < instruction.OpCount; ++index)
      if (instruction.GetOpKind(index) is OpKind.MemorySegSI or OpKind.MemorySegESI or OpKind.MemoryESDI or OpKind.MemoryESEDI)
        return true;
    return false;
  }

  private static bool IsSegmentRegister(in Instruction instruction) {
    for (var index = 0; index < instruction.OpCount; ++index)
      if (instruction.GetOpKind(index) == OpKind.Register && instruction.GetOpRegister(index).IsSegmentRegister())
        return true;
    return false;
  }

  private static bool IsSystemRegister(in Instruction instruction) {
    for (var index = 0; index < instruction.OpCount; ++index) {
      if (instruction.GetOpKind(index) != OpKind.Register)
        continue;
      var register = instruction.GetOpRegister(index);
      if (register is >= Register.CR0 and <= Register.CR15 or >= Register.DR0 and <= Register.DR15 or >= Register.TR0 and <= Register.TR7)
        return true;
    }
    return false;
  }

  private static Group? FeatureGroup(CpuidFeature[] features) {
    foreach (var feature in features) {
      var name = feature.ToString();
      foreach (var group in _featureGroups)
        if (group.FeaturePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
          return group;
    }
    return null;
  }

  private static Dictionary<string, Group> ReadFeatureMnemonics() {
    var names = new Dictionary<string, Group>(StringComparer.Ordinal);
    foreach (var code in Enum.GetValues<Code>()) {
      var opcode = code.ToOpCode();
      if (opcode.Mode32 && FeatureGroup(code.CpuidFeatures()) is { } group)
        names.TryAdd(opcode.Mnemonic.ToString().ToLowerInvariant(), group);
    }
    return names;
  }

  private static Group[] ReadTable() {
    using var stream = typeof(X86Groups).Assembly.GetManifestResourceStream("X86Instructions.yaml")!;
    using var reader = new StreamReader(stream);
    var yaml = new YamlStream();
    yaml.Load(reader);
    var root = (YamlMappingNode)yaml.Documents.Single().RootNode;
    var spec = (YamlMappingNode)root["spec"];
    var groups = (YamlSequenceNode)spec["groups"];
    return groups.Children.Cast<YamlMappingNode>().Select(group => new Group(
      ((YamlScalarNode)group["name"]).Value!,
      ((YamlScalarNode)group["policy"]).Value == "opaque",
      Strings(group, "mnemonics"), Strings(group, "featurePrefixes"))).ToArray();
  }

  private static string[] Strings(YamlMappingNode parent, string key)
    => parent.Children.TryGetValue(new YamlScalarNode(key), out var node)
      ? ((YamlSequenceNode)node).Children.Cast<YamlScalarNode>().Select(value => value.Value!).ToArray()
      : [];

}
