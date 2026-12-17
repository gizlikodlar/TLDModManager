#!/bin/sh

set -eu

account_name=gizlikodlar
account_id=30573598
# GitHub maps this exact address to the account for both roles on commit 77daab0.
noreply_email=30573598+gizlikodlar@users.noreply.github.com
expected_identity="$account_name <$noreply_email>"

fail() {
    printf 'Publication identity check failed: %s\n' "$1" >&2
    exit 1
}

check_commit_identity() {
    for role in AUTHOR COMMITTER; do
        identity=$(git var "GIT_${role}_IDENT") || fail "Git could not resolve the $role identity."
        case "$identity" in
            "$expected_identity "*) ;;
            *) fail "Git $role must be $expected_identity." ;;
        esac
    done
}

check_release_identity() {
    commit=$(git rev-parse --verify --end-of-options "${1}^{commit}") || fail 'The release ref must resolve to a commit.'
    identities=$(git show -s --no-notes --no-show-signature --format='%an <%ae>%n%cn <%ce>' "$commit") || fail 'Git could not read the release commit identities.'
    expected_identities=$(printf '%s\n%s' "$expected_identity" "$expected_identity")
    [ "$identities" = "$expected_identities" ] || fail "Both identities on release commit $commit must be $expected_identity."

    publisher=$(gh api --hostname github.com user --jq '[.login, (.id | tostring)] | @tsv') || fail 'GitHub could not verify the active CLI account.'
    expected_publisher=$(printf '%s\t%s' "$account_name" "$account_id")
    [ "$publisher" = "$expected_publisher" ] || fail "The active GitHub account must be $account_name (ID $account_id)."

    printf 'Verified release commit %s and GitHub publisher %s.\n' "$commit" "$account_name"
}

if [ "${0##*/}" = prepare-commit-msg ]; then
    check_commit_identity
elif [ "$#" -eq 1 ] && [ "$1" = commit ]; then
    check_commit_identity
elif [ "$#" -eq 2 ] && [ "$1" = release ]; then
    check_commit_identity
    check_release_identity "$2"
else
    fail 'Usage: sh .github/scripts/verify-publication-identity.sh commit | release <commit-or-tag>'
fi
