/* Function declarations and definitions: prototypes, variadics, pointers to functions returned. */
int declared(void);
int no_prototype();
int variadic(const char *format, ...);
static int helper(int a, int b) { return a - b; }
int (*choose(int which))(int, int) { (void)which; return helper; }
void (*signal_like(int sig, void (*handler)(int)))(int);
int apply(int (*f)(int, int), int a, int b) { return f(a, b); }
int unnamed_parameters(int, char *, double[]);
int declared(void) { return apply(helper, 1, 2) + choose(0)(3, 4); }
extern inline int extern_inline(int x);
int main(int argc, char **argv) {
  (void)argv;
  return declared() + argc;
}
