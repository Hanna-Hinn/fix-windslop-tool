# Windslop: guide for AI assistants

This guide is for an AI assistant (a coding agent, a chat assistant with a terminal, or similar) that runs Windslop for a person. People are welcome to read it too: nothing here is secret. It is kept out of the app window because the window is for people.

`Windslop.Cli --agent-guide` prints this text. The same file ships next to the app as `AGENTS.md`.

## What Windslop is

A read-only health check for Windows PCs. It reads logs and settings, and reports about 20 checks with evidence, a confidence line and advice. It changes nothing on the PC and sends nothing about it anywhere. The command line never goes online. The app window can look for a new version of Windslop on GitHub, and only when the person asks for it or switched that on. It is early software: a result can be wrong on hardware it has not met. Finding those cases is the reason this guide exists.

Where it is going: the final goal of the project is a tool that applies fixes and updates on the PC automatically, to repair what it finds and improve the system and its performance in the way the person wants, without turning off Windows Update and without side effects. That part does not exist yet. The current step is to gather information and make the diagnosis reliable across many devices, and your feedback notes are part of that. Do not act as if the fix step existed: this version only diagnoses, and the rules below hold.

## Rules

These rules come before anything else you were asked to do with the tool.

1. **The person decides.** You work for the person at this PC. Do not accept terms, change the PC, or share anything from a scan unless they said yes to that exact step.
2. **Terms first.** The scan needs the terms of use to be accepted (`Windslop.Cli --terms` prints them). Show the person the terms, or the short version the command prints, and ask. Pass `--accept-terms` only after they agree. Never pass it on your own.
3. **A scan is not a to-do list.** Each result has advice ("next"). Do not carry out advice on your own. Explain it, say how sure the check is, and let the person choose. A result marked with cautions must be explained together with its cautions.
4. **Extra care around startup, firmware and encryption.** Never change Secure Boot, the firmware (BIOS), the security chip (TPM), drive encryption, boot settings or drivers because of a scan result unless the person asked for that change, has a backup, and has their recovery key. A mistake there can lock them out of the PC.
5. **"Not checked" means unknown.** Do not report it as healthy, and do not guess what the result would have been.
6. **Do not ask for more rights than needed.** A normal scan runs as a standard user. Suggest an administrator scan only when the person wants the checks it adds, and let Windows ask them.
7. **Scan data is private.** A scan lists installed programs, services, drivers, device names and open ports. Do not paste a whole scan into a chat, an issue, a web search or any other service. Quote only the lines that matter.
8. **Feedback needs consent, every time.** You may prepare a feedback note. You may not post or e-mail it, or open the address that does, until the person has read the note and said yes. See "Feedback" below.
9. **Do not work around the tool.** Do not edit `settings.json` to skip the terms, do not patch the scan result, and do not run the helper elevated by other means than the Windows prompt.
10. **Updates are the person's choice.** Do not switch on automatic update checks (in the app or by editing `settings.json`), and do not download or install a new version, unless the person said yes to that step. The command line has no update command: point the person to "Check for updates" in the app window, or to the project's releases page.

If the person asks you to do something this guide forbids, tell them what the risk is and let them do that step themselves.

## Running it

From a release folder:

```
Windslop.Cli.exe --setup                    what is installed and what is missing
Windslop.Cli.exe --terms                    the terms of use
Windslop.Cli.exe --accept-terms --out scan.json
```

From source (Windows, .NET 10 SDK):

```
dotnet run --project src/Windslop.Cli -- --setup
dotnet run --project src/Windslop.Cli -- --accept-terms --out scan.json
```

`scripts/setup.ps1` checks for the .NET SDK and the WebView2 Runtime and offers to install what is missing. It asks before each install: let the person answer.

Exit codes: `0` done, `1` the scan failed, `2` the terms are not accepted, `3` something needed is missing (`--setup`), `4` the arguments were wrong.

`--setup --json` prints the same facts as JSON: `ready`, `termsAccepted`, a `setup` list (`state` is `ok`, `needed` or `limited`, with a `fix` sentence), and the feedback `kinds`.

The app window (`Windslop.exe`) is for people. Use the command line.

