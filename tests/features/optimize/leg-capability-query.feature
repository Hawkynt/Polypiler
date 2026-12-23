@Layer.core
Feature: The capability query of a target profile

  One query answers what a target profile can do with an operation (ADR 0302, #2200): whether it can
  express it at all, computes it natively, or through a helper of the IR library or a sequence. It is
  built from the backend's legalization and check, and its Native answers are those of the probe the
  optimizer asked before.

  Scenario Outline: Levels of a rotate
    Given the backend <target> with profile <profile>
    When the capability query is asked for RotateLeft of u32
    Then Native is <native>
    And Legalizable names <helper>

    Examples:
      | target     | profile | native | helper       |
      | csharp     | net10.0 | true   | none         |
      | csharp     | net2.0  | false  | RotateLeft32 |
      | javascript | es2022  | false  | RotateLeft32 |

  Scenario: A volatile store is not representable in Batch
    Given the batch backend with profile dos622
    When the capability query is asked for a volatile store of u8
    Then Representable is false

  Scenario: The query agrees with the old probe
    Given every intrinsic and binary operator over u8, u16, u32, u64, i32 and i64
    When the query and RuleTarget.Legalized are asked for csharp net10.0 and javascript es5
    Then their Native answers are equal for every pair
