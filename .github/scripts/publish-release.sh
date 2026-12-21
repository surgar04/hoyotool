#!/usr/bin/env bash
set -euo pipefail

tag="v$RELEASE_VERSION"
asset="hoyotool-$tag-win-x64.zip"
manifest="hoyotool-$tag-win-x64.update.json"
repo="repos/$GITHUB_REPOSITORY"
test -s "artifacts/$asset"
test -s "artifacts/$manifest"
size=$(stat -c %s "artifacts/$asset")
sha=$(sha256sum "artifacts/$asset" | cut -d ' ' -f 1)
manifest_size=$(stat -c %s "artifacts/$manifest")
manifest_sha=$(sha256sum "artifacts/$manifest" | cut -d ' ' -f 1)
jq -e --arg version "$RELEASE_VERSION" --arg asset "$asset" --arg sha "$sha" --argjson size "$size" \
  '.schemaVersion == 1 and .product == "HoYoTool" and .runtime == "win-x64" and .version == $version and .asset == $asset and .sha256 == $sha and .size == $size' \
  "artifacts/$manifest" >/dev/null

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

verify_assets() {
  local release_data
  release_data=$(gh api "$repo/releases/$(gh release view "$tag" --json databaseId --jq .databaseId)")
  jq -e --arg asset "$asset" --arg manifest "$manifest" --arg sha "sha256:$sha" --arg manifest_sha "sha256:$manifest_sha" \
    --argjson size "$size" --argjson manifest_size "$manifest_size" \
    'any(.assets[]; .name == $asset and .state == "uploaded" and .size == $size and ((.digest // $sha) == $sha)) and
     any(.assets[]; .name == $manifest and .state == "uploaded" and .size == $manifest_size and ((.digest // $manifest_sha) == $manifest_sha))' \
    <<< "$release_data" >/dev/null
}

if release=$(gh release view "$tag" --json isDraft,assets); then
  if [[ $(jq -r .isDraft <<< "$release") == true ]]; then
    # Resume an interrupted upload while the release is still a draft.
    gh release upload "$tag" "artifacts/$asset" "artifacts/$manifest" --clobber
    verify_assets
    gh release edit "$tag" --draft=false "${flags[@]}"
  else
    # Rebuilding the same commit need not produce byte-identical ZIP timestamps. Keep published assets immutable.
    jq -e --arg asset "$asset" --arg manifest "$manifest" \
      'any(.assets[]; .name == $asset and .state == "uploaded" and .size > 0) and any(.assets[]; .name == $manifest and .state == "uploaded" and .size > 0)' \
      <<< "$release" >/dev/null || { echo "::error::Published release $tag has missing assets"; exit 1; }
    echo "$tag is already published."
  fi
else
  # Draft first so the updater never sees a release whose archive or checksum is still uploading.
  gh release create "$tag" --verify-tag --title "HoYoTool $tag" --generate-notes --draft "${flags[@]}"
  gh release upload "$tag" "artifacts/$asset" "artifacts/$manifest"
  verify_assets
  gh release edit "$tag" --draft=false "${flags[@]}"
fi
