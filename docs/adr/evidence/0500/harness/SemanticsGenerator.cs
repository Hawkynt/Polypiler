using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Traps;

namespace InstructionDescriptions;

/// <summary>How control leaves a generated fragment.</summary>
internal enum Leave { Next, Goto, Branch, Trap }

/// <summary>A generated fragment: its MachineIR, how it leaves, and the value that names the successor or the branch condition.</summary>
internal sealed record Generated(ImmutableArray<MachineInstruction> Body, Leave Leave, MachineOperand? Successor);

/// <summary>
/// Generates the MachineIR of one decoded instruction from the semantics of option 2: the statements of
/// its mnemonic, with the effective address and operand value of its mode. The language is the one the
/// header of <c>mos6502.semantics.yaml</c> describes; every value is typed u8, u16 or bool.
/// </summary>
internal sealed class SemanticsGenerator(Description description) {

  private static readonly string[] _registers = ["A", "X", "Y", "SP"];
  private static readonly string[] _flags = ["N", "V", "D", "I", "Z", "C"];
  private static readonly (string Flag, int Bit)[] _status = [("C", 0), ("Z", 1), ("I", 2), ("D", 3), ("V", 6), ("N", 7)];

  /// <summary>Whether the description gives the mnemonic a meaning.</summary>
  public bool Knows(string mnemonic) => description.Semantics.ContainsKey(mnemonic);

  public Generated Expand(Decoded decoded) => new Emitter(description, decoded).Run();

  private readonly record struct Typed(MachineOperand Operand, int Bits);

  private sealed class Emitter(Description description, Decoded decoded) {

    private readonly List<MachineInstruction> _body = [];
    private readonly Dictionary<string, Typed> _temps = new(StringComparer.Ordinal);
    private Typed? _address;
    private Typed? _memory;
    private Leave _leave = Leave.Next;
    private MachineOperand? _successor;
    private int _next;
    private List<string> _tokens = [];
    private int _position;

    public Generated Run() {
      foreach (var statement in Statements(description.Semantics[decoded.Row.Mnemonic]))
        this.Statement(statement);
      return new([.. this._body], this._leave, this._successor);
    }

    private IEnumerable<string> Statements(string text) {
      foreach (var raw in text.Split(';').Select(part => part.Trim()).Where(part => part.Length > 0)) {
        var call = raw.IndexOf('(', StringComparison.Ordinal);
        if (call > 0 && description.Macros.TryGetValue(raw[..call], out var macro)) {
          var argument = raw[(call + 1)..^1];
          foreach (var expanded in Statements(macro.Replace("$1", "(" + argument + ")", StringComparison.Ordinal)))
            yield return expanded;
        } else {
          yield return raw;
        }
      }
    }

    private void Statement(string text) {
      this._tokens = Tokenize(text);
      this._position = 0;
      var first = this._tokens[0];
      if (first == "goto") {
        this._position = 1;
        this._successor = this.Expression().Operand;
        this._leave = Leave.Goto;
      } else if (first == "branch") {
        this._position = 1;
        this._successor = this.Expression().Operand;
        this._leave = Leave.Branch;
      } else if (first == "trap") {
        this._body.Add(MachineInstruction.Create(MachineOpcode.MachineTrap, MachineType.Void, null) with { Trap = new(Enum.Parse<MachineTrapKind>(this._tokens[1], true), null, false, null) });
        this._leave = Leave.Trap;
      } else if (this._tokens.Count > 1 && this._tokens[1] == "=") {
        this._position = 2;
        this.Assign(first, this.Expression());
      } else {
        this.Expression();
      }

      if (this._position < this._tokens.Count && first is not "trap")
        throw new FormatException($"unexpected '{this._tokens[this._position]}' in '{text}'");
    }

