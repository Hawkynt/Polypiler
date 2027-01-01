using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// The text form of a DIR function, and back: <see cref="Parse"/> reads every text <see cref="Print"/>
/// writes into a function that prints as the same text.
/// <para>
/// <code>
/// fn sum(n: i32) -> i32 {
/// entry: jump loop(0, 0)
/// loop(i: i32, s: i32):
///   c = lt.i32 i, n
///   branch c, body(), exit(s)
/// body():
///   s2 = add.i32 s, i
///   i2 = add.i32 i, 1
///   jump loop(i2, s2)
/// exit(r: i32): return r
/// }
/// </code>
/// The entry block comes first and takes the parameters of the function; every other block lists its
/// parameters. An instruction is <c>name = operation.type operands</c>, or <c>operation operands</c> when
/// it has no result; the type of a binary or a unary operator is that of its operands, of every other
/// operation that of its result. A constant is written inline, with <c>:type</c> where its position
/// does not fix its type. A block of a terminator alone is written on one line.
/// </para>
/// </summary>
public static class DirText {

  /// <summary>The text of a function.</summary>
  /// <param name="function">The function; every block has a terminator and every type a text form (<see cref="DirSyntax.IsWritable"/>).</param>
  /// <returns>The text, lines separated by <c>\n</c>, without a newline at the end.</returns>
  /// <exception cref="InvalidOperationException">A block has no terminator.</exception>
  /// <exception cref="ArgumentException">A type or an operation has no text form.</exception>
  public static string Print(DirFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return new Printer(function).Print();
  }

