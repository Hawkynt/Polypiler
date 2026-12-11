@Layer.core
Feature: Cost profiles of the prototype targets

  The C# profiles net10.0 and net2.0 and the JavaScript profiles es5 and es2022 ship a cost.yaml (#2201). Its
  numbers come from the cost harness of tests/benchmarks/cost, run by the workflow cost-bench.yml on the
  reference runners; polypiler-tooling cost derive turns the report into the file by one rule, and the key
  source cites the report and the run. A profile prices only the forms its backend emits.

  Scenario Outline: A shipped profile loads and prices the forms it has
    Given the file spec/targets/<language>/<profile>/cost.yaml
    When TargetCostProfile loads it
    Then no PLY0356 is reported
    And the profile prices exactly the forms <forms> for RotateLeft of u32
    And its source is measured and names a report that exists

    Examples:
      | language   | profile | forms                    |
      | csharp     | net10.0 | native, sequence, helper |
      | csharp     | net2.0  | sequence, helper         |
      | javascript | es5     | sequence, helper         |
      | javascript | es2022  | sequence, helper         |

  Scenario: A profile without its benchmark citation is refused
    Given a copy of the es2022 cost.yaml without the key "source"
    When the cost-profile check runs
    Then it reports PLY0356 naming the key path "source"

  Scenario: The derivation turns a report into costs
    Given the report fixture tests/fixtures/optimize/cost/report-sample.json with Add.u32 at 1.0 ns, the empty loop at 0.25 ns and RotateLeft.u32 sequence at 2.0 ns
    When polypiler-tooling cost derive runs on it
    Then RotateLeft.u32 sequence has latency 23
