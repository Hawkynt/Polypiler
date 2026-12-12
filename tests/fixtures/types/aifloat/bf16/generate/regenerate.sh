#!/usr/bin/env bash
# Regenerates ../vectors.tsv from ml_dtypes: run with a python3 that has ml_dtypes and numpy installed
# (pip install ml_dtypes numpy), then reseal with `polypiler-tooling integrity seal`.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
python="${PYTHON:-python3}"
"$python" -I "$here/generate.py" "$here/../vectors.tsv"
"$python" -I -c "import ml_dtypes, numpy, sys; print('python', sys.version.split()[0], 'ml_dtypes', ml_dtypes.__version__, 'numpy', numpy.__version__)" > "$here/versions.txt"
