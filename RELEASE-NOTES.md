# TLD Mod Manager v1.3.2

## Repository tracking and package review

- Select a DLL when a repository has several eligible assets and no clear match. Manage Mod includes Change Asset. Connections retain their selected file and tag settings, and shared release tags no longer imply that every DLL changed.
- Recognize verified catalog aliases, including catalog links that resolve to a concrete latest release. Separate release tags, mod versions and explicit beta selections remain distinct.
- Package Verification shows the expected and actual DLL versions. For eligible verified packages, Install, Update and Update All require approval when those versions differ. Approval applies to the reviewed package, and the installed mod retains its real DLL version.
- Distinguish an undeclared target game from an incompatible target. Supported catalog evidence and The Long Dark assembly references are required for automatic handling of a package without a game declaration.
- The Mods launcher spinner reflects active operations and clears when the manager is waiting for user approval or a restart.

- Use a short temporary filename when capturing the verified original DLL to avoid an extra Windows path-length failure.

## Limits and recovery

Checksum mismatches, incorrect identities, incompatible game declarations, unmet mandatory dependencies and unsafe package structures remain blocking. Unsupported layouts such as the original Long Largo, Architect, Personality and AutumnComforts packages still require the publisher's manual installation instructions.

Close the game before manual replacement. During a managed change, wait for the helper to finish before selecting Play in Steam. The ZIP includes recovery instructions and the offline recovery script. SHA256SUMS.txt can be used to verify the downloads.