    private void Assign(string name, Typed value) {
      if (_registers.Contains(name))
        this.Add(MachineOpcode.RegWrite, 8, null, new MachineStorage(name), Fit(value, 8));
      else if (_flags.Contains(name))
        this.Add(MachineOpcode.FlagWrite, 0, null, new MachineStorage(name), Fit(value, 1));
      else if (name == "M")
        this.Store(this.Address(), Fit(value, 8));
      else if (name == "R" && decoded.Row.Mode == "accumulator")
        this.Assign("A", value);
      else if (name == "R")
        this.Assign("M", value);
      else
        this._temps[name] = value;
    }

    // Expressions, lowest precedence first: | ^ & (== != < <=) (<< >>) (+ -) unary.
    private static readonly string[][] _levels = [["|"], ["^"], ["&"], ["==", "!=", "<", "<="], ["<<", ">>"], ["+", "-"]];

    private Typed Expression(int level = 0) {
      if (level == _levels.Length)
        return this.Unary();

      var left = this.Expression(level + 1);
      while (this._position < this._tokens.Count && _levels[level].Contains(this._tokens[this._position])) {
        var op = this._tokens[this._position++];
        var right = this.Expression(level + 1);
        left = this.Binary(op, left, right);
      }

      return left;
    }

    private Typed Unary() {
      var token = this._tokens[this._position++];
      if (token == "!")
        return this.Op(MachineOpcode.Not, 1, Fit(this.Unary(), 1));
      if (token == "(") {
        var inner = this.Expression();
        this.Expect(")");
        return inner;
      }

      if (token[0] == '$')
        return new(new MachineImmediate(ulong.Parse(token.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)), 0);
      if (char.IsAsciiDigit(token[0]))
        return new(new MachineImmediate(ulong.Parse(token, CultureInfo.InvariantCulture)), 0);
      if (this._position < this._tokens.Count && this._tokens[this._position] == "(")
        return this.Call(token);

      return this.Name(token);
    }

    private Typed Name(string name) {
      if (_registers.Contains(name))
        return this.Op(MachineOpcode.RegRead, 8, new MachineStorage(name));
      if (_flags.Contains(name))
        return this.Op(MachineOpcode.FlagRead, 1, new MachineStorage(name));

      return name switch {
        "op" => new(new MachineImmediate(decoded.Operand), 16),
        "NEXT" => new(new MachineImmediate(decoded.Next), 16),
        "EA" => this.Address(),
        "M" => this.Memory(),
        "R" => decoded.Row.Mode == "accumulator" ? this.Name("A") : this.Memory(),
        _ => this._temps.TryGetValue(name, out var temp) ? temp : throw new FormatException($"unknown name '{name}'")
      };
    }

    private Typed Call(string function) {
      this.Expect("(");
      var arguments = new List<Typed>();
      while (this._tokens[this._position] != ")") {
        arguments.Add(this.Expression());
        if (this._tokens[this._position] == ",")
          this._position++;
      }

      this.Expect(")");
      return function switch {
        "w" => this.Widen(arguments[0], 16, MachineOpcode.ZeroExtend),
        "sx" => this.Widen(arguments[0], 16, MachineOpcode.SignExtend),
        "u8" => arguments[0].Bits == 1 ? this.Widen(arguments[0], 8, MachineOpcode.ZeroExtend) : this.Low(arguments[0]),
        "b" => this.Low(arguments[0]),
        "bit" => this.Op(MachineOpcode.Ne, Width(arguments[0]), this.Op(MachineOpcode.And, Width(arguments[0]), arguments[0].Operand, Constant(1UL << (int)Value(arguments[1]))).Operand, Constant(0)) with { Bits = 1 },
        "neg" => this.Op(MachineOpcode.Ne, 16, this.Op(MachineOpcode.And, 16, Fit(arguments[0], 16), Constant(0x8000)).Operand, Constant(0)) with { Bits = 1 },
        "load" => this.Op(MachineOpcode.Load, 8, Fit(arguments[0], 16)),
        "load16" => this.Op(MachineOpcode.Load, 16, Fit(arguments[0], 16)),
        "word" => this.Binary("|", this.Binary("<<", this.Widen(arguments[1], 16, MachineOpcode.ZeroExtend), new(Constant(8), 0)), this.Widen(arguments[0], 16, MachineOpcode.ZeroExtend)),
        "sel" => this.Select(arguments[0], arguments[1], arguments[2]),
        "push" => this.Push(arguments[0]),
        "pull" => this.Pull(),
        "pack" => this.Pack(),
        "unpack" => this.Unpack(arguments[0]),
        _ => throw new FormatException($"unknown function '{function}'")
      };
    }

