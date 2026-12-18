# Code signing for AI Monitor: two options

Signing tells Windows and antivirus programs who published a file and that nobody changed it afterwards. Unsigned,
new files are what machine-learning scanners distrust most. Nothing has been signed up for; this note compares the
options. Checked 16 Dec 2026; read the official pages again before applying, because terms change.

## 1. SignPath Foundation (free, for open-source projects)

Source: signpath.org (terms, about and apply pages).

* **Cost:** free for open-source projects.
* **Who is shown as publisher:** "SignPath Foundation", not you. The Foundation is the certificate holder.
* **Conditions (from their terms):**
  * an OSI-approved open-source license for all of the code, no commercial dual-licensing, and no proprietary parts
    (system libraries are fine);
  * the project must be actively maintained and **already released** in the form that would be signed, with its
    features described on the download page;
  * binaries must be **built automatically from the public source repository** in a way that can be verified (in
    practice, a GitHub Actions build), and every release is approved by hand before it is signed;
  * **multi-factor authentication** for everyone on the project, on SignPath and on GitHub;
  * defined roles (authors, reviewers, approvers). How a one-person project fills these isn't spelled out;
  * a "code signing policy" section on the project's home page, with the wording "Free code signing provided by
    SignPath.io, certificate by SignPath Foundation", the team roles, and a privacy statement;
  * a check of the project's reputation (no fixed number of stars or users is given). They can turn a project down.
* **What AI Monitor would need first:** a public GitHub repository with an OSI license, a first public release, a
  GitHub Actions build that produces the release, and the policy section in the README. Also check the licenses of
  bundled parts (see the README's third-party table) against the "no proprietary parts" rule.

## 2. Microsoft Artifact Signing (formerly Trusted Signing), Basic plan

Source: learn.microsoft.com/azure/artifact-signing (overview, quickstart) and the Azure pricing page.

* **Cost:** about **US$9.99 a month** for the Basic plan (5,000 signatures a month, one certificate profile of each
  kind). Billing starts when the account is created. The US pricing page didn't show the figure when checked, but
  regional pages did, so confirm it in the Azure portal.
* **Who is shown as publisher:** **your own legal name** (from your ID), with city, state and country. No email or
  street address is shown.
* **Who can use it as an individual:** individual developers **in the United States or Canada** only.
* **What it needs:**
  * an Azure subscription, with a billing account whose type is **"Individual"**. The legal name and address on it
    must match your government ID;
  * identity validation in the Azure portal, done through a trusted ID-check partner (AU10TIX). This uses a
    government-issued photo ID, a phone number and email PIN, and Microsoft Authenticator (Verified ID). Microsoft's
    page doesn't spell out a face check, but these ID checks usually include a selfie, so expect one. Validation takes
    from 1 to 30 business days;
  * a signing step in the build (for example, `dotnet sign` or SignTool with the Artifact Signing plug-in).
* **Note:** Microsoft's overview still calls the service "public preview". SmartScreen reputation and certificate
  lifetime weren't stated on the pages read.

## Which fits better

| | SignPath Foundation | Artifact Signing (Basic) |
|---|---|---|
| Cost | free | about US$10 / month |
| Publisher name shown | SignPath Foundation | your own name |
| Needs the code public, open-source, already released | yes | no |
| Needs a CI build from the public repo | yes | no (can sign on this PC) |
| ID / face check | no (MFA only) | yes (government ID through AU10TIX) |
| Can be refused | yes (reputation review) | only if the ID check fails |
| Time to start | after the repo is public and released, plus their review | 1 to 30 business days of validation |

**For a free, open-source AI Monitor, SignPath Foundation fits better.** It costs nothing, and its conditions (a
public repo, an OSI license, CI builds, MFA) are what a public open-source project should have anyway. The catch is
timing: it can only start once the repository is public and has a first release, and they review the project before
accepting it.

**Artifact Signing is the faster, surer route if you want signed builds before going public, or under your own
name.** It costs about $10 a month and needs the ID check, with the billing account set to "Individual". It works as
long as you're in the US or Canada.

A sensible order: publish the repo with a license, set up a GitHub Actions release build, then apply to SignPath. Use
Artifact Signing only if SignPath turns the project down or takes too long.
