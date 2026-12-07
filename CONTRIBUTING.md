# Contributing

## Device reports

The most useful help is a device report from an MSI laptop M-Tool does not support yet. A report
only reads; it never writes to the embedded controller (EC). The steps are in
[How to help](README.md#how-to-help) in the README.

There are two ways to send one:

- **Send EC data (for a config)**, in the tray menu or in the window M-Tool opens on a laptop it
  cannot control yet. It shows the exact text first and sends it only if the owner agrees. The
  M-Tool server keeps it as an issue in a private repository. The README lists
  [what is and is not sent](README.md#what-send-ec-data-sends).
- **Create device report**, then **Send report (GitHub)**. This attaches a zip that also holds the
  DSDT.

Data that arrives is only a hint, and no model record is made from it automatically. Every
submission is labelled `unverified`. When the owner answered the preview's two questions, the
submission is also labelled `owner-answered`: an answer that the values match HWiNFO or MSI Center
counts as the owner's comparison, but only together with values that fit the model family. A record is added only after the stages below: a draft record,
then read verification against the laptop's DSDT and the owner's confirmation.

## Checking the WMI2 values

On a WMI2 laptop M-Tool reads the live values at fixed EC addresses taken from GhostDeck, msi-ec
and YAMDCC (`Wmi2Family` in `src/MTool.Core/Device`). Nobody has checked them with M-Tool on a WMI2
laptop yet. An owner can help with the steps in
[WMI2 testers wanted](README.md#wmi2-testers-wanted). A useful result names:

- the model and the EC firmware;
- the tool the values were compared with (HWiNFO or MSI Center);
- for each value (CPU and GPU temperature, fan percent and speed, performance mode, fan mode,
  charge limit, Cooler Boost) whether it matched;
- whether reading stopped, and whether MSI Center was running at the time.

A device report with WMI2 holds the same values twice: in the raw packets and read through
`Get_Data`. When both agree with the owner's tool, the addresses can be trusted for that model.

Showing values never writes anything. Experimental control can write, on a model whose firmware
msi-ec lists exactly, and it is a separate opt-in with its own protocol below.

## WMI2 volunteer write protocol

[Experimental control](README.md#experimental-control-on-msi-ec-models) has not been tried on a
real WMI2 laptop yet. If your laptop's firmware is listed exactly (the **msi-ec list** row says so), you can help by
running these steps in order. You run them at your own risk and can stop at any step. After each
step, note what MSI Center, HWiNFO or the laptop itself shows.

Before you start, close MSI Center and any other fan or EC tool, and keep the laptop on AC power.

1. Read without writing. Under **Live values (experimental)**, choose **Show live values** and
   answer Yes. Compare the temperatures, fan speeds, performance mode, fan mode, charge limit and
   Cooler Boost with MSI Center or HWiNFO. If they do not match, stop here.
2. Turn it on. Choose **Turn on experimental control…** and read the question. Answer Yes only if
   you are fine with M-Tool writing from now on: there is no trial run, and the next switch you
   press is written. Turning it on writes nothing by itself.
3. Test the write path. Press one switch. Before your change M-Tool writes once the performance
   mode the laptop already holds and reads it back, to prove that writing works. Then it writes
   your change. The log in `%AppData%\M-Tool\logs` shows both. Put the switch back.
4. Make single changes, one at a time. Return to the old value after each one and look at what
   changed:
   - Cooler Boost on, then off;
   - the performance mode: one of the three modes, another, then back to the first;
   - the charge limit: one step down from the current value, then back (for example 80, 79, 80);
   - the fan mode: **Auto**, **Silent**, **Auto**.
5. Choose **Back to before M-Tool**, then put the laptop to sleep and wake it. Do the values stay as
   they were? M-Tool does not apply anything again by itself.
6. Before you close M-Tool, choose **Send EC data** in the window M-Tool opens. The preview lists
   each write of this session (the byte before, the byte written, and whether it read back) and
   asks, for each switch you changed, **Worked**, **Didn't work** or **Didn't check**. Your answers
   appear in the text; a question you skip sends nothing. M-Tool keeps the record in memory only,
   and it is gone once M-Tool closes.

Stop at once and report if a result says a value was not read back, if a fan does something the
step did not ask for, or if M-Tool says every write is off for this session. If a fan stops under
load or the temperatures keep climbing, shut the laptop down. **Back to before M-Tool**, or MSI
Center, sets the values again.

Do not use experimental control on a laptop whose firmware is not listed exactly, do not edit
`settings.json` to get past a refusal, and do not run it while MSI Center is changing the same
settings.

## Write verification with a volunteer

M-Tool writes to the EC only on a laptop whose record is `writeVerified`. Today that is one laptop
and one firmware: the MSI P65 Creator 9SE with `16Q4EMS2.107`. A new model gets there in four
stages, and only with an owner who agrees to run the tests on their own laptop.

A wrong EC write can set a fan to the wrong speed or stop it, so every stage goes step by step. The
owner runs one step and sends the result, and the next step starts only after that result was
checked. The owner runs the tests at their own risk and can stop at any step.

### 1. Draft record

1. The owner sends the data (**Send EC data**) or a device report (`M-Tool.exe --report`).
2. A `draft` record for the model is added under `src/MTool.Core/Devices`. Its `sources` field
   says where each fact came from.
3. A draft record is read-only. M-Tool shows its values with an "experimental" band, never opens
   the raw port and never writes.

### 2. Read verification (`readVerified`)

The record becomes `readVerified` when all of these hold:

- The MSI WMI class and index of every field were checked against the laptop's DSDT.
- The values M-Tool reads are plausible: temperatures, fan speeds, the fan table and the modes.
- The owner compared them with MSI Center or HWiNFO and confirmed them, including which
  performance modes MSI Center offers and whether the laptop has a GPU fan.

### 3. Write verification

The release exe cannot write on any model but the verified ones, and it has no switch for it.
Write tests run on a separate verification build made for one laptop:

- It can write only on that one record and firmware; everything else works as in the release.
- It is built from a branch and given only to that owner, with its SHA-256. It is never published
  as a release.
- It starts in dry-run mode, like every M-Tool install. The owner turns dry run off only right
  before step 1.
- M-Tool's write rules are written for the P65 today, so the first other model also needs code
  changes in the write path. Those are reviewed and tested before this stage starts.

Before the first step:

- Close MSI Center and any other fan or EC tool, and stop their services.
- Keep the laptop on AC power.
- Run `M-Tool.exe --dump` and send the file from `%AppData%\M-Tool\dumps`.
- Some values, such as the fan curve's down offsets on WMI1 laptops, cannot be read through WMI.
  If the record needs them, the verification build reads them once through the raw port, and only
  after the owner agrees to that one read.

The steps, in this order. After each one the owner sends the log from `%AppData%\M-Tool\logs` and
a new dump.

1. Unchanged write: write the value a register already holds (for example the current charge
   limit) and read it back. This tests the write protocol without changing anything.
2. Single changes, one at a time, each followed by a return to the old value:
   - the charge limit one step down and back;
   - Cooler Boost on and off, checking that the other bits of its register stay as they were;
   - each performance mode, then back to the starting one.
3. Unchanged fan table: write the factory fan table the laptop already has.
4. Changed fan table: apply the Cool profile, put load on the CPU and check that the fans follow
   the curve. Then return to Default.
5. Fan mode: with a custom table written, watch how the EC behaves in automatic and in advanced fan
   mode, then return to automatic.
6. Persistence: with Cool applied, restart, sleep and fully shut down the laptop. Read the fan
   table after each one.
7. Restore: run `M-Tool.exe --restore --confirm` and check that the factory table is written and
   verified.

Stop at once and report if a read-back does not match, if M-Tool locks writing, or if a fan does
something the step did not ask for. If a fan stops under load or the temperatures keep climbing,
shut the laptop down.

### 4. Write verified (`writeVerified`)

When every step passed:

- The record becomes `writeVerified` and lists the exact firmware versions that were tested.
- The firmware is also added to the allow list in the code. Writing needs both, so a change to the
  JSON alone can never turn writing on, and the code change goes through review.
- The logs and dumps stay attached to the issue as the record's evidence.
- The model ships as writable in a normal release. Any other firmware of the same model stays
  read-only until it is verified too.

## Translations

The texts are in `src/MTool.App/Resources/Strings.<language>.resx` (window, tray, command line)
and `src/MTool.Core/Resources/CoreStrings.<language>.resx` (settings, fan rules, write results).
The English files (`Strings.resx`, `CoreStrings.resx`) are the source. Each text has a comment
that says where it appears and what its placeholders hold.

- To correct a language, change the value in that language's files and open a pull request.
  A native speaker's review removes the "machine-translated" label in the README.
- To add a language, copy both English files to `<language>.resx` names and translate the values.
  Then add the language to `SupportedLanguages` (`src/MTool.Core/Localization/SupportedLanguages.cs`)
  and `SatelliteResourceLanguages` (`src/MTool.App/MTool.App.csproj`). The tests check that every
  key is there and every value formats.

Rules (the tests check the first three):

- Keep every placeholder (`{0}`, `{1:X2}`) and every key.
- Keep these word for word: `M-Tool.exe --unlock --confirm`, `M-Tool.exe --report --wmi2`,
  `settings.json`, `"dryRun": false`, `write-lock.txt`, `winget install namazso.PawnIO`, `PawnIO`,
  `Cooler Boost`, `M-Tool`, `CPU`, `GPU`.
- The tray menu title keeps the English word, as in `Sprache (Language)`, so a user stuck in a
  language they cannot read still finds it.
- Texts whose comment starts with `SAFETY` tell the user whether something was written to the
  laptop, whether the fans are safe, or which command to run. Translate them literally, without
  softening or shortening them.
- Use plain words, not jargon: "laptop", "fan curve", "profile", "monitor-only mode", "dry-run
  (trial) mode". Say what happened, what it means and what to do. Do not write "EC" where the
  English text does not.
- Section headings are upper case where the script has case. Keep button texts short, because the
  window is 380 pixels wide.

## Code

Open an issue before a larger change. YAMDCC, msi-ec and GhostDeck are references for facts only;
do not copy code, files or comments from them (see "Data sources" in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)). Automated tests never touch a real EC; they use
the simulated EC in the test project.
