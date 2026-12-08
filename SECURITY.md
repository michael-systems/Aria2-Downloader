# Security policy

## Reporting

Use [GitHub private vulnerability reporting](https://github.com/michael-systems/Aria2-Downloader/security/advisories/new) for vulnerabilities in the Windows Forms wrapper. Include the wrapper version, aria2 version, Windows version, and reproducible steps. Remove download URLs, account details, credentials, and private paths from any attachments.

For an issue in the aria2 engine, follow [upstream aria2's security reporting guidance](https://github.com/aria2/aria2/security).

## Releases and updates

Compare the published wrapper archive with `SHA256SUMS.txt` from the same GitHub Release. The application authenticates requests to its loopback-only aria2 RPC endpoint with a new random token per engine launch. For engine updates, it requires a published official SHA-256 or SHA-512 checksum and a successful Microsoft Defender scan before replacing `aria2c.exe`.
