# Self-update release validation

Use a disposable Steam test installation or a backed-up test profile. Keep the original DLL and UserData independently recoverable.

## v1.4.3 to v1.4.4 release gate

1. Save the official v1.4.3 asset and its published SHA-256. Freeze the v1.4.4 candidate, distribution ZIP, and checksums. Record the Steam test profile's DLL, mod, settings, and save hashes.
2. For a local preview, start the original v1.4.3 DLL in a disposable Steam profile. Supply the v1.4.4 version, exact asset name, size and frozen SHA-256 in the preview snapshot. If a test-only transport supplies candidate bytes, restrict it to that exact asset and keep package verification enabled. Remove all preview hooks before using the public channel. Record preview metadata, download, confirmation, and replacement as separate results.
3. Rehearse offline recovery with the packaged script and a verified v1.4.3 backup. Confirm the restored DLL hash and preserve settings. Keep the recovery ZIP with the release candidate.
4. After release approval, publish the exact tested bytes and verify the public assets against the frozen checksums. With a clean cache and the official v1.4.3 DLL, use **Refresh → Update → Confirm Update → Restart Game**. Verify the helper applied the expected hash, Steam launched the process, and the first main menu loads v1.4.4. Capture the corresponding journal phases and MelonLoader entry.
5. If the public upgrade fails, check whether it stops at catalog selection, download, verification, application, or launch. Preserve the published artifact and logs, pause follow-up catalog changes, and compare the failure with the local preview.

Keep the verified preview result separate from the public GitHub result. The release approval covers step 4 only once the frozen artifact and review evidence are accepted.

## Checks that do not require a new public release

1. Download the official v0.9.0 beta asset and compare its size and SHA-256 with the GitHub release API. Keep the official file byte-for-byte intact.
2. Exercise release selection with recorded metadata plus synthetic stable and pre-release entries. The installed beta can establish identity, but newer previews and ambiguous versions must not be offered as upgrades. The fixture must never feed network data to production installations.
3. Run the exit helper against copies of the installed and candidate DLLs. Verify correct replacement, the original backup digest, bad-digest rejection and preservation of configuration.
4. Test a controlled local update using a newer QA DLL. Confirm Pending Restart, close and restart Steam, and verify the loaded version in the new MelonLoader log.
5. With the game closed, recover the previous DLL using [the offline recovery procedure](../RECOVERY.md). Check the restored digest and settings, then launch and confirm the previous version loads.

These checks isolate release selection, file replacement and restart. They do not demonstrate a complete upgrade from the official GitHub channel. That check requires an eligible newer artifact on the verified release stream. Avoid publishing an unverified stable asset to manufacture a passing result.

## Reversible live activation check

1. Start from the main menu with an empty pending operation queue. Record the Smart Fire Test Kit switch state.
2. Toggle the Test Kit once. Verify a single Pending Restart entry appears with the correct Enable or Disable label. Click Cancel and confirm the switch returns to its original state.
3. Toggle it again and choose Restart Game. On the new main menu, verify the requested state persisted and the pending entry cleared.
4. Toggle it back, restart, and verify the original state and an empty queue. Leave all other switches unchanged.
