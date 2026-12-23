// The probe of the toolchain `doctest` (tooling/toolchains.lock): preprocessed with the macros of the
// vendored header, this prints "doctest <major>.<minor>.<patch>" on one line.
#define POLYPILER_PASTE(major, minor, patch) major ## . ## minor ## . ## patch
#define POLYPILER_VERSION(major, minor, patch) POLYPILER_PASTE(major, minor, patch)
doctest POLYPILER_VERSION(DOCTEST_VERSION_MAJOR, DOCTEST_VERSION_MINOR, DOCTEST_VERSION_PATCH)
