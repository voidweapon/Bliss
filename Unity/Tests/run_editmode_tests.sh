#!/bin/sh
set -eu

python3 "$(dirname "$0")/run_editmode_tests.py" "$@"
