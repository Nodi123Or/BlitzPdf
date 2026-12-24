#!/usr/bin/env bash
# Checks the PDF/A and PDF/UA samples with veraPDF (in Docker). The samples are written by the tests
# (StandardsSampleFilesTests) to the temporary folder; the folder can be given as the first argument.
#
#   dotnet test -c Release && tools/validate-standards.sh
set -u
folder="${1:-${TMPDIR:-/tmp}/blitzpdf-standards}"
image="${VERAPDF_IMAGE:-verapdf/cli:latest}"
failed=0

check() { # profile, files that must conform to it
  local profile="$1"; shift
  local files=()
  for name in "$@"; do
    if [ ! -f "$folder/$name.pdf" ]; then
      echo "MISSING $name.pdf"
      failed=1
      continue
    fi
    files+=("$name.pdf")
  done
  [ ${#files[@]} -eq 0 ] && return
  # One line per file: PASS or FAIL. Anything else (a crash, no output) counts as a failure too.
  local report
  report="$(MSYS_NO_PATHCONV=1 docker run --rm -v "$folder:/data:ro" -w /data "$image" --flavour "$profile" --format text "${files[@]}")"
  echo "$report"
  if [ "$(grep -c '^PASS' <<<"$report")" -ne "${#files[@]}" ]; then
    echo "Not every file conforms to $profile."
    failed=1
  fi
}

check 2b sample-2b
check 2u sample-2u edge-2u
check 2a sample-2a sample-2a-ua1
check 3b sample-3b
check 3u sample-3u
check 3a sample-3a sample-3a-ua1 edge-3a-ua1
check ua1 sample-ua1 sample-2a-ua1 sample-3a-ua1 edge-3a-ua1

[ $failed -eq 0 ] && echo "All samples conform."
exit $failed
