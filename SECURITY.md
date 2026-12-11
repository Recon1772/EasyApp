# Security policy

## Supported versions

Only the latest release of EasyStart / EasyFile gets security fixes. Both apps share one version number.
If you can, please check that the problem still happens on the
[latest release](../../releases/latest) before reporting it.

## Reporting a vulnerability

**Please don't report security problems in a public issue, discussion or pull request.**

Report them privately through GitHub instead:

1. Open this repository's [Security tab](../../security), or go straight to
   [Report a vulnerability](../../security/advisories/new).
2. Click **Report a vulnerability**.
3. Fill in the form. Only you and the maintainer can see the report.

Please include:

- the app (EasyStart, EasyFile or Icon Studio) and its version (Settings > About)
- how it's installed (setup.exe, portable zip or `install.ps1`) and your Windows version
- the steps to reproduce it, and what an attacker could do with it
- a proof of concept, if you have one

If the **Report a vulnerability** button doesn't show up, open a public issue that only asks for a private way to
get in touch. Don't put any details in that issue.

## What happens next

- You should get a reply within 7 days.
- Once the problem is confirmed, the fix ships in a new release. The changelog and a GitHub security advisory will
  credit you, unless you'd rather not be named.
- Please wait for the fixed release before talking about the problem in public.

## Scope

In scope: the apps, the installer and portable zip, the bundled plugins, and the release workflow.
Out of scope: third-party plugins you install yourself (see [PLUGINS.md](PLUGINS.md)) and problems that already
need admin access to the PC.
