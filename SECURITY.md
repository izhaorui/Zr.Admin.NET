# Security Policy

Thank you for helping keep ZR.Admin.NET secure. If you discover a potential security vulnerability, please report it privately as described below instead of opening a public issue.

## Supported Versions

This project does not maintain semantic version numbers or regular releases. Security updates are provided against the latest code on the `main` branch. Historical tags are outdated snapshots and are no longer supported.

| Branch / snapshot | Supported |
| ----------------- | --------- |
| `main` (latest code) | ✅ Supported |
| Other branches, historical tags and snapshots | ❌ Not supported |

> Target frameworks: .NET 8 / .NET 10 (see `TargetFrameworks` in `ZR.Admin.WebApi.csproj`).
> Always deploy from the latest `main` commit; security advisories will reference the fixing commit.

## Reporting a Vulnerability

**Recommended: GitHub Private Vulnerability Reporting**

1. Open the repository's [Security page](https://github.com/izhaorui/Zr.Admin.NET/security)
2. Click **Report a vulnerability** (or go directly to [New security advisory](https://github.com/izhaorui/Zr.Admin.NET/security/advisories/new))
3. Fill in the details and submit

This is a private channel visible only to repository maintainers, so you can communicate with us before a fix is published.

If you contact us through another channel, please use the contact information on the repository homepage or [official documentation](https://www.izhaorui.cn/doc), and avoid disclosing vulnerability details publicly.

## What to Include

To help us reproduce and fix the issue quickly, please include as much of the following as possible:

- **Affected scope**: affected branch / commit, target framework (.NET 8 or .NET 10), database type
- **Vulnerability type**: e.g. SQL injection, broken access control / data-scope bypass, authentication bypass, file upload, path traversal, information disclosure
- **Reproduction steps**: request method, path, request body, required permissions or role, expected vs. actual result
- **Impact**: potential consequences (data leakage, privilege escalation, denial of service, etc.)
- **Optional**: suggested fix, PoC script (make sure it contains no real credentials)

Please do not include real production data, account passwords, keys or tokens in your report.

## Our Process

1. **Acknowledge**: we will evaluate and reply as soon as possible (usually within 3–7 business days)
2. **Fix**: once confirmed, we will collaborate with the reporter in the private channel and agree on a disclosure timeline
3. **Release**: the fix is merged into `main` and documented in a GitHub Security Advisory with affected scope, fixing commit and credits
4. **Disclosure**: the advisory is published after the fix is available; if vulnerability details have already been disclosed publicly, we will prioritize publishing the fix and a corresponding note

## Scope

The following are generally not considered security vulnerabilities:

- Behavior that requires super-administrator privileges to trigger
- Issues in outdated or unmaintained third-party components where the current code already provides mitigations
- Issues that only occur in a developer's local environment or in debug mode without default configuration (e.g. an unauthenticated demo environment)
- Hardening suggestions without a clear exploitation path, such as missing security headers or cookie attributes (feel free to open a regular issue instead)

## Credits

We will credit reporters in the security advisory (please note in your report if you prefer to remain anonymous).
