@Layer.core @EndToEnd
Feature: Lift a known Batch pipeline
  Scenario: FINDSTR preserves a matching input line
    Given a Batch script pipes "alpha" to the declared literal FINDSTR adapter
    When the native and translated scripts run separately
    Then both emit the bytes "alpha\r\n" and return status 0

  Scenario: An unknown stage is refused
    Given a Batch script pipes to a program without a declared adapter
    When the script is lifted
    Then a diagnostic identifies that stage and no file is emitted
