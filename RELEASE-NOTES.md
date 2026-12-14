# TLD Mod Manager v1.3.1

## Package verification and download fixes

- See clearer evidence for package identity, file checksums, runtime assembly requirements and dependencies. An eligible release without a published SHA-256 requires approval. A checksum mismatch or unmet mandatory requirement blocks the transfer.
- Identify supported catalog aliases and relocated GitHub releases while retaining the publisher and package checks. Mod Manager distinguishes catalog version tracking from a verified release connection.
- A runtime assembly version difference can display a compatibility warning when the referenced APIs are present. The dialog shows the required and installed versions and explains that runtime compatibility is unconfirmed.
- Stream supported ZIPs up to 512 MiB, with a 2 GiB expanded limit and a 64 MiB DLL limit. Recognized UnityFS raw resources can accompany a mod inside the supported ZIP layout.

## Install and update

Close The Long Dark before manually replacing the DLL. The standalone DLL and ZIP contain the same mod binary. The ZIP also includes offline recovery instructions and the recovery script. Verify downloads with SHA256SUMS.txt.

While a file operation is applying, wait for the helper before selecting Play in Steam. The original Long Largo v1.2.0 archive still requires manual installation because it uses multiple DLLs and a split layout. Follow its publisher's instructions.
