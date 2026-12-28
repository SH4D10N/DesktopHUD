# DesktopHUD

A desktop system and network overlay for Windows. GPU stats need an NVIDIA card; everything else works without one.

## How to use
1. Unzip to a folder you can keep, for example `C:\Tools\DesktopHUD`.
2. Double-click `build-hud.bat` and accept the admin prompt. It builds `DesktopHUD.exe` with the compiler that comes with Windows, then starts it.
3. Right-click the tray icon (near the clock, maybe under `^`) for all options.

It runs as administrator because it reads the Windows Security log. Read the source first if you like: it is one file.

## Turn on block counting
`Blk` needs Windows to record blocked connections. In an **admin** PowerShell:

    auditpol /set /subcategory:"{0CCE9225-69AE-11D9-BED3-505054503030}" /failure:enable
    auditpol /set /subcategory:"{0CCE9226-69AE-11D9-BED3-505054503030}" /failure:enable

The two IDs are "Filtering Platform Packet Drop" and "Filtering Platform Connection", and work in any Windows language.
To turn it off again, run the same two lines with `/failure:disable`. While on, it adds many entries to the Security log.

## What you see
| Text | Meaning |
|---|---|
| `Act` | Active TCP connections |
| `▼` `▲` | Download and upload speed |
| `Blk` | Unique blocked targets since start or reset |
| `Alrt` | Alerts since the last reset |
| `NEW` | New folders in your user folder or ProgramData since the last reset |
| `[PROC+]` `[PROC-]` | Program started / closed |
| `[ALERT]` | Program started from Temp, Downloads or AppData |
| `[FILE+]` `[FILE~]` `[FILE-]` `[FILE>]` | File created / changed / deleted / renamed |
| `[BLOCK]` | Connection blocked by the firewall |

Colors: orange is a warning, red is critical or unknown, gray is idle. An alert or unknown IP is not proof of a problem, just something to check. The owner names next to IPs are rough guesses by address range.

## Customize
**Settings & Customization** lets you change colors (including RGB cycle), font, size, titles, watched drives and noise filter words.
**Tray Icon (.ico)** changes the tray icon. To give the `.exe` your own icon, put a file named `hud.ico` next to the `.bat` and build again. No icon is included.

## Logs and privacy
Right-click > **Logs & Alerts**. Logs stay in this folder; the HUD does not upload them. **Archive Logs & Reset** moves them into `backup`.
Logs show your programs, file paths and the IPs you connect to, so never share them. When sharing this tool, share only the original zip.

## Simplewall
Recommended, not required. It lets you decide which programs may go online.

## Add-ons
If `Panic-Clean.exe` is in this folder, a Panic Clean menu item appears after a restart of the HUD. It is not included.
