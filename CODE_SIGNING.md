# Code signing policy

**Status: releases are not signed yet.** EasyApp is preparing to apply to the SignPath Foundation. Until a release says
that it is signed, Windows shows "Unknown publisher"; check a download against the `SHA256SUMS.txt` of its release.

Once the project is accepted, this applies to signed releases:

> Free code signing provided by [SignPath.io](https://signpath.io), certificate by
> [SignPath Foundation](https://signpath.org).

## Roles

The project has one maintainer, who holds every role:

- **Author** (may change the code): [@Recon1772](https://github.com/Recon1772)
- **Reviewer** (reviews every change from anyone else before it is merged): [@Recon1772](https://github.com/Recon1772)
- **Approver** (approves each signing request by hand): [@Recon1772](https://github.com/Recon1772)

## What gets signed

Only files built from this repository by its [release workflow](.github/workflows/release.yml): `EasyStart.exe`,
`EasyFile.exe`, the bundled plugins, the installer and its uninstaller. Third-party components keep their own
signatures, or none; see [Third-party licences](EasyFile/README.md#third-party-licences).

## Privacy

See the [privacy policy](PRIVACY.md).

## Changes to your PC

Every change the apps can make is listed in [What it changes on your PC](README.md#what-it-changes-on-your-pc), and
[Uninstall](README.md#uninstall) says how to undo it.

## Reporting a problem

If a signed file looks wrong or was misused, report it privately as described in [SECURITY.md](SECURITY.md).