  /// <summary>The function a text describes.</summary>
  /// <param name="text">The text, as <see cref="Print"/> writes it; line breaks may be <c>\n</c> or <c>\r\n</c>.</param>
  /// <returns>The function.</returns>
  /// <exception cref="DirException">The text is not valid: <c>PLY4106</c> with the line and the reason.</exception>
  public static DirFunction Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return new Parser(text).Function();
  }

  private sealed class Printer(DirFunction function) {

    private readonly Dictionary<DirValue, string> _values = [];
    private readonly Dictionary<DirBlock, string> _blocks = [];
    private readonly HashSet<string> _takenValues = [];
    private readonly HashSet<string> _takenBlocks = [];
    private int _nextValue;
    private int _nextBlock;

    public string Print() {
      foreach (var block in function.Blocks) {
        if (function.NameOf(block) is { } blockName)
          this._takenBlocks.Add(blockName);
        foreach (var value in function.ParametersOf(block).Concat(function.InstructionsOf(block)))
          if (function.NameOf(value) is { } valueName)
            this._takenValues.Add(valueName);
      }

      foreach (var block in function.Blocks) {
        _ = this.Name(block);
        foreach (var value in function.ParametersOf(block).Concat(function.InstructionsOf(block).Where(value => function.TypeOf(value) != IrType.Void)))
          _ = this.Name(value);
      }

      var text = new StringBuilder();
      text.Append("fn ").Append(function.Name).Append('(').Append(this.Parameters(function.Entry)).Append(')');
      if (function.ReturnType != IrType.Void)
        text.Append(" -> ").Append(DirSyntax.TypeName(function.ReturnType));
      text.Append(" {");

      foreach (var block in function.Blocks) {
        text.Append('\n').Append(this.Name(block));
        if (block != function.Entry)
          text.Append('(').Append(this.Parameters(block)).Append(')');
        text.Append(':');

        var terminator = function.TerminatorOf(block) ?? throw new InvalidOperationException($"The block '{this.Name(block)}' of '{function.Name}' has no terminator.");
        var instructions = function.InstructionsOf(block);
        if (instructions.Count == 0) {
          text.Append(' ').Append(this.Terminator(terminator));
          continue;
        }

        foreach (var value in instructions)
          text.Append("\n  ").Append(this.Instruction(function.InstructionOf(value)));
        text.Append("\n  ").Append(this.Terminator(terminator));
      }

      return text.Append("\n}").ToString();
    }

    private string Parameters(DirBlock block)
      => string.Join(", ", function.ParametersOf(block).Select(parameter => $"{this.Name(parameter)}: {DirSyntax.TypeName(function.TypeOf(parameter))}"));

    private string Instruction(DirInstruction instruction) {
      var name = DirSyntax.NameOf(instruction.Operation);
      if (instruction.Operation is DirCall call) {
        var call_ = $"{name}{this.Typed(instruction.Type)} @{call.Callee}({this.Operands(instruction.Arguments, _ => null)})";
        return instruction.Type == IrType.Void ? call_ : $"{this.Name(instruction.Result)} = {call_}";
      }

      var named = DirSyntax.NamesItsOperands(instruction.Operation) && instruction.Arguments.Count > 0 ? function.TypeOf(instruction.Arguments[0]) : instruction.Type;
      var operands = this.Operands(instruction.Arguments, position => DirSyntax.ExpectedOperand(instruction.Operation, named, position));
      var head = instruction.Type == IrType.Void && !DirSyntax.NamesItsOperands(instruction.Operation) ? name : $"{this.Name(instruction.Result)} = {name}.{DirSyntax.TypeName(named)}";
      return operands.Length == 0 ? head : $"{head} {operands}";
    }

    private string Typed(IrType type) => type == IrType.Void ? "" : "." + DirSyntax.TypeName(type);

    private string Operands(IReadOnlyList<DirValue> values, Func<int, IrType?> expected)
      => string.Join(", ", values.Select((value, position) => this.Operand(value, expected(position))));

    private string Operand(DirValue value, IrType? expected) {
      if (function.KindOf(value) != DirValueKind.Constant)
        return this.Name(value);

      var type = function.TypeOf(value);
      var literal = DirSyntax.Literal(type, function.ConstantBits(value));
      return type == expected || (expected is null && type == IrType.Bool) ? literal : $"{literal}:{DirSyntax.TypeName(type)}";
    }

    private string Edge(DirEdge edge) {
      var parameters = function.ParametersOf(edge.Target);
      return $"{this.Name(edge.Target)}({this.Operands(edge.Arguments, position => position < parameters.Count ? function.TypeOf(parameters[position]) : null)})";
    }

    private string Terminator(DirTerminator terminator) => terminator switch {
      DirJump jump => "jump " + this.Edge(jump.Target),
      DirBranch branch => $"branch {this.Operand(branch.Condition, IrType.Bool)}, {this.Edge(branch.Then)}, {this.Edge(branch.Else)}",
      DirSwitch @switch => $"switch {this.Operand(@switch.Value, null)}, "
        + string.Concat(@switch.Cases.Select(@case => $"{@case.Label.ToString(CultureInfo.InvariantCulture)}: {this.Edge(@case.Edge)}, "))
        + $"default: {this.Edge(@switch.Default)}",
      DirIndirectJump indirect => $"indirect_jump {this.Operand(indirect.Target, null)} -> "
        + (indirect.Targets is { } targets ? $"[{string.Join(", ", targets.Select(this.Edge))}]" : "unresolved"),
      DirReturn { Value: { } value } => "return " + this.Operand(value, function.ReturnType),
      DirReturn => "return",
      _ => "trap"
    };

    private string Name(DirValue value) {
      if (this._values.TryGetValue(value, out var known))
        return known;

      var name = function.NameOf(value);
      if (name is null) {
        do
          name = "v" + (this._nextValue++).ToString(CultureInfo.InvariantCulture);
        while (this._takenValues.Contains(name));
      }

      this._values.Add(value, name);
      return name;
    }

    private string Name(DirBlock block) {
      if (this._blocks.TryGetValue(block, out var known))
        return known;

      var name = function.NameOf(block);
      if (name is null) {
        do
          name = "b" + (this._nextBlock++).ToString(CultureInfo.InvariantCulture);
        while (this._takenBlocks.Contains(name));
      }

      this._blocks.Add(block, name);
      return name;
    }

  }

  private sealed record Operand(int Line, string? Name, string? Literal, IrType? Type);

  private sealed record Edge(int Line, string Block, IReadOnlyList<Operand> Arguments);

  private sealed record Instruction(int Line, string? Result, DirOperation Operation, IrType? Named, IReadOnlyList<Operand> Operands);

  private abstract record Terminator;

  private sealed record Jump(Edge Target) : Terminator;

  private sealed record Branch(Operand Condition, Edge Then, Edge Else) : Terminator;

  private sealed record Switch(Operand Value, IReadOnlyList<(long Label, Edge Edge)> Cases, Edge Default) : Terminator;

  private sealed record IndirectJump(Operand Target, IReadOnlyList<Edge>? Targets) : Terminator;

  private sealed record Return(Operand? Value) : Terminator;

  private sealed record Trap : Terminator;

  private sealed record Parameter(int Line, string Name, IrType Type);

  private sealed record Block(int Line, string Name, IReadOnlyList<Parameter> Parameters, IReadOnlyList<Instruction> Instructions, Terminator Terminator);

  private sealed class Parser(string text) {

    private static readonly HashSet<string> _terminators = new(StringComparer.Ordinal) { "jump", "branch", "switch", "indirect_jump", "return", "trap" };

    private int _position;
    private int _line = 1;
    private IrType _returnType = IrType.Void;

    public DirFunction Function() {
      this.SkipLines();
      this.Keyword("fn");
      var name = this.Word("the name of the function");
      this.Expect('(');
      var parameters = this.Parameters();
      this._returnType = this.TryArrow() ? this.Type() : IrType.Void;
      this.Expect('{');

      var blocks = new List<Block>();
      while (true) {
        this.SkipLines();
        if (this.TryChar('}'))
          break;
        if (this.AtEnd)
          throw this.Error("expected a block or '}' but found the end of the text");
        blocks.Add(this.Block(blocks.Count == 0));
      }

      this.SkipLines();
      if (!this.AtEnd)
        throw this.Error($"expected the end of the text after '}}' but found {this.Describe()}");
      if (blocks.Count == 0)
        throw this.Error($"the function '{name}' has no entry block");

      return new Builder(name, this._returnType, parameters, blocks).Build();
    }

    private Block Block(bool entry) {
      this.SkipSpaces();
      var line = this._line;
      var name = this.Word("a block label");
      IReadOnlyList<Parameter> parameters = [];
      if (this.TryChar('(')) {
        if (entry)
          throw this.Error($"the entry block '{name}' takes the parameters of the function, not its own");
        parameters = this.Parameters();
      }

      this.Expect(':');
      var instructions = new List<Instruction>();
      while (true) {
        this.SkipLines();
        var statement = this._line;
        if (this.AtEnd || this.Peek == '}')
          throw this.Error($"the block '{name}' has no terminator");

        var start = this._position;
        var word = this.Word("an instruction or a terminator");
        if (_terminators.Contains(word)) {
          var terminator = this.Terminator(word);
          this.EndOfStatement();
          return new Block(line, name, parameters, instructions, terminator);
        }

        this.SkipSpaces();
        if (this.Peek is ':' or '(') {
          this._position = start;
          throw this.Error($"the block '{name}' has no terminator before the block '{word}'");
        }

        instructions.Add(this.TryChar('=') ? this.Instruction(statement, word, this.Word("an operation")) : this.Instruction(statement, null, word));
        this.EndOfStatement();
      }
    }

    private Instruction Instruction(int line, string? result, string operation) {
      IrType? named = this.TryChar('.') ? this.Type() : null;
      if (operation == DirSyntax.Call) {
        this.Expect('@');
        var callee = this.Word("the name of the function called");
        this.Expect('(');
        return this.Checked(new Instruction(line, result, new DirCall(callee), named, this.Operands(')')), operation);
      }

      if (!DirSyntax.Operations.TryGetValue(operation, out var op))
        throw this.Error($"'{operation}' is not a DIR operation");

      var operands = new List<Operand>();
      if (!this.AtEndOfStatement)
        do
          operands.Add(this.Operand());
        while (this.TryChar(','));
      return this.Checked(new Instruction(line, result, op, named, operands), operation);
    }

    private Instruction Checked(Instruction instruction, string operation) {
      if (DirSyntax.NamesItsOperands(instruction.Operation) && instruction.Named is null)
        throw this.Error($"'{operation}' needs the type of its operands, as '{operation}.i32'");

      var type = instruction.Named is { } named ? DirSyntax.ResultOf(instruction.Operation, named) : IrType.Void;
      if (instruction.Result is { } result && type == IrType.Void)
        throw this.Error($"'{result}' names no value: '{operation}' without a type other than void defines none");
      if (instruction.Result is null && type != IrType.Void)
        throw this.Error($"'{operation}' defines a value of type {type} and needs a name, as 'x = {operation}.{instruction.Named}'");
      return instruction;
    }

    private Terminator Terminator(string keyword) {
      switch (keyword) {
        case "jump":
          return new Jump(this.Edge());
        case "branch": {
          var condition = this.Operand();
          this.Expect(',');
          var then = this.Edge();
          this.Expect(',');
          return new Branch(condition, then, this.Edge());
        }
        case "switch": {
          var value = this.Operand();
          var cases = new List<(long, Edge)>();
          while (true) {
            this.Expect(',');
            this.SkipSpaces();
            if (this.TryKeyword("default")) {
              this.Expect(':');
              return new Switch(value, cases, this.Edge());
            }

            var label = this.Literal();
            if (!long.TryParse(label, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) || label[0] == '+')
              throw this.Error($"'{label}' is not a case label: an integer");
            this.Expect(':');
            cases.Add((number, this.Edge()));
          }
        }
        case "indirect_jump": {
          var target = this.Operand();
          if (!this.TryArrow())
            throw this.Error($"expected '->' and the targets but found {this.Describe()}");
          if (this.TryKeyword("unresolved"))
            return new IndirectJump(target, null);

          this.Expect('[');
          var targets = new List<Edge>();
          if (!this.TryChar(']')) {
            do
              targets.Add(this.Edge());
            while (this.TryChar(','));
            this.Expect(']');
          }
          return new IndirectJump(target, targets);
        }
        case "return":
          return new Return(this._returnType == IrType.Void ? null : this.Operand());
        default:
          return new Trap();
      }
    }

    private Edge Edge() {
      this.SkipSpaces();
      var line = this._line;
      var block = this.Word("a block");
      this.Expect('(');
      return new Edge(line, block, this.Operands(')'));
    }

    private List<Operand> Operands(char close) {
      var operands = new List<Operand>();
      if (this.TryChar(close))
        return operands;
      do
        operands.Add(this.Operand());
      while (this.TryChar(','));
      this.Expect(close);
      return operands;
    }

    private Operand Operand() {
      this.SkipSpaces();
      var line = this._line;
      string literal;
      if (this.Peek is { } c && (char.IsAsciiDigit(c) || c == '-'))
        literal = this.Literal();
      else {
        var word = this.Word("a value");
        if (word is not ("true" or "false" or "inf"))
          return new Operand(line, word, null, null);
        literal = word;
      }

      return new Operand(line, null, literal, this.TryChar(':') ? this.Type() : null);
    }

    private List<Parameter> Parameters() {
      var parameters = new List<Parameter>();
      if (this.TryChar(')'))
        return parameters;
      do {
        this.SkipSpaces();
        var line = this._line;
        var name = this.Word("the name of a parameter");
        this.Expect(':');
        parameters.Add(new Parameter(line, name, this.Type()));
      } while (this.TryChar(','));
      this.Expect(')');
      return parameters;
    }

    private IrType Type() {
      this.SkipSpaces();
      var start = this._position;
      if (DirSyntax.ParseType(text, ref this._position) is not { } type) {
        this._position = start;
        throw this.Error($"expected a type but found {this.Describe()}");
      }
      return type;
    }

    private string Literal() {
      this.SkipSpaces();
      var start = this._position;
      if (this.Peek == '-')
        ++this._position;
      while (this._position < text.Length) {
        var c = text[this._position];
        var exponentSign = c is '+' or '-' && this._position > start && text[this._position - 1] is 'e' or 'E' && !text.AsSpan(start, this._position - start).Contains("0x", StringComparison.Ordinal);
        if (!(char.IsAsciiLetterOrDigit(c) || c == '.' || exponentSign))
          break;
        ++this._position;
      }

      if (this._position > start && text[start..this._position] is var literal && literal != "-")
        return literal;
      this._position = start;
      throw this.Error($"expected a number but found {this.Describe()}");
    }

    private void EndOfStatement() {
      if (!this.AtEndOfStatement)
        throw this.Error($"expected the end of the line but found {this.Describe()}");
    }

    private bool AtEndOfStatement {
      get {
        this.SkipSpaces();
        return this.AtEnd || this.Peek is '\n' or '}';
      }
    }

    private bool AtEnd => this._position >= text.Length;

    private char? Peek => this._position < text.Length ? text[this._position] : null;

    private void SkipSpaces() {
      while (this._position < text.Length && text[this._position] is ' ' or '\t' or '\r')
        ++this._position;
    }

    private void SkipLines() {
      while (this._position < text.Length && text[this._position] is ' ' or '\t' or '\r' or '\n') {
        if (text[this._position] == '\n')
          ++this._line;
        ++this._position;
      }
    }

    private bool TryChar(char expected) {
      this.SkipSpaces();
      if (this.Peek != expected)
        return false;
      ++this._position;
      return true;
    }

    private void Expect(char expected) {
      if (!this.TryChar(expected))
        throw this.Error($"expected '{expected}' but found {this.Describe()}");
    }

    private bool TryArrow() {
      this.SkipSpaces();
      if (this._position + 1 >= text.Length || text[this._position] != '-' || text[this._position + 1] != '>')
        return false;
      this._position += 2;
      return true;
    }

    private bool TryKeyword(string keyword) {
      this.SkipSpaces();
      var start = this._position;
      if (this.TryWord() == keyword)
        return true;
      this._position = start;
      return false;
    }

    private void Keyword(string keyword) {
      if (!this.TryKeyword(keyword))
        throw this.Error($"expected '{keyword}' but found {this.Describe()}");
    }

    private string? TryWord() {
      this.SkipSpaces();
      var start = this._position;
      if (this.Peek is not { } first || !(char.IsAsciiLetter(first) || first == '_'))
        return null;
      while (this._position < text.Length && (char.IsAsciiLetterOrDigit(text[this._position]) || text[this._position] == '_'))
        ++this._position;
      return text[start..this._position];
    }

    private string Word(string what) => this.TryWord() ?? throw this.Error($"expected {what} but found {this.Describe()}");

    private string Describe() {
      this.SkipSpaces();
      if (this.AtEnd)
        return "the end of the text";
      if (text[this._position] == '\n')
        return "the end of the line";
      var end = this._position;
      while (end < text.Length && end - this._position < 20 && !char.IsWhiteSpace(text[end]))
        ++end;
      return $"'{text[this._position..Math.Max(end, this._position + 1)]}'";
    }

    private DirException Error(string reason) => new(DataFlowDiagnostics.SyntaxAt(this._line, reason));

  }

  private sealed class Builder(string name, IrType returnType, IReadOnlyList<Parameter> parameters, IReadOnlyList<Block> blocks) {

    private readonly DirFunction _function = new(name, returnType, blocks[0].Name);
    private readonly Dictionary<string, DirBlock> _blocks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DirValue> _values = new(StringComparer.Ordinal);

    public DirFunction Build() {
      var function = this._function;
      foreach (var parameter in parameters.Concat(blocks.SelectMany(block => block.Parameters)).Where(parameter => parameter.Type == IrType.Void))
        throw Error(parameter.Line, $"the parameter '{parameter.Name}' has type void");

      this._blocks.Add(blocks[0].Name, function.Entry);
      foreach (var parameter in parameters)
        this.Define(parameter.Line, parameter.Name, function.AddParameter(function.Entry, parameter.Type, parameter.Name));

      foreach (var block in blocks.Skip(1)) {
        if (this._blocks.ContainsKey(block.Name))
          throw Error(block.Line, $"the block '{block.Name}' is defined twice");
        var handle = function.AddBlock(block.Name);
        this._blocks.Add(block.Name, handle);
        foreach (var parameter in block.Parameters)
          this.Define(parameter.Line, parameter.Name, function.AddParameter(handle, parameter.Type, parameter.Name));
      }

      var defined = new List<(Instruction Syntax, DirValue Value)>();
      for (var b = 0; b < blocks.Count; ++b)
        foreach (var instruction in blocks[b].Instructions) {
          var type = instruction.Named is { } named ? DirSyntax.ResultOf(instruction.Operation, named) : IrType.Void;
          var value = function.Append(new DirBlock(b), instruction.Operation, type, [], instruction.Result);
          if (instruction.Result is { } result)
            this.Define(instruction.Line, result, value);
          defined.Add((instruction, value));
        }

      foreach (var (instruction, value) in defined) {
        var named = instruction.Named ?? IrType.Void;
        function.SetArguments(value, [.. instruction.Operands.Select((operand, position)
          => this.Value(operand, instruction.Operation is DirCall ? null : DirSyntax.ExpectedOperand(instruction.Operation, named, position)))]);
      }

      for (var b = 0; b < blocks.Count; ++b)
        function.SetTerminator(new DirBlock(b), this.Terminator(blocks[b].Terminator));
      return function;
    }

    private DirTerminator Terminator(Terminator terminator) => terminator switch {
      Jump jump => new DirJump(this.Edge(jump.Target)),
      Branch branch => new DirBranch(this.Value(branch.Condition, IrType.Bool), this.Edge(branch.Then), this.Edge(branch.Else)),
      Switch @switch => new DirSwitch(this.Value(@switch.Value, null), [.. @switch.Cases.Select(@case => new DirSwitchCase(@case.Label, this.Edge(@case.Edge)))], this.Edge(@switch.Default)),
      IndirectJump indirect => new DirIndirectJump(this.Value(indirect.Target, null), indirect.Targets is { } targets ? [.. targets.Select(this.Edge)] : null),
      Return { Value: { } value } => new DirReturn(this.Value(value, returnType)),
      Return => new DirReturn(null),
      _ => DirTrap.Instance
    };

    private DirEdge Edge(Edge edge) {
      if (!this._blocks.TryGetValue(edge.Block, out var target))
        throw Error(edge.Line, $"'{edge.Block}' is not a block");
      var targetParameters = this._function.ParametersOf(target);
      return new DirEdge(target, [.. edge.Arguments.Select((argument, position)
        => this.Value(argument, position < targetParameters.Count ? this._function.TypeOf(targetParameters[position]) : null))]);
    }

    private DirValue Value(Operand operand, IrType? expected) {
      if (operand.Name is { } valueName)
        return this._values.TryGetValue(valueName, out var value) ? value : throw Error(operand.Line, $"'{valueName}' is not defined");

      var literal = operand.Literal!;
      var type = operand.Type ?? expected ?? (literal is "true" or "false" ? IrType.Bool
        : throw Error(operand.Line, $"the type of '{literal}' is not known here; write it as '{literal}:i32' or with its type"));
      if (!DirSyntax.IsConstantType(type))
        throw Error(operand.Line, $"a constant is a truth value or a number, not {type}");
      return DirSyntax.ParseLiteral(type, literal) is { } bits
        ? this._function.Constant(type, bits)
        : throw Error(operand.Line, $"'{literal}' is not a value of {type}");
    }

    private void Define(int line, string valueName, DirValue value) {
      if (DirSyntax.Keywords.Contains(valueName))
        throw Error(line, $"'{valueName}' is a keyword, not a name");
      if (!this._values.TryAdd(valueName, value))
        throw Error(line, $"the value '{valueName}' is defined twice");
    }

    private static DirException Error(int line, string reason) => new(DataFlowDiagnostics.SyntaxAt(line, reason));

  }

}
