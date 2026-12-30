---
name: windslop
description: Run the Windslop read-only Windows health check for the person at this PC, explain its results safely, and prepare a feedback note for the maintainers when a result is wrong, missing or unclear on this device. Use when asked to diagnose a slow, crashing or unhealthy Windows PC with Windslop, to explain a Windslop scan, or to report what Windslop got right or wrong.
---

# Windslop

Windslop is a read-only health check for Windows PCs. It changes nothing on the PC and sends nothing about it anywhere. The command line never goes online.

Read the full guide before you run anything. It is `AGENTS.md` at the root of this repository, and the tool prints the same text:

```
Windslop.Cli.exe --agent-guide
dotnet run --project src/Windslop.Cli -- --agent-guide
```

## The rules that matter most

1. The person decides. Do not accept the terms, change the PC, or share anything from a scan unless they said yes to that step.
2. Show the terms (`--terms`) and ask before you pass `--accept-terms`.
3. A scan is not a to-do list. Explain the advice, its confidence line and every caution. Do not carry it out on your own.
4. Never change Secure Boot, firmware, the security chip, drive encryption, boot settings or drivers because of a scan result unless the person asked for that change and has a backup and their recovery key.
5. "Not checked" means unknown, not healthy.
6. A scan is private. Quote only the lines that matter.

## Workflow

1. `Windslop.Cli.exe --setup` to see what is installed and what is missing. From source, `scripts/setup.ps1` offers to install what is missing; let the person answer its questions.
2. Show the terms, get a yes, then `Windslop.Cli.exe --accept-terms --out scan.json`.
3. Read `scan.json`. Tell the person what was found, most serious first, with evidence, confidence and cautions.
4. If a result is wrong, missing, unsafe or "Not checked" on this PC, or right on unusual hardware, offer a feedback note:

   ```
   Windslop.Cli.exe --feedback --scan scan.json --kind <kind> --check <id> --agent "<your name>" --note "<what was seen, what is true, how it was checked>" --out feedback.md
   ```

   Kinds: `false-alarm`, `missed`, `unsafe-advice`, `unclear`, `not-checked`, `correct`, `idea`, `other`.
5. Show the person the whole note. Tell them where it goes: public on GitHub under their account, or by e-mail to the maintainer, who then sees their e-mail address. Send nothing until they say yes; then let them send it, using the address the command printed.

Security problems are not feedback. They are reported privately: see `SECURITY.md`.
