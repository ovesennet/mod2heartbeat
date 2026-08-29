# mod2hb — Amiga MOD to Heartbeat Soundtracker converter

**Written by Arctic Retro 2026. This program is open source.**

The complete source is in [`src/`](src) and you are free to read it, build it, change it and pass
it on. If you improve the conversion, please share it back.

NOTE: This tool has only been tested on a Windows machine, but should work on Mac and Linux too if it has .net 9 or higher installed.

---

## What it does

`mod2hb` converts an **Amiga ProTracker/Soundtracker module** (`.mod`) into a song image for
**Heartbeat Soundtracker**, the Ultimate Audio tracker for the **Commodore 64 Ultimate**.

The two formats have almost nothing in common, so this is a real conversion rather than a
repackaging:

| | Amiga MOD | Heartbeat Soundtracker |
|---|---|---|
| Samples | 8 bit, ~8 kHz, max 64 KB, mono | 16 bit, 44100 Hz, in a 16 MB REU |
| Channels | 4 (up to 8 in later variants) | 7 Ultimate Audio + 8 SIDs |
| Pattern cell | note + sample + effect + parameter | note **or** one track command |
| Song image | one file loaded into 68k RAM | raw REU image, samples on bank boundaries |

`mod2hb` resamples every instrument to 16 bit 44100 Hz, rebuilds the patterns, the pattern order
and the tempo, and — because Heartbeat has no effect column — **plays the module tick by tick**
and makes the Heartbeat channels follow the result as closely as the format allows.

The result is a `.reu` file. Copy it to the C64 Ultimate and open it in Heartbeat Soundtracker or the standalone player. It needs a **C64 Ultimate
with a 16 MB REU, Ultimate Audio and turbo enabled** — these songs cannot play on an original C64.

## Requirements

* Nothing but the executable to run a release build — the .NET runtime is included.
* .NET 9 SDK (or newer) to build from source.
* A C64 Ultimate with Ultimate Audio to play the result.

## Releases

A release is a single self contained executable per platform; unzip it and run it, there is
nothing to install.

| Platform | Archive | Executable |
|---|---|---|
| Windows x64 | `mod2hb-<version>-win-x64.zip` | `mod2hb.exe` |
| Linux x64 | `mod2hb-<version>-linux-x64.zip` | `mod2hb` (`chmod +x mod2hb` first) |
| macOS Apple Silicon | `mod2hb-<version>-osx-arm64.zip` | `mod2hb` (`chmod +x mod2hb`, then allow it in Gatekeeper) |

Build them yourself with:

```
.\build-release.ps1
```

which runs the tests, publishes every platform into `release\` and zips each one. Use
`-Runtimes win-x64` for a single platform and `-SkipTests` to skip the test run.

## Building

```
dotnet build src\MOD2Heartbeat.sln -c Release
```

The executable is `src\Mod2Heartbeat.Cli\bin\Release\net9.0\mod2hb.exe`.

Run the tests with:

```
dotnet test src\MOD2Heartbeat.sln
```

## Usage

```
mod2hb <input_file_path> <output_file_path> [options]
mod2hb <input_folder>    <output_folder>    [options]
```

Called with the wrong number of file arguments it prints the usage to stderr and exits with 1.
`-h` prints the extended help and exits with 0.

### Single file

```
mod2hb tune.mod tune.reu
```

Converts one module. Next to the output it also leaves the **unpacked, editable form** of the
song (see below), so you can tweak it and convert again:

```
mod2hb tune.mod tune.reu
notepad tune_unpacked\song.txt
mod2hb tune_unpacked\song.txt tune.reu
```

### Whole collection

```
mod2hb C:\music\mods C:\music\heartbeat
```

When the first argument is an existing **folder**, every `.mod` below it is converted and written
as `<name>.reu` into the output folder using the **same subfolder structure**. No intermediate
files are left behind unless you pass `--keep-unpacked`. A module that fails is reported on
stderr, its half written output is deleted, the rest of the collection is still converted, and the
exit code is 1 if anything failed.

Modules are converted **in parallel, one per cpu core** — conversion is CPU bound (mostly
resampling), so this scales almost linearly: 80 modules take 2.47 s sequentially and 0.44 s on 16
cores. Use `--jobs <n>` to change it, or `--jobs 1` for one at a time in name order. The output is
identical either way.

### Parameters

| Parameter | Meaning |
|---|---|
| `<input_file_path>` | an Amiga `.mod` file, or an unpacked `song.txt` |
| `<output_file_path>` | the Heartbeat Soundtracker song image (`.reu`) |
| `<input_folder>` / `<output_folder>` | batch mode: convert every `.mod` below the input folder |
| `--work-dir <dir>` | where to write the unpacked song and wav files (default: `<output>_unpacked`) |
| `--keep-unpacked` | also write the unpacked song when converting a folder |
| `--jobs <n>` | modules to convert in parallel (default: one per cpu core, `--jobs 1` = sequential) |
| `--rows <1\|2>` | Heartbeat rows per MOD row (default: 2 when the song fits, see *Row subdivision*) |
| `--amiga-pan` | reproduce the hard Amiga left/right channel panning instead of centring |
| `--author <name>` | author name stored in the song (default: taken from the module message) |
| `-h`, `--help` | extended help |

Exit code is `0` on success and `1` on any error.

### The intermediate files

Before converting, `mod2hb` unpacks the module into a form you can edit in a text editor:

```
tune_unpacked\
    song.txt        the song, samples, order and patterns as plain text
    bassdrum.wav    one 16 bit mono PCM file per sample, 44100 Hz
    lead.wav
    sample3.wav     when the MOD sample has no usable name
