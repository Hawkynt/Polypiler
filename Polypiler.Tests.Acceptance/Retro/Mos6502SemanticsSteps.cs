using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Interpreter;
using Polypiler.Tests.Retro.Mos6502;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The steps of <c>tests/features/retro/isa-6502-sem-core.feature</c> (#1027): a state of the profile
/// <c>mos6502</c> with <c>PC</c> = <c>0xC000</c>, <c>SP</c> = <c>0xFF</c>, every other register 0 and every
/// flag clear unless a step says otherwise; instructions run through <see cref="Mos6502Stepper"/>, which
/// decodes, expands, verifies and interprets them.
/// </summary>
[Binding, Scope(Feature = "MOS 6502 instruction semantics (core set)")]
public sealed partial class Mos6502SemanticsSteps {

  private const ushort Start = 0xC000;
  private const string Assignments = @"((?:[A-Z]+|mem\[0x[0-9A-F]{4}\]) = \w+(?:(?:, | and )(?:[A-Z]+|mem\[0x[0-9A-F]{4}\]) = \w+)*)";

  private static readonly string[] _flags = ["N", "V", "D", "I", "Z", "C"];

  private readonly List<Action<MachineState>> _setup = [];
  private readonly DiagnosticBag _sink = new();
  private MachineState? _state;
  private MachineState? _first;

  [GeneratedRegex(@"([A-Z]+|mem\[0x([0-9A-F]{4})\]) = (\w+)")]
  private static partial Regex Assignment();

  private static ulong Number(string text) => text.StartsWith("0x", StringComparison.Ordinal)
    ? ulong.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
    : ulong.Parse(text, CultureInfo.InvariantCulture);

  private static IEnumerable<(string Name, ushort? Address, ulong Value)> Parse(string text)
    => Assignment().Matches(text).Select(match => (match.Groups[1].Value, match.Groups[2].Success ? (ushort?)Number("0x" + match.Groups[2].Value) : null, Number(match.Groups[3].Value)));

  private MachineState Build(params (ushort Address, string Hex)[] code) {
    var state = Mos6502Stepper.State(Start);
    foreach (var setup in this._setup)
      setup(state);
    foreach (var (address, hex) in code)
      state.Bytes(address, hex);
    return state;
  }

  private static ulong? Read(MachineState state, string name, ushort? address) => address is { } at
    ? state.Memory.Read(at)
    : _flags.Contains(name) ? (state.Flag(name) is { } flag ? (flag ? 1UL : 0) : null) : state.Register(name == "S" ? "SP" : name);

  private static void Check(MachineState state, string assignments) {
    foreach (var (name, address, value) in Parse(assignments))
      Assert.That(Read(state, name, address), Is.EqualTo(value), name);
  }

  [Given("^" + Assignments + "$")]
  public void Given(string assignments) {
    foreach (var (name, address, value) in Parse(assignments))
      this._setup.Add(state => {
        if (address is { } at)
          state.Memory.Write(at, (byte)value);
        else if (_flags.Contains(name))
          state.SetFlag(name, value != 0);
        else
          state.SetRegister(name == "S" ? "SP" : name, value);
      });
  }

  [Given("^S = (0x[0-9A-F]{2}) and the bytes \"([0-9A-F ]+)\" at (0x[0-9A-F]{4}) and \"([0-9A-F ]+)\" at (0x[0-9A-F]{4})$")]
  public void Program(string s, string first, string firstAddress, string second, string secondAddress) {
    this.Given("S = " + s);
    this._setup.Add(state => state.Bytes((ushort)Number(firstAddress), first).Bytes((ushort)Number(secondAddress), second));
  }

  [Given(@"^S = (0x[0-9A-F]{2}) and the flags N=([01]) V=([01]) D=([01]) I=([01]) Z=([01]) C=([01])$")]
  public void Flags(string s, int n, int v, int d, int i, int z, int c)
    => this.Given($"S = {s}, N = {n}, V = {v}, D = {d}, I = {i}, Z = {z} and C = {c}");

  [Given("^the decoded instruction \"([0-9A-F ]+)\"$")]
  public void Decoded(string hex) => this._setup.Add(state => state.Bytes(Start, hex));

  [When("^the instruction \"([0-9A-F ]+)\" is expanded and interpreted$")]
  public void Interpret(string hex) {
    this._state = this.Build((Start, hex));
    Assert.That(Mos6502Stepper.Step(this._state).Execution.Diagnostics, Is.Empty);
  }

  [When("^two instructions are interpreted starting at (0x[0-9A-F]{4})$")]
  public void InterpretTwo(string address) {
    this._first = this.Build();
    this._first.SetRegister("PC", Number(address));
    Mos6502Stepper.Step(this._first);
    this._state = this.Build();
    this._state.SetRegister("PC", Number(address));
    Mos6502Stepper.Step(this._state);
    Mos6502Stepper.Step(this._state);
  }

  [When("^the core semantics are asked to expand it without the arithmetic extension registered$")]
  public void ExpandAlone() => Mos6502Stepper.Expand(this.Build(), Start, this._sink);

  [Then("^" + Assignments + "$")]
  public void Then(string assignments) => Check(this._state!, assignments);

  [Then("^after the first " + Assignments + "$")]
  public void AfterFirst(string assignments) => Check(this._first!, assignments);

  [Then("^after the second " + Assignments + "$")]
  public void AfterSecond(string assignments) => Check(this._state!, assignments);

  [Then("^the diagnostic (PLY\\d{4}) is reported with \"([^\"]+)\"$")]
  public void Reported(string code, string message)
    => Assert.That(this._sink.Items.Select(each => (each.Code, each.Message)), Has.Some.Matches<(string Code, string Message)>(each => each.Code == code && each.Message.EndsWith(message, StringComparison.Ordinal)));

}
