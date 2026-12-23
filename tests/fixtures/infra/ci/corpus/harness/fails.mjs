// One vector that fails: the summary says so and the exit code is 1.
console.log('Demo\t0\tfail\t01\t02');
console.log('1 vectors, 1 failed');
process.exitCode = 1;
