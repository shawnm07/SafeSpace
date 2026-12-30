# SafeSpace

An experimental Windows app that gives you a quieter, more private place to open sensitive things, such as a password manager.

> [!WARNING]
> **This is a learning project, not a security product. Use it at your own risk.**
>
> - It is experimental and will have bugs. It may not work on your PC.
> - It **closes apps, ends background programs, pauses services and blocks network traffic**. You can lose unsaved work.
> - It tries to reopen what it closed, but some apps may not come back, or not the way they were.
> - It switches your screen to a separate Windows desktop. If that goes wrong, you could be left with a blank screen and need to restart. That happened once during testing.
> - No independent security expert has reviewed it. It was built with a lot of help from AI.
> - **Do not rely on it to protect anything important**, and don't use it on a PC you don't own or have permission to change.
>
> **The author is not responsible for lost data, lost work, exposed information, damage or any other problem that comes from using it.** There is no warranty and no promise of support. See [LICENSE](LICENSE).

## What it does

**Safe mode** closes AI assistants, screen capture, dictation, macro, remote control and sync apps that you tick. It also turns off clipboard history and stops those kinds of apps from starting again. Turning it off tries to put everything back.

**The private desktop** is a separate Windows desktop. Ordinary programs on your normal desktop can't take screenshots of it, record keys typed there or read the memory of apps opened there.

**The quick level** opens a private desktop without closing anything. It tells you what that leaves exposed.

While the private desktop is open:

- A live check looks for programs that shouldn't be there. A status light shows green, yellow or red, and a red threat closes the private desktop.
- You can block internet traffic, local network traffic or both, for the private apps or for the whole PC. This is off by default.
- The clipboard is cleared 30 seconds after each copy.
- `Ctrl+Alt+Shift+Q` is meant to bring you back to your normal desktop at any time.

It's one portable `.exe` with nothing to install.

## What it can't do

- **It can't stop malware with admin rights.** Nothing running inside Windows reliably can.
- **It can't make an untrusted PC safe.**
- **The clipboard is shared** between desktops, so apps that are still running can read what you copy.
- It can miss things. It sorts programs by name, publisher and behavior, and it can get that wrong both ways.
- Without admin permission, protection is weaker and traffic can't be blocked.
- A blocked app is blocked by its file, so the same app on your normal desktop goes offline too. Virtual machines may have their own connection.
- It doesn't encrypt anything. Use BitLocker or similar for that.

It has only been tested on one Windows 11 PC. Windows 10, other PCs and running from a real USB drive are untested.

## Build it

There is no download, so that you can read the code before you run it. You need 64-bit Windows 11 and nothing else, because the C# compiler that comes with Windows is used.

1. Read the code.
2. Double-click `build.cmd`. It creates `SafeSpace.exe` in the same folder.
3. Save your work, then open `SafeSpace.exe` normally, not as administrator.

The program is unsigned, and it closes apps and opens a separate desktop. Windows or your antivirus may warn about it. Don't turn your antivirus off to run it.

`install.cmd` is optional. Run as administrator, it copies the app to Program Files, where ordinary programs can't change it. To undo that, delete `C:\Program Files\SafeSpace` and the Start menu shortcut.

## Try it safely

1. Save everything and close anything important.
2. Start with nothing sensitive open.
3. Turn safe mode on, open the private desktop, choose **Leave**, then turn safe mode off.
4. Check that your apps and internet are back.

If something goes wrong, press `Ctrl+Alt+Shift+Q`. If that doesn't help, restart the PC. The traffic blocks disappear when SafeSpace closes or the PC restarts.

## How it works

| File | What it does |
|---|---|
| `Program.cs` | Main window and settings |
| `Engine.cs` | Finds, closes, blocks and reopens apps |
| `Room.cs` | The private desktop and its bar |
| `Guard.cs` | The live check |
| `Net.cs` | Traffic blocking with the Windows Filtering Platform |
| `Rescue.cs` | Ways back to the normal desktop if something fails |
| `Drive.cs` | Running from a USB drive, and the built-in file viewer |
| `Look.cs` | Colors and controls |
| `rules.txt` | Optional: your own list of apps to keep or close |

The private desktop is created by a process with admin rights. Its bar, and the apps opened from it, run with the administrator group switched off. Both keep Windows' high integrity level, which is what stops ordinary programs from reaching in.

SafeSpace doesn't send data anywhere. It keeps its settings and a list of the apps it closed on your PC, or on the drive it runs from.

## License

[MIT](LICENSE): do what you like with it, at your own risk, with no warranty.
