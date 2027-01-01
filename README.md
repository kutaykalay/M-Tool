<p align="center">
  <img src="assets/hero.png" alt="M-Tool: the main window and the fan curve editor, with fan curves, Cooler Boost, performance mode and charge limit for MSI laptops" width="100%">
</p>

[![Latest release](https://img.shields.io/github/v/release/kutaykalay/M-Tool?include_prereleases&label=latest)](https://github.com/kutaykalay/M-Tool/releases)
[![Downloads](https://img.shields.io/github/downloads/kutaykalay/M-Tool/total?label=downloads)](https://github.com/kutaykalay/M-Tool/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/kutaykalay/M-Tool/build.yml?branch=main&label=build)](https://github.com/kutaykalay/M-Tool/actions/workflows/build.yml)
[![Runtime: .NET 10 Desktop](https://img.shields.io/badge/runtime-.NET%2010%20Desktop-512bd4?logo=dotnet)](#requirements)
[![UI: 8 languages](https://img.shields.io/badge/UI-8%20languages-8957e5)](#features)
[![License: GPL-3.0](https://img.shields.io/github/license/kutaykalay/M-Tool?label=license)](LICENSE)

M-Tool is a small Windows tray app for MSI laptops. It sets the fan curves, Cooler Boost, the
performance mode and the battery charge limit. It is one exe with no background service.

What it can do depends on the laptop:

- MSI P65 Creator 9SE with EC firmware `16Q4EMS2.107`: full control. Every write was tested by hand
  on this laptop.
- About 200 other MSI laptop families that msi-ec or GhostDeck list:
  [experimental control](#experimental-control-on-listed-laptops), on from the start. Newer laptops
  (WMI2) and older ones (WMI1) get the performance mode, the fan mode, the fan speeds, Cooler Boost
  and the charge limit; on WMI1 the last two need PawnIO. Nobody has tried it on one of these laptops yet.
- Every other MSI laptop: read-only. The values M-Tool shows there are not verified.

M-Tool is a beta. It writes to your laptop's embedded controller (EC), and you use it at your own
risk.

## Features

On the supported P65:

- Fan profiles Default (factory), Cool and Silent for the CPU and GPU fans, and up to 10 custom
  profiles. You copy a profile and edit its curves on a chart (drag a point or use the arrow keys)
  or in a number table. The editor keeps every point within safe limits and will not save a curve
  that cools too little.
- Cooler Boost on and off.
- Performance mode: high, balanced or eco.
- Charge limit from 50 to 100 %.
- Keyboard backlight: off and three steps. The Fn key still works, and the bar follows it while the
  window is open. M-Tool does not set the backlight again at start-up or after sleep.
- Separate AC and battery settings (off by default). A few seconds after you plug in or pull out
  the cable, M-Tool applies the fan profile and performance mode you chose for that power source.
  The charge limit and Cooler Boost stay as they are.
- Live temperatures and fan speeds, and a tray menu for quick switching.
- A band that appears when the laptop no longer holds what you chose, with one-click reapply.
- A settings window (tray **Settings…** or the small button in the main window): start at sign-in,
  language and AC/battery switching, plus an About tab with the version, device info, licenses, the
  log folder and an update check.
- A command line for dumps and scripted changes.

## Languages

| Language | Status |
|---|---|
| English | reviewed |
| Türkçe (Turkish) | reviewed |
| 中文（简体）(Chinese, Simplified) | machine-translated, review welcome |
| Русский (Russian) | machine-translated, review welcome |
| Español (Spanish) | machine-translated, review welcome |
| Português (Brasil) (Portuguese, Brazil) | machine-translated, review welcome |
| Deutsch (German) | machine-translated, review welcome |
| Français (French) | machine-translated, review welcome |

M-Tool uses the Windows display language, or English if it does not have that one. Tray menu →
**Language** changes it from the next start. The log is always in English, so a log attached to an
issue reads the same for everyone. To correct a translation, see "Translations" in
[CONTRIBUTING.md](CONTRIBUTING.md).

## Supported devices

| Laptop | EC firmware | MSI WMI | Read | Write |
|---|---|---|---|---|
| MSI P65 Creator 9SE | `16Q4EMS2.107` | WMI1 | yes | yes |
| MSI P65 Creator 9SE, other firmware (`16Q4EMS2.1xx`) | | WMI1 | yes, unverified | no |
| MSI laptops with WMI1 that msi-ec lists (61 firmware families, mostly Intel 10th gen and older) | | WMI1 | yes, unverified | [experimental](#experimental-control-on-listed-laptops): performance mode, fan mode, fan speeds; with PawnIO also Cooler Boost and the charge limit |
| Other MSI laptops with WMI1 | | WMI1 | yes, unverified | no |
| MSI laptops with WMI2 that msi-ec or GhostDeck list (141 firmware families) | | WMI2 | experimental, a few values; [help check them](#wmi2-testers-wanted) | [experimental](#experimental-control-on-listed-laptops) |
| Other MSI laptops with WMI2 (mostly Intel 11th gen and newer) | | WMI2 | experimental, a few values | no |

M-Tool checks the firmware at start-up. A firmware family is the first ten characters of the EC
firmware, such as `16R5EMS1.1`; the last two change with BIOS updates. On a laptop in none of the
lists M-Tool only reads, because other models can use different registers and a wrong write could
set a fan to the wrong speed. The values it shows there come from the P65's map and may be wrong.

On a WMI2 laptop M-Tool opens a reports window instead of the app. Its **Live values
(experimental)** section reads the temperatures, fan speeds and a few settings through MSI's WMI2
`Get_*` methods. On a listed laptop that starts by itself; on any other one M-Tool reads only the
firmware version until you choose **Show live values** and answer Yes. It reads about every 2
seconds while the window is on screen, and reading writes nothing. The EC addresses come from other projects and
have not been checked on a WMI2 laptop yet, so every value is shown with its raw byte and marked
*not verified*.

The **msi-ec list** row says whether the Linux [msi-ec](https://github.com/BeardOverflow/msi-ec)
driver lists your exact EC firmware, only its family (same model, other version), or neither. For
a listed family M-Tool also names that family's performance-mode bytes. A band warns while MSI
software such as MSI Center is running, because it may undo settings.

## Requirements

- Windows 10 or 11, x64
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- Administrator rights (the app asks through UAC)
- [PawnIO](https://pawnio.eu) (`winget install namazso.PawnIO`), only for Cooler Boost and the
  charge limit on the P65 and on [listed WMI1 laptops](#experimental-control-on-listed-laptops).
  Without it, or when it does not open, M-Tool still opens and hides those two. Every other
  laptop is read through MSI's WMI alone.

## Download

Get `M-Tool.exe` from the latest release on the
[Releases page](https://github.com/kutaykalay/M-Tool/releases) and compare its SHA-256 with the
one in the release notes:

```
Get-FileHash .\M-Tool.exe -Algorithm SHA256
```

Since 0.15.1-beta.1, GitHub Actions builds the release exe from the tagged source. With the
[GitHub CLI](https://cli.github.com) you can check that the exe came from that build:

```
gh attestation verify .\M-Tool.exe --repo kutaykalay/M-Tool
```

The exe is not signed, so SmartScreen may warn on the first start. Choose **More info → Run
anyway** only if the hash matches.

## Install

1. Put `M-Tool.exe` in a folder and run it. There is no installer, and the exe keeps nothing next to
   itself.
2. On the P65 the first start is a **dry run**: M-Tool checks and logs your choices but writes
   nothing. When the values look right, close M-Tool, set `"dryRun": false` in
   `%AppData%\M-Tool\settings.json` and start it again.
3. Optional: tray menu → **Start at sign-in**. M-Tool then starts hidden in the tray when you sign
   in, without a UAC prompt, and applies your fan profile and performance mode.

Start at sign-in is a Task Scheduler task that runs the exe as administrator from the folder it was
in when you turned the option on. If you move the exe or start another copy, M-Tool warns you; turn
the option off and on again from the exe you want to keep. Keep the exe in a folder only
administrators can change, such as `C:\Program Files\M-Tool`. In Downloads or on the desktop, any
program you run could replace it.

M-Tool does not touch the EC while the laptop sleeps. A few seconds after waking it applies your
fan profile and performance mode again. It does not rewrite the charge limit, because the laptop
keeps it across sleep and restarts.

## Uninstall

1. Tray menu → turn off **Start at sign-in**. This removes the task.
2. Tray menu → **Exit**, then delete `M-Tool.exe`.
3. Optional: delete `%AppData%\M-Tool` (settings, logs, dumps). M-Tool writes nothing to the
   registry.

## Experimental control on listed laptops

This is for MSI laptops other than the P65 whose EC firmware family is in one of M-Tool's built-in
lists, taken from [msi-ec](https://github.com/BeardOverflow/msi-ec) and
[GhostDeck](https://github.com/wygodad/ghostdeck). **Nobody has tried it on one of these laptops
yet**, so M-Tool marks it as experimental until an owner of the model reports that it works. On a
laptop that is not listed, M-Tool stays read-only and says why.

It is on from the start, without a question. What it can change:

- on WMI2 laptops: Cooler Boost, the performance mode (the three standard modes), the fan mode
  (**Auto** or **Silent**) and the charge limit from 50 to 100 %;
- on WMI1 laptops: the performance mode (with **Turbo** where the laptop has it) and the fan mode
  (**Auto**, and **Silent** where the laptop has it). With [PawnIO](https://pawnio.eu) installed also
  Cooler Boost and, where the laptop has one, the charge limit from 50 to 100 %;
- on both: the fan speeds. **Edit curves** next to the fan mode opens the laptop's own curve. You
  change the seven speeds; the temperatures stay the laptop's own. A laptop known to have one fan shows
  one curve. M-Tool refuses a curve below 50 % at 75 °C or below 80 % at 90 °C. **Factory** puts back the speeds
  from before M-Tool's first curve and sets the fan mode to auto.

Where the laptop's own fan table goes over 100 % or does not look like a fan table, the speeds stay
read-only, because M-Tool could not put such a table back.

It changes nothing else. **Turn off experimental control** makes
M-Tool read-only; it keeps that choice and writes nothing.

How it writes:

- There is no trial run: each button you press is written to the laptop at once. The `"dryRun"`
  setting does not apply here.
- Every write is a click of yours. M-Tool never applies anything again by itself: not at start-up,
  not after sleep, not when the power source changes.
- M-Tool checks each value first and reads it back. Before the first change of a session it writes a
  value the laptop already holds, to see that writing works.
- On WMI1 laptops Cooler Boost and the charge limit need the EC's raw port. M-Tool uses it only when you
  change one of the two, so both show as unknown until then. It compares the fan tables and modes before and after. If the port
  changed anything else, M-Tool puts the laptop's own speeds and modes back and uses neither the
  port nor any other write until it is started again. A changed temperature step is not written back: M-Tool sets the fan mode to auto and tells you.
- If a write does not hold, M-Tool writes the old value back and stops writing until it is started
  again.
- Before the first change it saves the values the laptop held. **Back to before M-Tool** writes
  them back. That includes a saved charge limit of 10 to 49 %, which M-Tool itself never sets, so
  you do not need MSI Center to restore it.

A wrong value can make the fans, the performance or the charging behave differently than you
expect. If that happens, choose **Back to before M-Tool** or set the value again in MSI Center, and
open an [issue](https://github.com/kutaykalay/M-Tool/issues) with the log from
`%AppData%\M-Tool\logs`. MSI software that is running may undo what M-Tool sets.

To help test it on your model, follow "Volunteer write protocol" in
[CONTRIBUTING.md](CONTRIBUTING.md).

## How to help

If you have another MSI laptop, its data lets M-Tool learn that laptop's layout. Sending it only
reads: nothing is written to the EC and the raw port is never opened. On a laptop M-Tool cannot
control yet, M-Tool opens a small window with the report actions instead of the app.

### Easiest: Send EC data

1. Choose **Send EC data (for a config)**. It is in the window M-Tool opens on a laptop it cannot
   control yet, and in the tray menu (right-click the M-Tool icon) on one it can.
2. M-Tool reads the data, saves nothing to disk, and shows the whole text it would send. The default
   button is **Don't send**.
3. If the data holds temperatures, the preview shows them and asks two questions: do HWiNFO or MSI
   Center show about the same, and which performance mode is on now. Your answers help the most:
   they let a model be checked without anyone having to contact you. A question you skip sends
   nothing.
4. Read the text and choose **Send** if you agree. M-Tool makes one HTTPS request to the M-Tool
   server, which checks the data and stores it as an issue in a private GitHub repository.

If Windows has no MSI WMI interface on the laptop (MSI Center was never installed), there is
nothing to send: M-Tool says so and sends nothing. Install MSI Center once (you can uninstall it
afterwards), then try again.

On a WMI2 laptop M-Tool first asks whether it may read the WMI2 data. The default is **No**, and
with No nothing is read or sent. With Yes, a fixed list of `Get_*` methods runs once (the raw
packets, and `Get_Data` at twelve fixed EC addresses); `Set_*` is never called. These methods run
firmware code that is assumed to have no side effects, which is why you have to say Yes.

### WMI2 testers wanted

M-Tool's WMI2 reading has not run on a real WMI2 laptop yet. If you have one (most MSI laptops
from Intel 11th gen on), a ten-minute check helps a lot, and nothing in it writes to the laptop. If
your laptop is listed and you also want to try experimental control, follow the
"Volunteer write protocol" in [CONTRIBUTING.md](CONTRIBUTING.md) afterwards.

1. Start M-Tool. In the reports window, look at **Live values (experimental)**. If they do not
   start by themselves, choose **Show live values** and answer **Yes**. Note what the **msi-ec list** row says.
2. Open HWiNFO or MSI Center next to it. Do the CPU and GPU temperatures match within about 3 °C,
   and the fan speeds within about 10 %?
3. Switch the performance or fan mode (with MSI Center or the laptop's hotkey) and choose **Refresh**.
   Does the mode's raw value change?
4. Leave the window open for ten minutes, once with MSI Center running too. Does reading stop
   ("Reading stopped")?
5. Put the laptop to sleep and wake it. The values should pause and then go on.
6. Choose **Device report (with WMI2)**, then **Send report (GitHub)**. Attach the zip and write
   under "What does M-Tool show?" which tool you compared with and whether each value matched.
   If you would rather not post publicly, **Send EC data** sends the raw values privately instead;
   answer its two questions in the preview.

### More detail: zip and GitHub issue

Use this way to include the ACPI DSDT, or to read the report before you post it.

1. Right-click the M-Tool tray icon and choose **Create device report**. On a WMI2 laptop,
   **Device report (with WMI2)** also records the raw answers of MSI's WMI2 read methods (`Get_*`
   only), after M-Tool explains this and asks. From a terminal as administrator:
   `M-Tool.exe --report` (or `--report --wmi2`).
2. Choose **Send report (GitHub)** in the same menu. It opens a
   [device report issue](https://github.com/kutaykalay/M-Tool/issues/new?template=device-report.yml)
   with the model and firmware filled in. Attach the zip from `%AppData%\M-Tool\reports`;
   **Open the last report's folder** shows it.

The zip holds `report.txt` (the model, BIOS and EC firmware versions, the MSI WMI classes and the
values M-Tool could read) and `dsdt.aml`, a copy of the laptop's ACPI DSDT table. M-Tool does not
query the serial number or UUID, and it hides your user and computer names in `report.txt`. The
DSDT is firmware code written by MSI, not personal data, but M-Tool does not filter this binary
file. With `--wmi2`, `report.txt` also holds MSI's raw WMI2 answers as hex bytes. M-Tool does not
know what every byte means, so it cannot hide anything in them either. Read `report.txt` before you
post it.

### What "Send EC data" sends

M-Tool sends exactly the text shown in the preview.

Sent:

- the M-Tool version;
- from SMBIOS: manufacturer, model, board, BIOS version and date, and the CPU;
- the Windows version;
- the MSI WMI interface and the MSI class and property names;
- the EC firmware version and date, the matching record, and the register numbers and values of
  the WMI1 fields M-Tool could read (live sensor values included);
- on a WMI2 laptop, only if you said Yes: the raw `Get_*` answers;
- if experimental control wrote in this session, on a WMI1 or a WMI2 laptop: the firmware, the bytes
  the layout check read (two on WMI1, four on WMI2), each write (what was there before, what was
  written, whether it read back; for a fan curve the seven speeds of each fan; at most 20), and
  your answer for each switch you changed (**Worked**, **Didn't work** or **Didn't check**; a
  question you skip sends nothing). M-Tool keeps this record in memory only, and it is gone once
  M-Tool closes;
- your answers to the preview's two questions, if you answered: whether the values match HWiNFO or
  MSI Center (**About the same**, **Different** or **Didn't check**) and the performance mode you
  picked.

Not sent:

- serial number, UUID and SKU;
- your user name, computer name, domain and profile path: where one appears in a value it becomes
  `<hidden>`, and a look-alike spelling (full-width or accented letters) hides the whole value;
- time stamp and time zone, and the interface language;
- your settings, profile names and log contents;
- the DSDT, error messages and file paths;
- MAC address, disk and network information.

Your IP address reaches Cloudflare, which hosts the server. The server does not store it. It keeps
a hash of it for one minute, only to limit how often data is sent: 3 times a minute per address and
100 records a day in total. Data already received for the same model, firmware and BIOS is not
stored again, unless your answers or the experimental results in it are new.

Received data is only a hint. Nothing becomes a model record automatically: every submission is
labelled `unverified`, and writing on a new model needs its owner to test each write step by step
on their laptop. [CONTRIBUTING.md](CONTRIBUTING.md) explains how.

## How it works

- Almost everything goes through MSI's own WMI interface, which uses Windows' EC driver.
- Cooler Boost and the charge limit have no WMI field. M-Tool reads and writes those two registers
  through PawnIO, and only when you change them.
- Every write passes one gate:
  - firmware check
  - register whitelist and value rules
  - a fan curve check with a safety floor
  - read-back verification
- If a write fails, M-Tool restores the factory fan table and stops writing until you clear the
  lock with `M-Tool.exe --unlock --confirm`.
- The EC runs the fan curve itself, so the fans keep the last good profile even if M-Tool closes.
- M-Tool goes online in only two places, and only when you ask:
  - **Send EC data** (tray menu, or the window M-Tool opens on a laptop it cannot control yet),
    after you have seen exactly what is sent.
  - **Check for updates** (Settings › About): one request for GitHub's list of releases, with
    nothing about you or the laptop. "Check once when M-Tool starts" is off unless you turn it on.
    M-Tool never downloads or replaces itself; it only names a newer version and links to its
    release page.

## FAQ

### Is M-Tool an MSI Center alternative?

For the fan and power settings, yes: fan curves, Cooler Boost, the performance mode, the battery
charge limit and the keyboard backlight, from a single exe with no background service. It does not
replace the rest of MSI Center or Dragon Center, such as driver updates, RGB lighting or the GPU
switch. Today it fully controls one model, the MSI P65 Creator 9SE.

### Does it work on my MSI laptop?

See the list at the top and [Supported devices](#supported-devices). In short: the P65 Creator 9SE
with firmware `16Q4EMS2.107` is fully supported, a laptop whose firmware family is listed has
experimental control, and every other MSI laptop is read-only. Sending your laptop's data
with **Send EC data** is how a new model gets added.

### Can I set a battery charge limit on an MSI laptop without MSI Center?

On the P65, yes: M-Tool sets it between 50 and 100 % and the laptop keeps it across sleep and
restarts. It needs [PawnIO](https://pawnio.eu), because MSI's WMI interface has no field for the
charge limit. On a listed laptop, experimental control sets it between 50 and 100 % too: on WMI1 with
PawnIO, on WMI2 without it.

### Is there a G-Helper for MSI laptops?

[G-Helper](https://github.com/seerge/g-helper) is for ASUS laptops. M-Tool follows the same idea
for MSI: a small tray app instead of the vendor's large control center. It is a separate project
and not affiliated with G-Helper.

### Is it safe to change fan settings with M-Tool?

Every write goes through the gate in [How it works](#how-it-works). On the P65 the first start is a
dry run that writes nothing, and if a write fails M-Tool restores the factory fan table and stops
writing. Experimental control on other laptops writes only when you press a button and writes the
old value back if that fails. Fan speeds too slow for a hot laptop are refused, and if the old ones
cannot be put back, M-Tool tries to hand the fans back to the laptop (auto). Nobody has tested it on those models. M-Tool
is still a beta, and you use it at your own risk.

### Does M-Tool send data anywhere?

Only when you ask: **Send EC data** sends exactly the text it showed you, and **Check for updates**
asks GitHub for its list of releases. See [How it works](#how-it-works).

## Build

```
dotnet build
dotnet test
dotnet publish src/MTool.App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=embedded
```

The result is a single `M-Tool.exe` of about 2.7 MB.

## Command line

```
M-Tool.exe --dump                              EC state, written to %AppData%\M-Tool\dumps
M-Tool.exe --status --json                     one reading as JSON, read-only
M-Tool.exe --report [--wmi2]                   device report for another MSI model, read-only
M-Tool.exe --watch [seconds]                   log changes, read-only
M-Tool.exe --apply fan default|cool|silent     also: perf, boost, charge, fanmode
M-Tool.exe --restore                           factory fan table
M-Tool.exe --unlock --confirm                  remove the lock left by a failed write
M-Tool.exe --tray                              start in the tray, without the window
```

Without `--confirm`, `--apply` and `--restore` only show what they would write.

`--status --json` is for scripts: temperatures, fan targets and RPM, performance mode and fan mode. Run
it from an administrator prompt, or Windows opens M-Tool apart from your script and the output is lost.
It never uses PawnIO, so Cooler Boost and the charge limit are not in it.

## Credits

[YAMDCC](https://codeberg.org/Sparronator9999/YAMDCC), the Linux
[msi-ec](https://github.com/BeardOverflow/msi-ec) driver and
[GhostDeck](https://github.com/wygodad/ghostdeck) were the references for the register map, the
other models' records and the WMI2 reading. Only facts were taken, by hand, except the
firmware lists, whose firmware strings and mode values a script extracts from msi-ec. No code was copied. See
"Data sources" in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). EC access goes through
[PawnIO](https://github.com/namazso/PawnIO).

## License

Copyright (c) 2026 Kutay Kalay. M-Tool is free software: you can redistribute it and/or modify it
under the terms of the [GNU General Public License](LICENSE), version 3 or (at your option) any
later version (GPL-3.0-or-later). The bundled PawnIO module is LGPL-2.1-or-later, see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Not affiliated with or endorsed by MSI. You use M-Tool at your own risk: it writes to your laptop's
embedded controller.
