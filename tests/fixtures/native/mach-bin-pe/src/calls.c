__declspec(noinline) int helper(int left, int right) {
  return left + right;
}

int (*helper_pointer)(int, int) = helper;
volatile int state[1024];

int start(void) {
  return helper(20, 22) + state[0];
}