    private Typed Binary(string op, Typed left, Typed right) {
      var bits = Math.Max(left.Bits, right.Bits);
      if (bits == 0)
        bits = 16;
      var (a, b) = (Fit(left, bits), Fit(right, bits));
      return op switch {
        "+" => this.Op(MachineOpcode.Add, bits, a, b),
        "-" => this.Op(MachineOpcode.Sub, bits, a, b),
        "&" => this.Op(MachineOpcode.And, bits, a, b),
        "|" => this.Op(MachineOpcode.Or, bits, a, b),
        "^" => this.Op(MachineOpcode.Xor, bits, a, b),
        "<<" => this.Op(MachineOpcode.Shl, left.Bits, Fit(left, left.Bits), Fit(right, left.Bits)),
        ">>" => this.Op(MachineOpcode.LShr, left.Bits, Fit(left, left.Bits), Fit(right, left.Bits)),
        "==" => this.Op(MachineOpcode.Eq, bits, a, b) with { Bits = 1 },
        "!=" => this.Op(MachineOpcode.Ne, bits, a, b) with { Bits = 1 },
        "<" => this.Op(MachineOpcode.ULt, bits, a, b) with { Bits = 1 },
        "<=" => this.Op(MachineOpcode.ULe, bits, a, b) with { Bits = 1 },
        _ => throw new FormatException($"unknown operator '{op}'")
      };
    }

    private Typed Select(Typed condition, Typed then, Typed otherwise) {
      var bits = Math.Max(then.Bits, otherwise.Bits);
      return this.Op(MachineOpcode.Select, bits == 0 ? 16 : bits, Fit(condition, 1), Fit(then, bits), Fit(otherwise, bits));
    }

    private Typed Widen(Typed value, int bits, MachineOpcode opcode)
      => value.Operand is MachineImmediate immediate
        ? new(new MachineImmediate(opcode == MachineOpcode.SignExtend && value.Bits == 8 ? (ulong)(long)(sbyte)immediate.Value & 0xFFFF : immediate.Value), bits)
        : this.Op(opcode, bits, value.Operand);

    private Typed Low(Typed value)
      => value.Operand is MachineImmediate immediate ? new(Constant(immediate.Value & 0xFF), 8) : value.Bits == 8 ? value : this.Op(MachineOpcode.Truncate, 8, value.Operand);

    private Typed Address()
      => this._address ??= description.ModeAddress.TryGetValue(decoded.Row.Mode, out var text) ? this.Block(text) : throw new InvalidOperationException($"mode {decoded.Row.Mode} has no address");

    private Typed Memory()
      => this._memory ??= description.ModeValue.TryGetValue(decoded.Row.Mode, out var text) ? this.Block(text) : this.Op(MachineOpcode.Load, 8, Fit(this.Address(), 16));

    /// <summary>A mode's text: statements, the last one the value.</summary>
    private Typed Block(string text) {
      var (tokens, position) = (this._tokens, this._position);
      var parts = text.Split(';').Select(part => part.Trim()).ToArray();
      foreach (var part in parts[..^1])
        this.Statement(part);
      this._tokens = Tokenize(parts[^1]);
      this._position = 0;
      var value = this.Expression();
      (this._tokens, this._position) = (tokens, position);
      return value;
    }

