@Layer.core
Feature: Translation validation of rewrites

  With OptimizerOptions.ValidateRewrites, every rewrite of a rule or a pass is checked where it happened
  (#2240): each changed expression of a pure, loop-free region is encoded before and after with the
  encoding of SmtRecognitionProver and Z3 decides whether the two agree for all inputs. A refutation over
  the parameters of the function is PLY0309 with its counterexample; a solver that gives up records the
  rewrite as tested. O0001 does not reassociate, so the fold is that of a constant operand.

  Scenario: A correct fold is validated
    Given the expression "x + (1 - 1)" over u32
    When O0001 folds it with rewrite validation on
    Then the validator reports "proved" for the rewrite

  Scenario: A wrong rewrite is caught
    Given a test rule that rewrites "x / 2" over i32 to "x >> 1"
    When it runs with rewrite validation on
    Then PLY0309 is reported with a counterexample x = -1

  Scenario: Validation never changes the output
    Given every prototype fixture
    When it is translated with and without rewrite validation
    Then the outputs are identical
