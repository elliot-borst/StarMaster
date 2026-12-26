# Security Policy

## Supported versions

Only the **latest release** of StarMaster gets security fixes. StarMaster updates itself automatically
(on launch and every 15 minutes), so a fix ships as a new release and reaches users without them doing anything.

| Version | Supported |
|---|---|
| Latest release | ✅ |
| Anything older | ❌ (please update) |

## Reporting a vulnerability

**Please don't open a public issue for a security problem.**

Report it privately through GitHub: go to the
[Security tab](https://github.com/elliot-borst/StarMaster/security) and click **Report a vulnerability**.
Only the maintainer can see the report.

Please include:
- the StarMaster version and Windows version
- steps to reproduce, or a proof of concept
- what an attacker could do with it

## What to expect

- An acknowledgement within **7 days**.
- An assessment and a plan for a fix as soon as the issue is confirmed.
- A fixed release, then a published GitHub Security Advisory crediting you (unless you'd rather stay anonymous).

This is a one-person hobby project, so please allow reasonable time before disclosing publicly. I aim for
**90 days at most**, and much less for anything serious.

## Scope

In scope:
- the StarMaster application and its installer (`StarMaster-Setup.exe`)
- the **automatic updater** (checking for, downloading and silently installing new releases). Anything that
  could make it install something other than an official release is treated as serious.
- the Backup/Restore, StarStrings installer, `user.cfg` and shader-cache tools, where a crafted file or
  download could make them write outside the intended folders

Out of scope:
- vulnerabilities in Star Citizen itself (report those to Cloud Imperium Games) or in third-party mods such
  as StarStrings (report those to their authors)
- issues that need an attacker to already have admin rights on the PC
