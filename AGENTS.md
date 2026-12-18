# Orbs releases

For every release, including Store submissions, push the reviewed application
source and merge it into master through a pull request before publication.
Build and test from a clean checkout of the exact merged commit. Keep unrelated
local changes, credentials and generated packages out of the commit.

Push each platform tag at that build commit and verify its remote SHA. Reuse
the same commit for builds of the same source across platforms. A resubmission
of an unchanged package keeps its tag. Give changed binaries a new version.

Link the full build commit in the GitHub release notes. Verify the tag, release
assets, checksums and live website links after publication. Follow
[the release checklist](build/DOWNLOAD-MANIFEST.txt) for details.