```

Wav files are named after the MOD sample names where possible, otherwise `sample0.wav`,
`sample1.wav` and so on. Feed the `song.txt` back to `mod2hb` to convert your edited version —
including replaced or re-recorded wav files.

## Technical information

### Sample conversion

MOD samples are signed 8 bit at whatever rate the note implies (C-2 ≈ 8287 Hz on PAL). Every
sample is resampled to **44100 Hz, 16 bit signed mono** with a Blackman windowed sinc kernel
(16–128 taps depending on the ratio), because 44100 Hz is Heartbeat's C-4 reference pitch. Loop
points are mapped through the same ratio. Finetune becomes the slot's signed finetune value.

### Note mapping

Heartbeat's internal pitch is `note << 6`, i.e. **1/64 of a semitone**, and `$26` is C-4 = 44100
Hz. MOD C-2 therefore becomes Heartbeat C-4: `hbNote = $26 + modNoteIndex − 24`. Notes that would
fall outside the range are shifted down an octave and reported.

A MOD note may name no sample, in which case the channel keeps the sample it already had, even
across a pattern boundary — and that sample's finetune decides which semitone the Amiga period
rounds to. `ChannelEntryScanner` walks the order list once to work out which sample each channel
holds when a pattern starts, and both the unpacker and the effect engine are seeded from it, so
these notes keep their sample and land on the right semitone.

### The effect engine

Heartbeat has no effect column, so a per-row translation of MOD effects is impossible. Instead:

1. Each MOD row is played for `speed` ticks with ProTracker semantics, tracking period, volume and
   panning per tick.
2. The tick trace is sampled into the output rows, **averaged** over the ticks each row covers.
   Slow vibrato, slides and fades are followed; anything faster than the row rate averages out
   instead of aliasing.
3. On a row with a note, the note is emitted using a sample slot chosen for the volume (quantised
   to 4 steps) and the panning at that moment. Extra slots are copies that **share the sample
   data**, so they cost no extra memory — the same trick the Heartbeat author recommends.
4. On a row without a note, the converter emits the single track command that fixes the biggest
   audible difference between what Heartbeat is doing and what the MOD would sound like:

| Command | Fixes |
|---|---|
| `Vo` (`$89`) | channel volume, 0–63 |
| `Fi` (`$83`) | pitch, signed 1/64 semitone, ±2 semitones |
| `Pa` (`$80`) | panning, 0–15 |
| tied note | re-bases the pitch instantly when a slide runs past the `Fi` range, without retriggering the sample |

Volume error scores 1 per step, pitch error 0.5 per 1/64 semitone (ignored below ≈6 cents), panning
3 per step; the highest score wins the cell. Being out of tune is more objectionable than being
slightly too loud, so pitch is weighted above volume.

This is what keeps volume slides (`Axy`, `5xy`, `6xy`), set volume (`Cxx`), portamento (`1xx`,
`2xx`, `3xx`), fine slides (`E1x`, `E2x`, `EAx`, `EBx`), note cut (`ECx`), note delay (`EDx`),
retrigger (`E9x`), finetune (`E5x`), panning (`8xx`) and slow vibrato/tremolo audible.

Handled structurally instead: `Fxx` speed/tempo becomes a `Bt` command on the Cmd channel, `Dxx`
pattern break shortens the pattern with `Le`, and a backwards `Bxx` position jump becomes the
sequencer loop entry.

### Sample offset (`9xx`)

`9xx` starts a sample `xx × $100` bytes in. Roughly a third of the modules in a typical collection
use it, and songs built from long pre-rendered phrases (the "mod2smp" style) depend on it
completely: playing such a sample from the start plays the wrong part of the phrase, which sounds
like the wrong note.

Heartbeat can express this. **Loop mode 3** is a *cropped one-shot*: the player starts at the
slot's loop start and plays until the loop end without looping. `mod2hb` therefore allocates an
extra slot per distinct offset, with the loop start set to the offset mapped through the resample
ratio and the loop end at the end of the sample. Those slots are copies that share the sample
data, so they cost no extra REU memory — only a slot.

Two cases are still dropped and reported: an offset past the end of the sample, and an offset on a
sample that loops (mode 3 cannot loop, and losing the loop would be worse). If the extra slots
make otherwise identical patterns differ enough to break the 64 pattern limit, the song is
converted a second time without offsets rather than being rejected, and this is reported.

The intermediate `song.txt` carries a `sourcerate` column per sample for this: it is the playback
rate of the original 8 bit sample, and together with the wav's sample rate it gives the resample
ratio that turns a MOD byte offset into a position in the wav.

### Row subdivision

By default **one MOD row becomes two Heartbeat rows at double the BPM**. That doubles the
resolution of all of the above and leaves a free cell next to every note, so a note and a
correction no longer compete for the same cell. It is used only when the song still fits into 64
patterns, 254 sequencer steps and 319 BPM, and when the MOD speed is at least 2. `--rows 1` turns
it off.

`bpm = tempo × 6 × subdivision / speed`, clamped to 64–319.

### Song image layout

The `.reu` file is a raw REU image starting at address 0. The layout was reverse engineered from
the C64 assembly source of the Heartbeat player and verified byte for byte against a song saved by
the editor:

| Address | Contents |
|---|---|
| `$000000` | 32 byte ASCII signature `Heartbeat Soundtracker Song v1.0` |
| `$000400` | `$0400` bytes of notepad, 25 lines × 40 columns, in C64 screen codes |
| `$00E000` | `$2000` bytes of song data (sequencer, sample slots, title, author, tempo, SID settings) |
| `$010000` | patterns; pattern *n* at `(n + $0F) × $1000`, 64 rows of 64 bytes |
| bank 5+ | sample data, each sample starting on a 64 KB bank boundary |

A pattern row is 64 bytes: 7 Ultimate Audio channels as (note, sound) pairs, then the SID columns,
then the command channel. Note `$00` is empty, `$01` is note off, `$02–$5F` is a note and
`$80–$8A` is a track command with the second byte as its parameter. A note with sound `$00` is a
tied note.

### Metadata

MOD has no message chunk — authors traditionally write credits and greetings into the 22 character
**sample name** fields as a block that reads vertically down the sample list. `mod2hb` collects
those into the `[Description]` section of `song.txt` and puts them on the **notepad page** of the
Heartbeat song. An author credit found in that text (`music by …`, including the form where the
name is on the following line) becomes the song author, unless you pass `--author`.

### Memory

Folder mode may run over thousands of modules in one process, so the converter keeps no state
between files, streams the image straight to disk instead of building it in memory, and stores
each sample only once. Peak memory is roughly the size of one song's PCM data, times the number of
parallel jobs.

## What is missing from the conversion

The formats are genuinely different, and the author of Heartbeat Soundtracker put it well: *"You
could maybe transfer samples and note data, patterns and song pattern list, but everything else
works differently."* Expect a recognisable, playable song rather than an identical one.

**Not converted at all**

* **Arpeggio (`0xy`)** — Heartbeat has no arpeggio and no cell left to fake it with.
* **Pattern loop (`E6x`)** — the sequencer has no loop counter.
* **Impulse Tracker (`.it`), XM and S3M** are not supported. `.it` is a different format
  (instruments, envelopes, new note actions, compressed samples) and typically uses far more than
  Heartbeat's 7 channels.

**Approximated**

* **Sample offset (`9xx`)** is reproduced with a cropped one-shot slot copy, except on samples that
  loop and offsets past the end of the sample, which are dropped and reported.

* **Channels above the seventh.** Heartbeat has 7 Ultimate Audio channels, so an 8CHN/10CH module
  keeps the 7 channels that play the most notes and drops the rest. The dropped channels are still
  played by the effect engine, so their tempo changes, pattern breaks and position jumps still
  apply — only their notes are lost, and the conversion report says how many.

* **Vibrato and tremolo** faster than the output row rate average out instead of being reproduced,
  so fast wobbles come out flatter than on the Amiga.
* **Volume, pitch and panning corrections compete for one cell per row.** Only the largest error is
  fixed on any given row, so simultaneous slides on the same channel lose detail.
* **Pitch corrections are limited to ±2 semitones** around the note; longer slides are re-based
  with a tied note, which is instant rather than continuous. A tied note does not reload the
  slot's finetune, so the re-based note is chosen to absorb the finetune the channel is carrying;
  only the rounding to a whole semitone is left, and the next row corrects that.
* **Slides do not carry across pattern boundaries** — the sample a channel holds is carried over (so
  a note that names no sample still plays), but a volume or pitch slide that runs over the end of a
  pattern restarts from the note's own volume and pitch. This is what allows identical patterns to
  be shared. A pattern that is used more than once is seeded from its first use.
* **Sample quality cannot be recovered.** 8 bit ~8 kHz material is resampled cleanly, but it is
  still 8 bit ~8 kHz material.
* **SID voices, wavetable instruments and filters** are not used at all; only the 7 Ultimate Audio
  channels are.

**Hard limits** (a module that exceeds one of these is rejected, see below)

* 64 patterns of 64 rows, 64 sample slots, 254 sequencer steps.
* 16 MB of sample data in total, each sample starting on a 64 KB REU bank boundary.

Everything that was dropped is counted and listed after each conversion, so you always know what
changed.

## Why some modules fail

A few modules cannot be converted at all. mod2hb prints the reason and an explanation, skips the
module and carries on with the rest of the folder; the exit code is 1 if anything failed, and the
failing modules are listed again at the end of a batch run.

```
mod2hb: 2 module(s) failed:
  GAMES\DieSiedler.mod
    The song needs 75 patterns, Heartbeat Soundtracker supports 64.
  ...

  Why 2 module(s) failed:
    Heartbeat Soundtracker has 64 pattern slots. mod2hb already shares every pattern
    ...
