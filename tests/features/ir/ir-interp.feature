@Layer.core
Feature: Reference interpreter
  IrInterpreter.Run executes a function of the structured tree IR (ADR 0009) and reports what it observed:
  the value, the trap or the diagnostic it ended with, the trace of its effects, the steps it took and its
  probes. The functions are C# methods imported into the IR; an extern method is a foreign function.

  Scenario Outline: Structural control flow computes the selected value
    Given the IR of "public static uint Pick(bool c, uint a, uint b) { uint r; if (c) r = a; else r = b; return r; }"
    When @Pick is interpreted with <c>, 10, 20
    Then the outcome is Returned with value <v> and 5 steps

    Examples:
      | c     | v  |
      | true  | 10 |
      | false | 20 |

  Scenario: A swap reads the values from before it
    Given the IR of "public static int Swap() { int x = 1, y = 2; int i = 0; while (true) { if (i == 1) return x; int t = x; x = y; y = t; i++; } }"
    When @Swap is interpreted
    Then the outcome is Returned with value 2

  Scenario: An external call is traced through its model
    Given the IR of "[System.Runtime.InteropServices.DllImport(\"vic2\")] static extern void poke(ushort a, byte v); public static void F() { poke(53280, 0); poke(53281, 6); }"
    And poke modelled as a Device.Write:vic2 event
    When @F is interpreted
    Then the trace is "Device.Write:vic2 53280 0" followed by "Device.Write:vic2 53281 6"

  Scenario: An endless loop ends at the step budget
    Given the IR of "public static void Spin() { while (true) { } }"
    And MaxSteps 1000
    When @Spin is interpreted
    Then the outcome is Aborted with PLY0121 after exactly 1000 steps

  Scenario: A call to an unmodelled external aborts
    Given the IR of "[System.Runtime.InteropServices.DllImport(\"m\")] static extern uint mystery(); public static uint F() => mystery();"
    When @F is interpreted
    Then the outcome is Aborted with PLY0123 naming "@mystery"
    And the trace contains no event

  Scenario: The probes report frame depth and allocations
    Given the IR of "public static uint Pick(bool c, uint a, uint b) => c ? a : b; public static uint Outer() => Pick(true, 10, 20);"
    When @Pick is interpreted with true, 10, 20
    Then MaxFrameDepth is 1 and Allocations is 0
    When @Outer is interpreted
    Then MaxFrameDepth is 2 and Allocations is 0

  Scenario: Wrong arguments are refused
    Given the IR of "public static uint Pick(bool c, uint a, uint b) => c ? a : b;"
    When @Pick is interpreted with true, 10
    Then the outcome is Aborted with PLY0122 after exactly 0 steps