    private Typed Push(Typed value) {
      var stack = this.Name("SP");
      this.Store(this.Op(MachineOpcode.Or, 16, this.Widen(stack, 16, MachineOpcode.ZeroExtend).Operand, Constant(0x0100)), Fit(value, 8));
      this.Add(MachineOpcode.RegWrite, 8, null, new MachineStorage("SP"), this.Op(MachineOpcode.Sub, 8, stack.Operand, Constant(1)).Operand);
      return value;
    }

    private Typed Pull() {
      var stack = this.Op(MachineOpcode.Add, 8, this.Name("SP").Operand, Constant(1));
      this.Add(MachineOpcode.RegWrite, 8, null, new MachineStorage("SP"), stack.Operand);
      return this.Op(MachineOpcode.Load, 8, this.Op(MachineOpcode.Or, 16, this.Widen(stack, 16, MachineOpcode.ZeroExtend).Operand, Constant(0x0100)).Operand);
    }

    private Typed Pack() {
      var packed = new Typed(Constant(0x30), 8);
      foreach (var (flag, bit) in _status)
        packed = this.Binary("|", packed, this.Binary("<<", this.Widen(this.Name(flag), 8, MachineOpcode.ZeroExtend), new(Constant((ulong)bit), 0)));
      return packed;
    }

    private Typed Unpack(Typed status) {
      foreach (var (flag, bit) in _status)
        this.Assign(flag, this.Call1("bit", status, bit));
      return status;
    }

    private Typed Call1(string function, Typed value, int bit)
      => this.Op(MachineOpcode.Ne, 8, this.Op(MachineOpcode.And, 8, Fit(value, 8), Constant(1UL << bit)).Operand, Constant(0)) with { Bits = 1 };

    private void Store(Typed address, MachineOperand value) => this.Add(MachineOpcode.Store, 8, null, Fit(address, 16), value);

    private Typed Op(MachineOpcode opcode, int bits, params MachineOperand[] operands) {
      var name = $"g{decoded.Address:X4}_{this._next++}";
      this.Add(opcode, bits, name, operands);
      var resultBits = opcode is MachineOpcode.Eq or MachineOpcode.Ne or MachineOpcode.ULt or MachineOpcode.ULe ? 1 : bits;
      return new(new MachineValue(name), resultBits);
    }

    private void Add(MachineOpcode opcode, int bits, string? result, params MachineOperand[] operands)
      => this._body.Add(MachineInstruction.Create(opcode, bits == 0 ? MachineType.Void : MachineType.Of(bits), result, operands));

    private void Expect(string token) {
      if (this._tokens[this._position++] != token)
        throw new FormatException($"expected '{token}'");
    }

    private static int Width(Typed value) => value.Bits == 0 ? 16 : value.Bits;

    private static ulong Value(Typed value) => ((MachineImmediate)value.Operand).Value;

    private static MachineImmediate Constant(ulong value) => new(value);

    private static MachineOperand Fit(Typed value, int bits) => value.Operand is MachineImmediate immediate
      ? new MachineImmediate(bits >= 64 ? immediate.Value : immediate.Value & ((1UL << bits) - 1))
      : value.Bits == bits || value.Bits == 0 ? value.Operand : throw new FormatException($"a {value.Bits}-bit value where {bits} bits are needed");

    private static List<string> Tokenize(string text) {
      var tokens = new List<string>();
      for (var index = 0; index < text.Length;) {
        var character = text[index];
        if (char.IsWhiteSpace(character)) {
          index++;
        } else if (char.IsAsciiLetterOrDigit(character) || character is '$' or '_') {
          var start = index++;
          while (index < text.Length && (char.IsAsciiLetterOrDigit(text[index]) || text[index] == '_'))
            index++;
          tokens.Add(text[start..index]);
        } else {
          var two = index + 1 < text.Length ? text.Substring(index, 2) : "";
          var op = two is "==" or "!=" or "<=" or "<<" or ">>" ? two : character.ToString();
          tokens.Add(op);
          index += op.Length;
        }
      }

      return tokens;
    }

  }

}
