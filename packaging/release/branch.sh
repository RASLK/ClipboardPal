#!/usr/bin/env bash
# Resolve the release branch candidate and reserve its tag only after CI passes.
set -euo pipefail

mode=${1:?Pass plan or reserve}
case "$mode" in
  plan|reserve) ;;
  *) echo 'Pass plan or reserve.' >&2; exit 2 ;;
esac

commit=$(git rev-parse HEAD)
if [[ "$mode" == reserve ]]; then
  git fetch origin --prune '+refs/tags/*:refs/tags/*'
fi
git merge-base --is-ancestor "$commit" origin/main || {
  echo 'Release a commit that has been merged into main.' >&2
  exit 1
}
all_tags=$(git tag --list)
commit_tags=$(git tag --points-at "$commit")
tag=$(python3 -B packaging/release/packages.py next-tag \
  --project src/ClipboardPal.App/ClipboardPal.App.csproj "$all_tags" "$commit_tags")

if grep -Fxq "$tag" <<< "$commit_tags"; then
  status=$(python3 -B packaging/release/publish.py "$tag" "$commit")
  if [[ "$status" == published ]]; then
    echo "$tag is already published for this commit."
    exit 0
  fi
else
  remote_release=$(git ls-remote origin refs/heads/release)
  if [[ "$remote_release" != "$commit"$'\t'refs/heads/release ]]; then
    echo 'A newer release branch tip superseded this push.'
    exit 0
  fi
  if [[ "$mode" == reserve ]]; then
    git push origin "$commit:refs/tags/$tag"
  fi
fi

if [[ "$mode" == plan ]]; then
  echo 'ready=true' >> "$GITHUB_OUTPUT"
else
  echo "tag=$tag" >> "$GITHUB_OUTPUT"
  echo "version=${tag#v}" >> "$GITHUB_OUTPUT"
fi