```

These are the reasons:

**Too many patterns.** Heartbeat has 64 pattern slots. mod2hb already shares every pattern that is
used more than once, and falls back to one Heartbeat row per MOD row when the doubled row rate
would not fit, so a module that still needs more than 64 really does contain that many *different*
patterns. Long, non repetitive modules run into this: out of a 3155 module test collection, 8 hit
this limit, needing 65 to 83 patterns. Nothing can be left out without changing the music, so the
song is skipped rather than silently truncated. Shortening the module, or splitting it into two
songs in a tracker first, lets it through.

**Too many sample slots.** Heartbeat has 64 sample slots and no volume column, so every volume and
panning variant of a sample needs its own slot (they share the sample data, so they cost no extra
memory). A module that plays many samples at many different levels can run out. mod2hb quantises
the volume to reduce this, but the limit is hard.

**Samples do not fit the REU.** Samples become 16 bit 44100 Hz and each one starts on a 64 KB bank
boundary, so a module with very long samples can outgrow the 16 MB REU even after mod2hb stores
them at a lower pitch and compensates with the slot note pitch.

**Not a MOD file.** The header is damaged, the file is truncated, or it is a different tracker
format. Impulse Tracker (`.it`), FastTracker (`.xm`) and Scream Tracker (`.s3m`) are not supported
even though players like VLC handle them, because they are genuinely different formats — `.it` in
particular uses instruments, envelopes and often far more than 7 channels.

**Empty or damaged song data.** No channels, an empty pattern order, or an order that references no
existing pattern.

Note that a module with **more than 7 channels does not fail**: the 7 channels that play the most
notes are kept and the rest are dropped with a warning.

## Repository layout

```
src\                    Visual Studio solution
    Mod2Heartbeat.Core      reader, resampler, effect engine, converter, writer
    Mod2Heartbeat.Cli       the mod2hb command line tool
    Mod2Heartbeat.Tests     unit and end to end tests
mod\                    example modules and the MOD format specification
tools\                  verify_reu.py, an independent checker for a converted song
build-release.ps1       builds the self contained releases
```

## Credits

Heartbeat Soundtracker is by its own author; this converter is an independent tool and is not
affiliated with it. The song format was documented by reading the C64 assembly source of the
Heartbeat player and comparing it with a song saved by the editor.
