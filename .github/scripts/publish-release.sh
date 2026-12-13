#!/usr/bin/env bash
set -euo pipefail

tag="v$RELEASE_VERSION"
asset="hoyotool-$tag-win-x64.zip"
repo="repos/$GITHUB_REPOSITORY"
test -s "artifacts/$asset"

# Reserve the tag before publishing. A retry may reuse only the same commit.
if ! gh api --method POST "$repo/git/refs" -f ref="refs/tags/$tag" -f sha="$RELEASE_COMMIT" --silent; then
  tagged_commit=$(gh api "$repo/commits/refs%2Ftags%2F$tag" --jq .sha)
  if [[ "$tagged_commit" != "$RELEASE_COMMIT" ]]; then
    echo "::error::Tag $tag already points to $tagged_commit"
    exit 1
  fi
fi

flags=()
if [[ "$RELEASE_VERSION" == *-* ]]; then
  flags+=(--prerelease --latest=false)
fi

if release=$(gh release view "$tag" --json isDraft,assets); then
  if [[ $(jq -r .isDraft <<< "$release") == true ]]; then
    # Resume an interrupted upload while the release is still a draft.
    gh release upload "$tag" "artifacts/$asset" --clobber
    gh release edit "$tag" --draft=false "${flags[@]}"
  else
    jq -e --arg name "$asset" 'any(.assets[]; .name == $name and .state == "uploaded" and .size > 0)' <<< "$release" >/dev/null || {
      echo "::error::Published release $tag is missing $asset"
      exit 1
    }
    echo "$tag is already published."
  fi
else
  gh release create "$tag" "artifacts/$asset" --verify-tag --title "米哈游工具箱 $tag" --generate-notes "${flags[@]}"
fi
