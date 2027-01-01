@EndToEnd @Layer.rust
Feature: Volatile accesses in Rust
  A load or store through a volatile view (#2048) is a call of ply_volatile_get or ply_volatile_set, which check
  the index as a plain access does and then call core::ptr::read_volatile or write_volatile in the crate's only
  unsafe blocks, each use a line of the unsafe ledger. Unsafe code needs allowUnsafe (#460), so the crate is
  written with unsafe code allowed; its test calls poll on a status whose lowest bit is set.

  Scenario: A polling loop keeps its load
    Given the C++ function "int poll(volatile int* status) { int n = 0; while ((*status & 1) == 0) { n++; } return n; }"
    When it is translated to Rust
    Then every load of *status is a read_volatile in the loop
    And the crate passes Miri
