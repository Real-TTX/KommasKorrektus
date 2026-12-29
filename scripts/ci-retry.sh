#!/bin/bash
# For the CI: GitHub and the mirrors of Ubuntu now and then hang, crawl or answer with an error, and a new connection is nearly always fine. So every call to them
# has a time limit and up to three attempts. A copy from MatLauncher tools/linux (docs/LINUX.md); a step loads it with ". scripts/ci-retry.sh".
#
#   retry <seconds> <command…>          the second attempt gets twice the seconds, the third three times
#   create_release <tag> <options…>     gh release create, unless the release is there: an earlier attempt or run may have left it, also as a draft
#   install_packages <packages…>        apt-get update and install

attempts() { # <command or function…>
  local attempt code
  for attempt in 1 2 3; do
    "$@" && return
    code=$? # 124: the time was over
    echo "::warning title=Attempt $attempt of 3 failed (exit code $code)::${*:1:6}" >&2
    [ "$attempt" = 3 ] || sleep $((attempt * 10))
  done
  return "$code"
}
limited() { timeout -k 10 $(($1 * attempt)) "${@:2}"; }

retry() { attempts limited "$@"; }

create_release() { attempts create_once "$@"; }
create_once() { limited 60 gh release view "$1" > /dev/null 2>&1 || limited 60 gh release create "$@"; }

# Only the download has a time limit, dpkg at work must not be stopped. It stands behind sudo: nobody but root can end a program of root.
install_packages() { attempts download_packages "$@" && sudo apt-get install -y -qq "$@" > /dev/null; }
download_packages() { sudo timeout -k 10 60 apt-get update -qq && sudo timeout -k 10 150 apt-get install -y -qq --download-only "$@" > /dev/null; }
