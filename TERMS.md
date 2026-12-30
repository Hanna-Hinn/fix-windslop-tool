# Terms of use

Version 2 · 30 December 2026

These are the terms for using Windslop. The app asks you to accept them before the first scan. They are short on purpose. Please read them.

## What Windslop does

- Windslop looks at a Windows PC and tells you what it found, in plain language.
- A scan only reads. It changes no setting, service, driver or file on the PC.
- Windslop sends nothing about your PC anywhere, and it has no telemetry. The app window goes online for one thing only: to look for a new version of Windslop, when you ask it to or after you switched that on. "Updates" below has the details.

## What you agree to

- **Your PC, or one you may examine.** Run Windslop only on a PC that is yours, or that its owner has allowed you to examine. A scan lists installed programs, services, drivers, devices and open ports.
- **Results are information.** This is early software that has been run on few PCs. A result can be wrong. Advice in the app is not a professional service. You decide what to do with it.
- **Read before you act.** When a check shows "Before you act on this", read it first. Before any change to startup, firmware or drive encryption, make sure you have a backup and your recovery key.
- **No warranty.** Windslop is free software under the MIT License. It comes as it is, without warranty of any kind, and its authors are not liable for damage that comes from using it. The [LICENSE](LICENSE) file has the exact wording.
- **Administrator rights are optional.** "Scan as administrator" runs the same read-only scan with more access, after the normal Windows permission prompt. You never have to use it.

## What stays on your PC

Windslop keeps a few files in `%LOCALAPPDATA%\Windslop`:

- `settings.json`: that you accepted these terms, and when; whether you switched automatic update checks on, and when the last check ran.
- `logs`: a crash file, if the app fails unexpectedly.
- `feedback`: a copy of each feedback note you saved.
- `WebView2`: the cache of the component that draws the window.
- `updates`: the setup program of a new version, after you chose to install it.

Delete the folder to remove all of it. Deleting `settings.json` withdraws your acceptance: the app asks again at the next start.

## Updates

Looking for a new version is the only time Windslop itself goes online. It is off until you ask.

- **When it happens.** When you click "Check for updates" in the app. Or at the start of the app, at most once a day, if you ticked "Look for a new version each time Windslop starts". You can untick it at any time under "Guide".
- **What is sent.** One request to GitHub, where the project publishes its releases, asking for the newest version. Like any web request it shows GitHub your internet address, and it names the Windslop version you have. It carries nothing from a scan and nothing else about your PC. GitHub's own privacy terms apply to that request.
- **Installing is a separate step.** A new version is installed only when you click "Install it". The app then downloads the setup program from the project's release on GitHub, compares it with the checksum published with that release, and starts it. Windows may ask for permission. If the download does not match, it is deleted and nothing is installed.
- **Not from the command line.** The command-line scan (`Windslop.Cli.exe`) and the administrator scan never go online.
- **Copies without the setup program.** A copy from the zip download, or one built from source, can look for a new version but does not install it: it shows you the download page.

## Feedback

Feedback is how Windslop gets better on PCs it has not met. It is always your choice.

- **You send it, not the app.** Windslop builds a note as text and shows it to you. A note leaves the PC only when you post or e-mail that text yourself.
- **Two ways to send it.** Post it on the project's issue tracker on GitHub, where anyone can read it at once. Or, without a GitHub account, send it by e-mail: the app opens a new message to the project in your mail program.
- **By e-mail, the maintainer sees your e-mail address.** It is used to answer you and for nothing else. The maintainer may copy the note into a public issue so the fix can be followed, without your name or address. Treat a note as public either way.
- **What a note holds.** Your own words, the Windslop version, and, if you leave them ticked: the PC's maker and model, processor, memory, graphics cards, Windows and firmware versions, the result of every check, and how each part of the scan went. Raw readings of one check are added only if you tick them.
- **What is taken out.** Windslop removes your user name, the PC's name, your user folder, network addresses, account ids and e-mail addresses. This works on patterns and can miss something. Read the note before you send it.
- **Other people.** Do not put anyone else's personal details in a note.
- **How it is used.** By posting or e-mailing feedback you allow the project to use it to improve Windslop, under the same MIT License as the rest of the project.

## Conduct

Everyone who takes part in the project (issues, feedback, pull requests, discussions) follows the [Code of Conduct](CODE_OF_CONDUCT.md). In short:

- Be respectful. No harassment, no insults, no personal attacks.
- Report honestly. Say what you saw and how you know. A wrong or unsafe result reported plainly is the most useful feedback there is.
- Report security problems privately, as [SECURITY.md](SECURITY.md) describes, not in a public note.
- Do not use Windslop to examine a PC without permission.

## AI assistants

You may let an AI assistant run Windslop for you. Then:

- You stay responsible for what it does on your PC.
- The assistant has to show you these terms and get your answer before it accepts them for you.
- The assistant has to ask you before it changes anything on the PC because of a result, and before it shares anything from a scan.

[AGENTS.md](AGENTS.md) is the guide the assistant follows. `Windslop.Cli --agent-guide` prints it.

## Changes to these terms

When these terms change in a way that matters to you, the version number goes up and the app asks you to accept the new version before the next scan.
