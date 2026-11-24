#!/usr/bin/env bash
# Pins every `uses: owner/repo@<tag>` in .github/workflows to the full commit SHA of that tag (kept as a trailing
# comment), so a moved or hijacked tag cannot change what CI runs. Needs the GitHub CLI (`gh auth login`) and network.
# Run once, review the diff, commit. Dependabot (github-actions ecosystem) keeps the SHAs current afterwards.
set -euo pipefail

cd "$(dirname "$0")/../workflows"

grep -hoE 'uses:\s*[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+@[A-Za-z0-9_.-]+' *.yml | sed -E 's/uses:\s*//' | sort -u | while read -r ref; do
  action="${ref%@*}"
  tag="${ref#*@}"
  [[ "$tag" =~ ^[0-9a-f]{40}$ ]] && continue
  repo=$(printf '%s' "$action" | cut -d/ -f1,2)
  # Annotated tags point to a tag object: dereference to the commit.
  sha=$(gh api "repos/$repo/git/ref/tags/$tag" --jq '.object.sha')
  type=$(gh api "repos/$repo/git/ref/tags/$tag" --jq '.object.type')
  if [ "$type" = "tag" ]; then sha=$(gh api "repos/$repo/git/tags/$sha" --jq '.object.sha'); fi
  echo "$action@$tag -> $sha"
  # Replace the reference and drop the TODO marker.
  sed -i -E "s|(uses:\s*)${action}@${tag}(\s*#\s*TODO pin SHA)?|\1${action}@${sha} # ${tag}|" *.yml
done
