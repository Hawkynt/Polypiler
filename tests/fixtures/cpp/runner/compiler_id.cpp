// Returns 1 when built by clang and 0 otherwise: the two compilers disagree on purpose.
int compiler_id() {
#ifdef __clang__
  return 1;
#else
  return 0;
#endif
}
