# MultiMouse

**English** · [Français](README.fr.md)

*by Ptijoy*

Several people on the same Windows PC, each with their own mouse, keyboard and window.
The interface is in French.

## Usage

1. Run `MultiMouse.exe` (to build, see below).
2. Move each mouse: each one becomes a person.
3. For each person, click "Choisir son clavier" (Choose keyboard), then press a key on their keyboard.
4. The cursor speed is set in the window.

**Emergency stop, from any keyboard: `Ctrl + Alt + M`.**

## Building

```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /codepage:65001 /target:winexe /optimize /out:MultiMouse.exe MultiMouse.cs
```

## Download

Go to [Releases](https://github.com/Ptijoy/MultiMouse/releases) and get `MultiMouse.exe` (no installation) or `MultiMouse.msi` (installer).

## Not signed: the warning is expected

This project's `.exe` and `.msi` files are **not signed** (a signing certificate costs money).
Windows SmartScreen may show "Windows protected your PC", and some antivirus programs
may flag an unsigned, rarely downloaded program (false positive).

- SmartScreen: **More info → Run anyway**.
- Only download from this repository's [Releases](https://github.com/Ptijoy/MultiMouse/releases) page.
- To check a file, compare its hash: `Get-FileHash ./MultiMouse.exe -Algorithm SHA256`
- If in doubt, do not disable your antivirus: build it yourself from the source code.
