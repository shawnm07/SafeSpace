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

SafeSpace closes the programs that watch your screen, keyboard and clipboard. Then it opens a separate desktop that is much harder for other programs to look into.

![The private desktop, with a shield in the middle, a sample text file open and a bar along the bottom](docs/private-desktop.png)

**Contents:** [What it does](#what-it-does) · [A quick tour](#a-quick-tour) · [What it can't do](#what-it-cant-do) · [Build and run](#build-and-run) · [Try it safely](#try-it-safely) · [How it works](#how-it-works) · [Your data](#your-data) · [License](#license)

## What it does

| | |
|---|---|
| **Safe mode** | Closes the AI, screen capture, dictation, macro, remote control and sync apps you tick, and stops them from starting again. Turning it off tries to put everything back. |
| **Private desktop** | Opens your sensitive apps in a window of its own, away from your other programs. With admin permission, ordinary programs can't open that desktop, record what you type there or read those apps' memory. There are [gaps](#what-it-cant-do). |
| **Private browser** | Opens your default browser there with an empty profile and no extensions, and deletes that profile when you leave. |
| **File viewers** | Shows text, pictures, PDFs and Excel workbooks read-only, without leaving a readable copy on the PC. |
| **Live check** | Looks for new programs about ten times a second and shows a green, yellow or red status light. A red threat closes your private apps. |
| **Traffic blocks** | Cuts internet traffic, local network traffic or both, for the private apps or the whole PC. Or keeps only the private apps online. Off by default. |
| **Ways back** | `Ctrl+Alt+Shift+Q`, a separate rescue process and a screen check are meant to return you to your normal desktop if something fails. |
| **Secure drive** | Carried on a drive, SafeSpace finds the password vaults and workbooks beside it and offers to open them on the private desktop. |
| **Portable** | One `.exe` with nothing to install. Running from a drive has been tested with virtual drives, not yet with a real USB stick. |

## A quick tour

### 1. Choose what to close

SafeSpace sorts running apps by what they can do. Apps that may have unsaved work start unticked, and apps running as admin are marked because they can see everything.

<img src="docs/safe-mode-off.png" width="620" alt="The main window with safe mode off, listing example apps with checkboxes and eight option switches">

### 2. Turn safe mode on

The ticked apps close, and clipboard history turns off. The activity box shows what happened.

<img src="docs/safe-mode-on.png" width="620" alt="The main window with safe mode on, a green locked shield and an activity list">

### 3. Open the private desktop

It's a window you can move, resize, snap, maximize or make full screen, on any monitor. Your apps open inside it, from the bar at the bottom. Around it is a paused, dimmed picture of your normal desktop. Click that, or minimize the window, to go back for a moment while everything stays open.

SafeSpace has its own simple file browser. Anything you copy is cleared from the clipboard after 30 seconds, or 15 seconds in the spreadsheet viewer.

<img src="docs/file-browser.png" width="520" alt="SafeSpace's file browser showing sample files">

### 4. Look at a spreadsheet

The read-only viewer opens `.xlsx` workbooks without Excel, including password-protected ones. It shows tables, colors, borders, number formats and conditional formatting. It doesn't show pictures or charts, and it can't change the file. Everything happens in memory: no temporary files, no macros and no internet.

<img src="docs/spreadsheet.png" width="620" alt="The spreadsheet viewer showing a made-up household budget as a blue Excel table with data bars and two cells marked in red">

### 5. If something gets in

The private desktop is covered, your private apps are asked to close, and the clipboard is cleared. You're asked before any unsaved work is thrown away.

<img src="docs/threat.png" width="620" alt="A red warning screen that says something got through and explains what to do next">

### Use a browser there

The private browser starts empty, without extensions, sync or saved passwords. Two options make it more convenient and less private: bringing your address bar suggestions, or using your normal profile with its sign-ins. The normal profile isn't available with Firefox.

### In a hurry?

**Quick private desktop** opens the private desktop without closing anything. It's weaker, and it tells you what's still exposed before it opens.

<sub>These pictures use SafeSpace's real windows with made-up apps and files, and general names on the bar's app buttons. The private desktop picture was put together from separate windows, and the title bars were redrawn.</sub>

## What it can't do

![Diagram: with admin permission, key recording and memory reading are blocked between the two desktops and most screenshots are too. The clipboard is shared, and programs with admin rights can get around it](docs/how-it-works.svg)

- **It can't stop malware with admin rights.** Nothing running inside Windows reliably can. The live check often notices it, but not if it's in and out within a fraction of a second.
- **Some recordings can still work.** Recordings of the whole screen come out black. But Windows' newer recording feature can record a single window of another app if a program gets hold of that window. SafeSpace's own windows refuse this, and some password managers do too. For other apps, SafeSpace can only watch for programs that load the feature.
- **It can't make an untrusted PC safe.**
- **The clipboard is shared** between desktops, so programs that are still running can read what you copy.
- **It can be wrong.** It sorts programs by name, publisher and behavior, so it can miss a bad one or stop a good one.
- **It's weaker without admin permission.** A program can reach the private desktop and take pictures for a few seconds before the live check catches it, and traffic can't be blocked.
- **Ordinary programs can still close your private apps,** which could lose unsaved work.
- **New windows from the terminal.** The bar has a PowerShell terminal without admin rights that doesn't save your commands. If a command opens its own new window, that window can appear on your normal desktop.
- **Traffic blocks have side effects.** A blocked app is also offline on your normal desktop, and virtual machines may have their own connection.
- **It doesn't encrypt anything.** Use BitLocker or similar for that.
- **A keyboard with a recorder in it,** or a camera pointed at your screen, sees everything.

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

<details>
<summary><b>Optional: bookmarks for the private browser</b></summary>

Make a file named `bookmarks.txt` beside `SafeSpace.exe`, or in a `Tools` folder there:

```text
Example site | https://example.com
[Folder name]
Another site | https://example.org
[]
```

`[]` ends the folder. The file shows which sites you use, so `.gitignore` keeps it out of this repository.

</details>

<details>
<summary><b>Optional: carry it on a drive</b></summary>

1. Put `SafeSpace.exe` in the main folder of the drive, next to your `.kdbx` vaults and `.xlsx` workbooks.
2. To open vaults on PCs without a password manager, put the portable version of [KeePassXC](https://keepassxc.org) in a folder named `KeePassXC` beside it. SafeSpace checks every program file in that folder before it opens.
3. Open `SafeSpace.exe` from the drive and pick the file you want.

Encrypt the drive and keep a backup somewhere else. SafeSpace does neither for you.

</details>

<details>
<summary><b>Optional: only the spreadsheet viewer</b></summary>

Double-click `build-viewer.cmd`. It creates `SheetViewer.exe`, which works on its own. It leaves its window out of screenshots, but without the private desktop it's less protected.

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
| [`Frame.cs`](Frame.cs) | The private desktop's window: moving, resizing, snapping and full screen |
| [`Tasks.cs`](Tasks.cs) | The app buttons and menus on the bar |
| [`Guard.cs`](Guard.cs) | The live check and warning screen |
| [`Trust.cs`](Trust.cs) | Decides which program files can be trusted |
| [`Net.cs`](Net.cs) | Traffic blocks, using the Windows Filtering Platform |
| [`Rescue.cs`](Rescue.cs) | Ways back to the normal desktop |
| [`Web.cs`](Web.cs) | The private browser |
| [`Drive.cs`](Drive.cs) | USB drive support, the file browser and the viewer for text, pictures and PDFs |
| [`Kit.cs`](Kit.cs) | Finds and opens the vaults and workbooks on a secure drive |
| [`Sheet.cs`](Sheet.cs) | Reads and draws Excel workbooks |
| [`SheetLook.cs`](SheetLook.cs) | Tables, number formats and conditional formatting in workbooks |
| [`Look.cs`](Look.cs) | Colors and controls |

It's written in C# for the .NET Framework that comes with Windows, with no other libraries.

## Your data

- SafeSpace doesn't send anything anywhere.
- It doesn't read what's on your clipboard or record what you type. It only checks whether the mouse buttons and arrow keys are down, to move and snap windows.
- It reads the titles of windows on the private desktop to label their buttons, and doesn't save them.
- It takes a small picture of your normal desktop to show around the private one. It stays in memory and is never saved.
- It only reads a document if you open it in a built-in viewer.
- The private browser's temporary profile is deleted when you leave. If you have a `bookmarks.txt`, SafeSpace copies those sites' icons from your browser. It only reads your browsing history if you turn on suggestions.
- It saves your choices and, while safe mode is on, a list of the apps it closed. That list is encrypted for your Windows account, stays on the PC and is deleted when safe mode turns off.
- Your choices stay on the PC too, or in a `SafeSpace Data` folder when it runs from another drive. The bookmark icons are kept in `bookmark-icons.db` beside your `bookmarks.txt`.

## License

[MIT](LICENSE). You can use, change and share it at your own risk, with no warranty.