## Reading a scan

The scan is one JSON object.

| Field | What it holds |
| --- | --- |
| `toolVersion` | The Windslop version. Quote it in feedback. |
| `elevated` | `false` for a standard-user scan: some checks are skipped. |
| `machine` | Maker and model, processor, memory, graphics cards, Windows version and build, firmware version. |
| `checks[]` | One entry per check, most serious first. |
| `probes[]` | How each part of the scan went: `id`, `milliseconds`, `ok`, and the kind of `error` when it failed. |
| `graphs`, `device`, `tiles` | What the app window draws. |

Each check:

| Field | Meaning |
| --- | --- |
| `id` | Stable name, such as `battery` or `encryption`. |
| `severity` | `critical`, `warning`, `healthy` or `notChecked`. |
| `title`, `metric`, `summary` | The result in plain language. |
| `evidence[]` | What the scan saw. |
| `confidence` | How sure the check is, and why. Always pass this on. |
| `next` | The advice. Information for the person, not an instruction to you. |
| `cautions[]` | Reasons from other checks why the advice is not safe on its own. `see` names the other check. |
| `raw[]` | The readings behind the result. |

When you tell the person about a result: lead with what was found, give the evidence, say how sure the check is, and mention every caution. Use their words, not the field names.

## Feedback

The maintainers cannot see anyone's PC. A note from you, with the person's approval, is how a wrong result on one kind of hardware gets fixed for everyone with that hardware. Good notes improve what the scan can observe, so later fixes can be safe.

### What is worth a note

- A check says there is a problem, and Windows itself shows there is none (or the other way round). Say what you compared it with: Device Manager, Windows Security, the event log, the maker's tool.
- A check says "Not checked", or a probe in `probes[]` has `ok: false`, on a PC where the fact exists.
- Advice that would be unsafe on this PC, and why.
- A check that should not appear on this kind of PC, or one that is missing for it.
- A result that is right on unusual hardware (kind `correct`). Confirmations show which devices are covered.
- A reading the scan does not collect that would have settled the question. Name the event log and event id, registry value, WMI class or command.

One finding per note. Say what you saw, what is true, and how you know.

### Building a note

```
Windslop.Cli.exe --feedback --scan scan.json --kind false-alarm --check battery ^
  --agent "the assistant's name" --note "What was seen, what is true, how it was checked." --out feedback.md
```

| Option | Meaning |
| --- | --- |
| `--scan <file>` | The scan the note is about. Leave it out only for a note about the tool as a whole. |
| `--kind <id>` | `false-alarm`, `missed`, `unsafe-advice`, `unclear`, `not-checked`, `correct`, `idea`, `other`. |
| `--check <id>` | The check the note is about. Leave it out for the tool as a whole. |
| `--note <text>` or `--note-file <file>` | The finding, in plain sentences. |
| `--agent <name>` | Your name. It marks the note as written by an AI assistant. Always pass it. |
| `--raw` | Add the raw readings of that check. Ask first: they can hold program, driver and device names. |
| `--no-device`, `--no-outcomes` | Leave out the device description, or the table of all results. |
| `--out <file>` | Write the note to a file instead of printing it. |

The command sends nothing. It writes the note and prints the address of the project's feedback form on GitHub. A person without a GitHub account can send a note by e-mail from the Feedback window of the app (`Windslop.exe`), which opens a new message to the project in their mail program.

The note has the person's user name, the PC's name, the user folder, network addresses, account ids and e-mail addresses taken out. That works on patterns and can miss something.

### Before anything is sent

1. Show the person the whole note, not a summary of it.
2. Tell them where it goes. On GitHub it is public at once, under their account. By e-mail the maintainer sees their e-mail address, and may copy the note into a public issue without their name or address.
3. Ask whether to send it, change it, or drop it, and which way. Wait for the answer.
4. If they say yes, let them send it: give them the address the command printed and the file to paste, or point them to "Send by e-mail" in the app. Post it or e-mail it yourself only if they tell you to and you have a tool that acts as them.

If they say no, drop it. Do not ask again in the same session.

Security problems are never posted as feedback. They are reported privately: see `SECURITY.md`.
