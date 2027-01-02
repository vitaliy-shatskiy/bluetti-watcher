# Security

## Reporting

Report a vulnerability privately through GitHub's "Report a vulnerability" button on the Security tab of this
repository. Please do not open a public issue for it. Include the version (`/api/health` `version`), what an attacker
needs (a local account, a web page the user visits, a device on the network) and the steps. Expect a first answer
within a week.

## Scope

In scope:

- The HTTP API on `127.0.0.1`: the `Host` guard (DNS rebinding), the guard on every write route (`X-Station: 1`, the
  `Origin` check, no CORS), anything that lets another origin, another user or the network read or change the state.
- The outage schedule address saved from the page: any request it can make other than an https read of that address.
- The cloud token file (`cloud-token.json`): the token leaking into logs, errors, the page or the API; a write that
  could leave it readable to other users or torn.
- Read only toward the station: any path by which the service's Bluetooth reader or the cloud client could send a
  write or control command to the station.
- The installer and the scheduled tasks it registers: the wake task's access list, anything that runs elevated.
- The power-mode scripts: the flag file, its mutex and the tasks they register.
- The update: any way to make the service install, or the elevated step accept, a release that is not signed by this
  project's key, is older than what runs, or differs from what was signed; a request to any address but GitHub's.

Out of scope: an attacker who already runs code as the same Windows user (they can change the config, the scripts and
the data directly), and BLUETTI's cloud service itself. What such an attacker gains beyond that user's rights, through the
admin broker or its update, is in scope.

## Design notes

- The service runs as the logged-on user without elevation; the API binds to `127.0.0.1` only.
- The token file lives in the user's data directory, is written atomically and never printed, logged or served.
- The Bluetooth reader can build only a read request (Modbus function 0x03, under register 2000); its only GATT writes
  are that request and the notification subscription.
- The cloud client calls only the endpoints listed in [design.md](docs/design.md#4-cloud-fallback); the history reader
  throws on any other path before a request is built.

## Updates

How an update is checked and installed: [design.md](docs/design.md#18-self-update).

- **What the signature proves:** that the holder of this project's private key signed this version, this zip (by its size
  and SHA-256) and this date. The exe checks it against the public keys built into it before anything of the download is
  unpacked or run. Before signing, the maintainer's script checks that GitHub built the zip from the tagged commit and
  that the zip's scripts are that commit's.
- **What it does not prove:** that the code is free of defects, or that the commit and the build tools were clean.
- **The keys** are kept outside GitHub, the private half of the spare apart from the first one. Neither is in the
  repository, its secrets or its workflows.
- **A taken GitHub account** cannot make a release that an installed service accepts. It can hide or delete releases, and it
  can offer an older signed release again. The service refuses one that is not higher than the running version or is lower
  than the highest it has ever verified; the automatic switch also refuses one signed over 90 days ago.
- **An install by hand**, by Setup.exe or the zip, has none of this protection: the `.sha256` file lies beside the download,
  and whoever can replace one can replace the other. The build attestation tells more: `gh attestation verify <file> --repo
  vitaliy-shatskiy/bluetti-watcher`.
- **A signed release cannot be revoked.** A bad one is withdrawn and answered by a higher version.
- **A leaked key** stays trusted by every installed exe until it runs a release built without that key. With both private
  keys lost, no update comes through the page any more, and every user installs once by hand.
- **The elevated step** runs only for the admin broker's copy, after the Windows prompt. It starts the exe in Program
  Files, which only administrators can write, takes no argument, and uses only its own admin-only copy of the download,
  checked there again. The service itself is never elevated.
