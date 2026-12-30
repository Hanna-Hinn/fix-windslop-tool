# Using Windslop

How to run Windslop, how to read what it says, and how to behave with what it finds. This file ships next to the app as `USING.md`.

If you are an AI assistant, read [AGENTS.md](../AGENTS.md) instead. It says the same things as rules for you.

## What Windslop is for

The final goal of Windslop is to fix a Windows PC for you: to apply fixes and updates automatically, repair the problems it finds, and improve the system and its performance in the way you want, without turning off Windows Update and without side effects.

It is not there yet, on purpose. A fix is only as safe as the diagnosis behind it. So the first step, and what this version does, is to diagnose: it scans the PC, explains what it found, and changes nothing. The feedback you send is what makes the diagnosis reliable on more kinds of PC, and that is what makes the later fixes safe.

## Before you start

- You need Windows 10 or 11.
- The app window needs Microsoft's WebView2 Runtime. Windows 11 includes it. On Windows 10 the app shows a button that opens Microsoft's download page when it is missing.
- Install it with the setup program (`Windslop-<version>-win-x64-setup.exe`, or `-arm64-` for ARM PCs) and start it from the Start menu. Or take the zip instead: unzip it anywhere and start `Windslop.exe`. Either way .NET does not have to be installed.
- Use it on a PC that is yours, or that its owner has allowed you to examine.

To see what a PC has and lacks without starting the window:

```
Windslop.Cli.exe --setup
```

## The first start

The first time, Windslop shows four short steps before it scans anything:

1. **Welcome.** What it does and what it promises.
2. **Terms.** The [terms of use](../TERMS.md) and the [Code of Conduct](../CODE_OF_CONDUCT.md). The scan waits until you accept them. If you do not, close the window: nothing has been read.
3. **Reading results.** What the four result words mean.
4. **Ready.** What Windslop needs on this PC, and what to do about anything that is missing. It also asks whether Windslop may look for a new version each time it starts. That is off unless you tick it. Then the first scan.

After that, the app starts straight into a scan. The **Guide** button shows the steps again at any time. If the terms change, the app asks once more.

Your acceptance is kept in `%LOCALAPPDATA%\Windslop\settings.json`. Delete that file to withdraw it.

## Reading a result

| Word | What it means |
| --- | --- |
| Critical | Needs attention soon. Left alone, it can cost you data or a working PC. |
| Warning | Worth a look when you have time. |
| Healthy | Checked, and fine. |
| Not checked | Could not be read. That means unknown, not fine. |

Open a check to see:

- **What the scan saw**: the evidence, in plain sentences.
- **How sure**: how far the evidence carries. A check that says "medium" is telling you to look twice.
- **Next**: advice.
- **Before you act on this**: shown when another check found something that makes the advice risky on this PC. Read it first.

**Geek details** adds the raw readings behind each result and a table of the scan's own facts.

## How to behave with what it finds

Windslop only looks. What happens next is up to you, so:

- **Do not act on one line.** Read the evidence and the "how sure" line, not only the title.
- **Read every caution.** "Before you act on this" exists because the advice could hurt on this PC.
- **Be careful with startup, firmware and encryption.** Before you change Secure Boot, update the firmware (BIOS) or turn on drive encryption, make a backup and have your recovery key somewhere outside the PC.
- **"Not checked" is not good news.** It is no news.
- **Treat a scan as private.** A saved scan lists your programs, services, drivers, devices and open ports. Do not post a whole scan anywhere.
- **Ask someone when unsure.** The app is early software. It can be wrong.

## Scan as administrator

A normal scan runs as a standard user and skips a few checks: temperatures, drive wear, what keeps the PC awake, crash dumps, failed sign-ins and start-up time. Open "Needs an administrator scan" in the list and press **Scan as administrator** to run them. Windows asks for permission in its usual way. The scan stays read-only.

## From the command line

`Windslop.Cli.exe` is in the same folder.

```
Windslop.Cli.exe --help                      every option
Windslop.Cli.exe --setup                     what this PC has, and what is missing
Windslop.Cli.exe --terms                     the terms of use
Windslop.Cli.exe --out scan.json             scan and save the result
Windslop.Cli.exe --accept-terms --out scan.json   the same, accepting the terms on the way
```

The first scan asks you to accept the terms. In a command window it asks you to type `yes`; a script passes `--accept-terms`.

## Sending feedback

Windslop has met few PCs. When a result is wrong on yours, a note about it is how the check gets fixed for everyone with the same hardware.

1. Press **Feedback** (bottom right), or **Wrong on this PC? Tell us** inside a check.
2. Say what it is about and what you saw. One or two sentences are enough: what the app said, what is actually true, and how you know.
3. Choose what goes into the note. The device description and the table of results are on by default; the raw readings of the check are off.
4. Read the note on the right. That text, and nothing else, is what you would post.
5. **Post on GitHub** copies the note and opens the project's feedback form in your browser. Paste it into "Report" and submit. You need a free GitHub account.
6. No GitHub account? **Send by e-mail** copies the note and opens a new message to the project in your mail program. Paste the note, read it once more and send. This needs a mail program set up on the PC.
7. **Copy the note** and **Save as a file** are there if you would rather send it another way, or not at all.

Things to know:

- **Windslop sends nothing.** The note leaves the PC only when you post or e-mail it.
- **A posted note is public.** An e-mailed note shows the maintainer your e-mail address, and may be copied into a public issue without your name or address.
- **What is taken out.** Your user name, the PC's name, your user folder, network addresses, account ids and e-mail addresses. This works on patterns and can miss something, so read the note.
- **What makes a note useful.** One finding per note. A result that is right on unusual hardware is worth a note too: choose "The result is right on this PC".
- **Security problems** are reported privately, as [SECURITY.md](../SECURITY.md) describes.

From the command line:

```
Windslop.Cli.exe --feedback --scan scan.json --kind false-alarm --check battery --note "What I saw, what is true, how I know." --out feedback.md
```

## With an AI assistant

You can let an AI assistant run Windslop and explain the results. The assistant follows [AGENTS.md](../AGENTS.md), which `Windslop.Cli.exe --agent-guide` prints. In short, the assistant has to:

- show you the terms and ask before it accepts them for you,
- explain advice instead of carrying it out, and ask before it changes anything on the PC,
- keep the scan to itself, and
- show you a feedback note in full and wait for your yes before anything is posted.

You stay responsible for what it does on your PC. If an assistant skips one of these steps, stop it.

## Updates

Windslop does not look for new versions on its own unless you allow it.

- **"Check for updates"**, at the bottom of the window, asks GitHub for the newest release once, when you click it.
- **Automatic checks** are a tick in the last step of the Guide: "Look for a new version each time Windslop starts". Then the app looks at the start, at most once a day. Untick it there to stop.
- **What the request holds:** the Windslop version you have. Like any web request it shows GitHub your internet address. Nothing from a scan and nothing else about your PC is sent.
- **Installing** is a separate click on "Install it". The app downloads the setup program from the project's release, compares it with the checksum published there, and starts it. Windows may ask for permission. The app closes and starts again when the update is installed. If the download does not match, it is deleted and nothing is installed.
- **From the zip**, or built from source, the app tells you a new version exists and opens the download page. It does not replace itself.
- **The command line** (`Windslop.Cli.exe`) never goes online.

## Removing it

Installed with the setup program: open Settings, Apps, Installed apps, and uninstall Windslop. From the zip: delete the folder you unzipped.

Then delete `%LOCALAPPDATA%\Windslop`, which holds your settings, any crash files, saved feedback notes, a downloaded update and the window's cache.
