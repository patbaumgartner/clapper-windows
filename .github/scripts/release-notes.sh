#!/usr/bin/env bash
# Checks that a tag matches the project version and has a changelog section, writes that section
# to notes.md, and prints "version=X.Y.Z" for the workflow.
#
#   bash .github/scripts/release-notes.sh v0.3.0
set -euo pipefail

tag=$1
version=${tag#v}
base=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)

if [ "$version" != "$base" ]; then
  echo "Tag $tag does not match version $base in Directory.Build.props" >&2
  exit 1
fi

awk -v heading="## [$version]" '
  index($0, heading) == 1 { inside = 1; next }
  /^## \[/ || /^\[.*\]: / { inside = 0 }
  inside
' CHANGELOG.md > notes.md

if ! grep -q '[^[:space:]]' notes.md; then
  echo "CHANGELOG.md has no section for $version" >&2
  exit 1
fi

echo "version=$version"
