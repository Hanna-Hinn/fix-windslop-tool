# Security policy

Windslop reads a lot about a PC, and one part of it can run with administrator rights. Reports about its security are welcome and are handled before anything else.

## Reporting a vulnerability

Please report it privately. Do not open a public issue.

1. Go to the repository's **Security** tab.
2. Choose **Report a vulnerability**.
3. Describe what you found, how to reproduce it, and which version you used (the version is shown in the app under "Geek details", and at the top of a crash file).

You should get a first answer within 7 days. If the report is confirmed, the fix is developed in a private fork, a new release is published, and you are credited in the release notes unless you prefer not to be.

Please leave out anything that identifies your PC. A saved scan (`scan.json`) lists installed programs, services, drivers, device names and open ports, so only share the part that is needed.

## Supported versions

Only the latest release gets security fixes. The project is at an early stage (version 0.x), so there are no long-term support branches.

## What counts

Examples of things that matter here:

- The elevated helper (`Windslop.Cli.exe`, started through the Windows permission prompt) being made to write, replace or delete a file, or to run something, on behalf of a standard-user process.
- Text that comes from the PC (a service, program, driver or device name) being interpreted as HTML or script in the app window.
- The app window loading or sending anything over the network. It is designed to work entirely from local files.
- The app opening an address in the browser that is not one of its own fixed ones, or a feedback note leaving the PC without the person posting it.
- A feedback note that still holds the user name, the PC's name, the user folder, a network address, an account id or an e-mail address after the app said it took them out.
- A check that changes the PC. Every check is meant to be read-only.
- Advice that is unsafe to follow, for example advice that could lock someone out of an encrypted drive. If it is not a vulnerability in the code, a normal "Wrong or unsafe result" issue is the right place.

## How the app limits its own reach

- The window always runs as a standard user. Only the small command-line helper is ever elevated, and only after the Windows permission prompt.
- An elevated run only creates a new result file. It never replaces a file that already exists.
- The user interface is loaded from local files under a made-up host name. Navigation to any other address is cancelled, new windows are blocked, and a content security policy allows only the app's own scripts and styles.
- The app opens a page in the person's own browser in two cases only, each after a click: the project's pages (the feedback form, the terms, the Code of Conduct, the guide) and Microsoft's WebView2 download page. The addresses are fixed in the app (`Project.Links`); the page inside the window can name one, never supply one. The one other thing the app opens, also after a click, is a new message to the project's feedback address in the person's own mail program (`Feedback.MailTo`).
- A feedback note is built on the PC and shown in full. "Post on GitHub" puts it on the clipboard and opens the feedback form; the person pastes and submits it. "Send by e-mail" puts it on the clipboard and opens a new message to the feedback address; the person pastes and sends it. The app sends no mail itself. The elevated helper is not involved.
- No scan runs before the terms of use are accepted. The acceptance is one line in `%LOCALAPPDATA%\Windslop\settings.json`; an elevated run never writes it.
- Windslop's own code has no update check, no telemetry and no network calls. Scan results and crash files stay on the PC unless the person shares them. The window is drawn by Microsoft's WebView2 Runtime, a separate Windows component: the app turns off its address reputation check and gives it only local files to show, but does not control what else that component does on its own.

## Downloads

Release files are built by GitHub Actions from a tagged commit. Each release lists SHA-256 checksums and carries a build provenance attestation, which can be checked with:

```
gh attestation verify Windslop-<version>-win-x64.zip --repo Hanna-Hinn/fix-windslop-tool
```

The files are not code-signed yet, so Windows SmartScreen may warn when the app is first started.
