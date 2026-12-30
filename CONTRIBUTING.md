# Contributing

Thanks for helping. This tool runs on other people's PCs and tells them what to do about problems, so the bar is: correct, careful, and never worse than doing nothing.

## Where the project is going

The final goal is a tool that applies fixes and updates on a Windows PC automatically: it repairs the problems it finds and improves the system and its performance in the way the person wants, without turning off Windows Update and without side effects.

The first step, and the current one, is the diagnosis. The short-term goal is to gather information and improve the diagnostic step with feedback from as many different devices as possible. Changes that make a check more accurate, add evidence, or cover more hardware are the most useful ones right now. The fix step has not started; rule 1 below says where its code will belong.

## Ways to help

- **Report a problem**: open an issue with the "Bug report" form.
- **Report a wrong or unsafe result**: the scan said something that is not true on your PC, or gave advice that would be risky to follow. These reports are the most valuable ones. The app's **Feedback** button writes the note for you and opens the "Device feedback" form; the "Wrong or unsafe result" form is there for writing one by hand.
- **Suggest a check**: use the "New check" form. Say where the facts would come from.
- **Send a change**: see below.
- **Security problems**: do not open an issue. Follow [SECURITY.md](SECURITY.md).

Before you attach a scan (`scan.json`), a screenshot or a crash file, read it. It describes a real PC: installed programs, services, drivers, device names, open ports and folder names. Cut it down to the part that shows the problem.

## How changes get in

Nobody pushes to `main` directly. Every change arrives as a pull request.

1. Fork the repository and create a branch from `main`.
2. Make the change, with tests.
3. Run the checks below.
4. Open a pull request and fill in the template. Draft pull requests are welcome for early feedback.
5. The "Build and test" check has to pass, and open review comments have to be resolved.
6. A maintainer merges it as one squashed commit.

For anything larger than a small fix, open an issue first so the approach can be agreed before you spend time on it.

## Build and check

You need Windows and the .NET 10 SDK. The app also needs the WebView2 Runtime, which Windows 11 includes.

```
dotnet build Windslop.sln
dotnet test Windslop.sln
dotnet format Windslop.sln --verify-no-changes
node --check src/Windslop.App/wwwroot/app.js
```

The last line is only needed when you change the user interface, and needs Node.js 22 or later; run it for each script file you touched. CI runs all four on every pull request (the last one for every script in `wwwroot`), and treats a compiler warning as an error.

`scripts/setup.ps1` checks for the .NET SDK and the WebView2 Runtime and offers to install what is missing.

`scripts/package.ps1 -GetInnoSetup` builds what people download (the setup program, the zip and the checksums) into `dist`. With `-GetInnoSetup` it fetches the Inno Setup compiler, a fixed version checked against a fixed checksum, into the `.tools` folder of the repository; nothing is installed on your PC. CI builds the setup program on every pull request, installs it, updates it over itself and removes it again, and keeps the file with the run for a week.

`scripts/make-icon.ps1` draws the app icon. Run it after changing the drawing and commit the new `app.ico`.

`dotnet format Windslop.sln` fixes formatting for you.

## Rules for the code

These are the rules every change is reviewed against.

1. **A check never changes the PC.** No setting, service, driver, registry value or file is written by a scan. Anything that writes belongs to the later "fix" step, and has to be opt-in and undoable.
2. **Nothing is tied to one machine or one brand.** A brand's app or setting can be named as an example in advice, never assumed.
3. **Facts and judgement are separate.** A probe collects facts from Windows. A check function turns facts into a result and touches nothing. That is what makes checks testable.
4. **Unknown is not healthy.** When something cannot be read, the result is "Not checked". A check that does not apply to this PC returns nothing.
5. **Say how sure you are.** Every result carries its evidence and a confidence line. Do not state a cause the evidence does not show.
6. **Advice must be safe in context.** If following a check's advice could be unsafe because of what another check found, add a rule to `CrossChecks.cs` and a test for it. This applies to anything that touches startup, firmware, encryption or drivers.
7. **Text from the PC is text.** Names of services, programs, drivers and devices are shown with `textContent`, never as HTML.
8. **Nothing about the PC leaves it.** No telemetry, and no network calls except one: the update check in `Updates.cs`. Only the app window makes it, only after a click or after the person switched it on, and it sends nothing from a scan and nothing about the PC. The command-line scan and the elevated helper never go online. Any other network call needs an issue and an agreed design first. Feedback is text built on the PC, shown in full, and posted or e-mailed by the person. The app may open a page in the person's browser, only after a click, and only an address from `Project.Links`; and a new message in the person's mail program, only to `Project.FeedbackEmail`.
9. **Feedback notes are cleaned.** Anything from the PC that goes into a note passes through `Redact.Text`, and prose goes through `Feedback.Prose` so it cannot notify strangers or break the layout. New fields in a note need a test.
10. **Terms that change get a new version.** When `TERMS.md` changes in a way that matters to the person, raise `Terms.Version` and the "Version" line in the file together; the app then asks again.
11. **Plain language.** A result has to make sense to someone who does not know what a driver is. Details for experts go in the raw readings ("Geek details").

## Adding a check

1. Add a facts record and a probe that fills it (see `Battery.cs` for a small example).
2. Add a pure `Check(facts, now)` function that returns a `CheckResult`, or `null` when the check does not apply.
3. Write tests for the check function in `tests/Windslop.Core.Tests`, built from realistic facts: the healthy case, each warning, the "could not be read" case, and the "does not apply" case.
4. Register it in `Scanner.cs`: start the probe with `run.Start(...)` and add its id to `ProbeOrder`. Probes run side by side, so a probe must not rely on another probe's result or share anything it writes to with one. The graphics chain in `Scanner.cs` shows what to do when one really needs another's facts.
5. Add a row to the check table in `README.md`.
6. Run a real scan and read the result as if it were your own PC: `dotnet run --project src/Windslop.Cli -- --out scan.json`

Bug fixes need a test that fails without the fix.

## Things that must not be committed

- A saved scan from a real PC (`dev-scan.json` is ignored by git for this reason), or test data copied from one without removing machine names, user names, serial numbers and paths.
- Secrets, tokens or personal details.

## Licence of contributions

The project is under the [MIT License](LICENSE). By sending a pull request you agree that your contribution is released under the same licence, and that you have the right to contribute it.

## Conduct

Everyone taking part is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).
