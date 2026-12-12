@Layer.core
Feature: The vectorization guide
  Scenario: The guide covers every strategy and is indexed
    Given docs/architecture/VECTORIZATION.md
    When its headings are read
    Then it has the headings "Native SIMD", "Vector<T>", "WebAssembly SIMD", "SWAR", "Retro" and "Scalar"
    And DocumentationChecks.LinkErrors returns no missing target for it and docs/README.md

  Scenario: A missing strategy is caught
    Given a fixture copy without "SWAR"
    When its headings are read
    Then the check names "SWAR"

  Scenario: A dangling link is caught
    Given a fixture copy linking "../optimizations/O0020-missing.md"
    When its links are checked
    Then the finding names "../optimizations/O0020-missing.md"

  Scenario: Every strategy states the five legality conditions
    Given docs/architecture/VECTORIZATION.md
    When the conditions of every strategy are read
    Then each strategy states "Independence", "Exceptions", "Ordered effects", "Reductions" and "Floating point"
    And floating-point reductions are never reassociated by default
