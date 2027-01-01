# msiec-import

Writes `msi-wmi2-firmware.json` and `msi-wmi1-firmware.json` in `src/MTool.Core/Devices`, the
laptops M-Tool offers experimental control on, from the Linux [msi-ec](https://github.com/BeardOverflow/msi-ec) driver's `msi-ec.c`. It is a .NET 10
file-based app. It is not part of the solution, the build or CI.

## Run

Keep the msi-ec checkout outside this repository, then run this from the repository root:

```
dotnet run tools/msiec-import/msiec-import.cs -- <path to msi-ec.c> <40-character commit sha> src/MTool.Core/Devices/msi-wmi2-firmware.json src/MTool.Core/Devices/msi-wmi1-firmware.json
```

The commit is written into each file's `sources`. After a run, review the diff, then update the
counts and the hashes in `Wmi2RecordTests.cs` and `Wmi1FirmwareListTests.cs` (`tests/MTool.Tests/Device/Config`), and the msi-ec commit in
THIRD-PARTY-NOTICES.md ("Data sources") if it changed.

## What it takes

- WMI2: the firmware strings in the `ALLOWED_FW_G2_*` lists. A 10-character string is a family; a
  full 12-character one also goes into `exact`. msi-ec lists only families since December 2026, so
  the full strings already in the file are kept.
- WMI1: the families in the `ALLOWED_FW_G1_*` lists and, for each `CONF_G1_*` config, its
  performance and fan mode bytes and whether it has a charge limit.

That is all. Comments, model names, code and the configs' other fields are not carried over.

## What it checks, and where it stops

The import stops without writing anything when:

- A G1 config states another address than M-Tool's code for Cooler Boost, the charge limit, the
  performance mode or the fan mode, or names a mode the script does not know.
- A G2 config states the charge limit address, the Cooler Boost address and bit, the shift mode or
  fan mode address and values, or the Super Battery address and mask differently from M-Tool's
  WMI2 map (`Wmi2WriteCeiling`). Configs that disagree are never merged; splitting them is a
  separate decision.
- A `CONF_G2_*` name appears but its declaration is not recognised, a referenced
  `ALLOWED_FW_G2_*` list is missing or empty, or a list contains an escape sequence.
- A firmware is listed twice.
- M-Tool's own rules reject the result (`Wmi2FirmwareList.Load`). For example, a string that is not
  12 characters, or a firmware or family that a device record already claims, such as the P65.
- A family in `familyOverrides` is no longer in the list.

## What it keeps

`addedFamilies` (tested by another project, not in msi-ec), `singleFan` (laptops with one fan), `familyOverrides`, `confirmed` (an owner
reported that the controls work) and every source line that does not start with `msi-ec ` are written by hand.
They come from other references, such as GhostDeck's records of what MSI Center writes. The import
keeps them as they are. The code allows one exception byte per mode (`Wmi2WriteCeiling.PerformanceExceptions`),
and `Wmi2RecordTests` pins the overrides, so adding one is a reviewed change.

## Note

- M-Tool.Core embeds the output file, so the first run needs an existing, valid file to build
  against.
- The parser does not evaluate the preprocessor: a config inside `#if 0` counts as live. msi-ec has
  none today.
- The script does not check that the file matches the commit you pass. Run it on a checkout of
  that commit, and review the JSON diff; `Wmi2RecordTests` pins a hash of the firmware strings.
