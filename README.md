# SafeSpace

> [!WARNING]
> ## Read this first
>
> **SafeSpace is an experimental beta and a learning project. It is not a security product. Use it at your own risk.**
>
> - It **closes apps, ends background programs, pauses services and can block network traffic**. You can lose unsaved work.
> - It tries to reopen what it closed, but some apps may not come back, or not the way they were.
> - It switches your screen to a separate Windows desktop. If that goes wrong, you could be left with a blank screen and need to restart. That happened once during testing.
> - It has bugs, and it may not work on your PC. It has only been tested on one Windows 11 PC.
> - No independent security expert has reviewed it. It was built with a lot of help from AI.
> - **Do not rely on it to protect anything important.** Don't use it on a PC you don't own or have permission to change.
>
> **The author is not responsible for lost data, lost work, exposed information, damage or any other problem that comes from using it.** There is no warranty and no promise of support. See [LICENSE](LICENSE).

**A quieter, more private place on Windows to open sensitive things, such as a password manager.**

SafeSpace closes the programs that watch your screen, keyboard and clipboard. Then it opens a separate desktop that ordinary programs can't see.

![The private desktop, with a shield in the middle, a sample text file open and a bar along the bottom](docs/private-desktop.png)

**Contents:** [What it does](#what-it-does) · [A quick tour](#a-quick-tour) · [What it can't do](#what-it-cant-do) · [Build and run](#build-and-run) · [Try it safely](#try-it-safely) · [How it works](#how-it-works) · [Your data](#your-data) · [License](#license)

## What it does

| | |
|---|---|
| **Safe mode** | Closes the AI, screen capture, dictation, macro, remote control and sync apps you tick, and stops them from starting again. Turning it off tries to put everything back. |
| **Private desktop** | Opens your sensitive apps where ordinary programs can't take screenshots, record your typing or read those apps' memory. |
| **Live check** | Looks for programs that shouldn't be there and shows a green, yellow or red status light. A red threat closes your private apps. |
| **Traffic blocks** | Cuts internet traffic, local network traffic or both, for the private apps or the whole PC. Off by default. |
| **Ways back** | `Ctrl+Alt+Shift+Q`, a separate rescue process and a screen check are meant to return you to your normal desktop if something fails. |
| **Portable** | One `.exe` with nothing to install. It's designed to run from a USB drive too, but that hasn't been tested on a real one. |

## A quick tour

### 1. Choose what to close

SafeSpace sorts running apps by what they can do. Apps that may have unsaved work start unticked, and apps running as admin are marked because they can see everything.

<img src="docs/safe-mode-off.png" width="620" alt="The main window with safe mode off, listing example apps with checkboxes and five option switches">

### 2. Turn safe mode on

The ticked apps close, and clipboard history turns off. The activity box shows what happened.

<img src="docs/safe-mode-on.png" width="620" alt="The main window with safe mode on, a green locked shield and an activity list">

### 3. Open the private desktop

Open your apps and files from the bar at the bottom. SafeSpace has its own simple file browser, plus a read-only viewer for text, pictures and PDFs. Anything you copy is cleared from the clipboard after 30 seconds.

<img src="docs/file-browser.png" width="520" alt="SafeSpace's file browser showing sample files">

### 4. If something gets in

The private desktop is covered, your private apps are asked to close, and the clipboard is cleared. You're asked before any unsaved work is thrown away.

<img src="docs/threat.png" width="620" alt="A red warning screen that says something got through and explains what to do next">

### In a hurry?

**Quick private desktop** opens the private desktop without closing anything. It's weaker, and it tells you what's still exposed before it opens.

<sub>These pictures use SafeSpace's real windows with made-up apps and files, and general names on the bar's app buttons. The private desktop picture was put together from separate windows.</sub>

## What it can't do

![Diagram: screenshots, key recording and memory reading are blocked between the two desktops, but the clipboard is shared and admin programs can get around it](docs/how-it-works.svg)

- **It can't stop malware with admin rights.** Nothing running inside Windows reliably can.
- **It can't make an untrusted PC safe.**
- **The clipboard is shared** between desktops, so programs that are still running can read what you copy.
- **It can be wrong.** It sorts programs by name, publisher and behavior, so it can miss a bad one or stop a good one.
- **It's weaker without admin permission.** Private apps are less protected from other programs, and traffic can't be blocked.
- **Traffic blocks have side effects.** A blocked app is also offline on your normal desktop, and virtual machines may have their own connection.
- **It doesn't encrypt anything.** Use BitLocker or similar for that.

## Build and run

There's no ready-made app to download, so you can read the code before you run it. You need 64-bit Windows 11 and nothing else, because Windows already includes the compiler.

1. Download the source from the [Releases page](../../releases), or clone this repository.
2. Read the code.
3. Double-click `build.cmd`. It creates `SafeSpace.exe` in the same folder.
4. Save your work, then open `SafeSpace.exe` normally, not as administrator.

Windows or your antivirus may warn about it, because it's unsigned, closes apps and opens a separate desktop. Don't turn your antivirus off to run it.

<details>
<summary><b>Optional: install it on this PC</b></summary>

Right-click `install.cmd` and choose **Run as administrator**. It copies SafeSpace to Program Files, where ordinary programs can't change it, and adds a Start menu shortcut.

To undo it, delete `C:\Program Files\SafeSpace` and the SafeSpace shortcut in the Start menu.

</details>

<details>
<summary><b>Optional: always keep or close certain apps</b></summary>

Edit `rules.txt` beside `SafeSpace.exe`. Use the name shown in Task Manager > Details, without `.exe`:

```text
keep: ExampleHardwareTool
close: ExampleMacroApp
ai: ExampleAssistant
```

SafeSpace works without this file and ignores names that aren't on the PC.

</details>

## Try it safely

1. Save everything and close anything important.
2. Start with nothing sensitive open.
3. Turn safe mode on, open the private desktop, choose **Leave**, then turn safe mode off.
4. Check that your apps and internet are back.

**If you get stuck,** press `Ctrl+Alt+Shift+Q`. If that doesn't help, restart the PC. Traffic blocks disappear when SafeSpace closes or the PC restarts.

## How it works

Windows can have more than one desktop, and a program can only see the one it belongs to. SafeSpace creates a new desktop and gives it a higher integrity level, which is how Windows ranks programs by trust. Ordinary programs rank lower, so Windows refuses when they try to reach in.

![Diagram: the main window starts a controller, the controller starts the private bar, the bar opens your private apps, and a rescue process watches the controller](docs/inside.svg)

| File | What it does |
|---|---|
| [`Program.cs`](Program.cs) | Main window and settings |
| [`Engine.cs`](Engine.cs) | Finds, closes, blocks and reopens apps |
| [`Room.cs`](Room.cs) | The private desktop, its controller and its bar |
| [`Guard.cs`](Guard.cs) | The live check and warning screen |
| [`Net.cs`](Net.cs) | Traffic blocks, using the Windows Filtering Platform |
| [`Rescue.cs`](Rescue.cs) | Ways back to the normal desktop |
| [`Drive.cs`](Drive.cs) | USB drive support, the file browser and the viewer |
| [`Look.cs`](Look.cs) | Colors and controls |

It's written in C# for the .NET Framework that comes with Windows, with no other libraries.

## Your data

- SafeSpace doesn't send anything anywhere.
- It never reads what's on your clipboard, what you type or your window titles. It only reads a document if you open it in the built-in viewer.
- It saves your choices and, while safe mode is on, a list of the apps it closed. That list is encrypted for your Windows account, stays on the PC and is deleted when safe mode turns off.
- Your choices stay on the PC too, or in a `SafeSpace Data` folder when it runs from another drive.

## License

[MIT](LICENSE). You can use, change and share it at your own risk, with no warranty.
