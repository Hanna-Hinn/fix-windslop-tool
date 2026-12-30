## What this changes

<!-- One or two sentences. Link the issue: "Fixes #123". -->

## Why

<!-- The problem on a real PC that this solves. -->

## How it was tested

<!-- Tests added or changed. For a bug fix: the test that fails without the fix. For a check: what a real scan showed, on which kind of PC (maker, laptop or desktop, Windows version). -->

## Checklist

- [ ] `dotnet build`, `dotnet test` and `dotnet format --verify-no-changes` pass
- [ ] The scan still changes nothing on the PC
- [ ] Nothing is tied to one machine or one brand
- [ ] New or changed advice is safe when another check found a problem (rule and test in `CrossChecks` where needed)
- [ ] No scan data, names, serial numbers or paths from a real PC are in the change
- [ ] `README.md` and `CHANGELOG.md` are updated if people using the app would notice the change
