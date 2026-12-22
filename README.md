<p align="center">
  <img src="docs/images/icon.png" width="120" alt="LinearFrame">
</p>

<h1 align="center">LinearFrame</h1>

<p align="center">
  <b>Screenshots, a player for practically every format, and a quick video editor — for Windows.</b><br>
  Light, fast and quiet in the tray, with the polish and simplicity of macOS.
</p>

<p align="center">
  <a href="https://github.com/striktooo/LinearFrame/releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/striktooo/LinearFrame?label=download&style=for-the-badge&color=0A84FF"></a>
  <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-1f2937?style=for-the-badge&logo=windows">
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-34C759?style=for-the-badge"></a>
</p>

<p align="center">
  <a href="README.pl.md">🇵🇱 Po polsku</a> ·
  <a href="#download">Download</a> ·
  <a href="#features">Features</a> ·
  <a href="#under-the-hood">Under the hood</a> ·
  <a href="#build-from-source">Build</a>
</p>

![LinearFrame capture overlay](docs/images/hero.png)

---

## Features

### 📸 Screenshots that feel like ⌘⇧4
Press **Ctrl + Shift + 4** and the screen freezes and dims. **Drag** to select any area — or just **click a window** to grab
exactly that window. Press **Ctrl + C** (or Enter): the shot goes to the clipboard *and* is saved as a PNG in `Pictures\LinearFrame`.
A floating thumbnail slides into the corner — click it to edit, drag it straight into a chat or an e-mail.

- Bind it to whatever suits you: a combination, **a single key** (End, F13, PrintScreen…) or **a side mouse button**
  (Mouse 4 / Mouse 5) — plus an optional second shortcut. Click the empty desktop to grab a whole monitor.
- Pick the output size right in the toolbar: **Original, Full HD, 2K, 4K or 8K**.
- **Ctrl + C + C** (C twice, Ctrl held) *adds* the shot to the ones already in the clipboard — up to 10 — and one Ctrl+V pastes
  them all into a chat, a mail or a folder. A normal Ctrl+C replaces the clipboard as always; **Ctrl+Shift+Backspace** (or your
  own shortcut) empties it.
- **T** (or the text button) copies the **text** in the selection instead of the picture — offline, whatever it is written in:
  Polish or English, Russian, Arabic, Greek, Hindi, Japanese, Korean, Chinese… ([the list](#%EF%B8%8F-pictures-too)).
  A **QR code** in the selection gets a button that opens its link (also on the thumbnail afterwards).
- Multi-monitor and per-monitor-DPI aware; captures real physical pixels. Arrow keys nudge the selection pixel by pixel.

### ✨ HD captures — really rendered at up to 4×, never upscaled
A screenshot normally holds exactly the pixels that are on your screen — zoom in on a small button and you see squares.
With **HD captures** on, LinearFrame re-renders what you selected instead: the window under the selection is moved for a
split second onto an invisible *virtual screen* that runs at 200–400 % scaling. Windows then tells the app to draw itself
for that scaling — exactly what happens when you drag a window onto a 4K or 8K monitor — LinearFrame captures that picture
and puts the window back. The frozen overlay hides all of it; your real monitor, its resolution and its scaling are never touched.

- Text, icons and vector UI come out with **2×, 3× or 4× the pixels per side**, drawn by the app itself. No AI, no upscaling.
- Honest by design: LinearFrame checks that the new picture shows the same content *and* really carries more detail. Where an
  app can't do that (the desktop and taskbar, old apps without high-DPI support, video frames) you get the normal screenshot,
  and the preview says why.
- One-time set-up in *Settings → HD captures*: a small open-source driver for the virtual screen
  ([Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver), MIT) is downloaded, verified and
  installed — Windows asks you to confirm. The virtual screen is only attached while a capture is being rendered.

### ✏️ Markup — and frames that grow
![Editor](docs/images/editor.png)

Arrows, highlighter, pen, text, numbered steps and a **blur/pixelate** tool for
anything private — it can't be worked out again from the squares, not even a short number. Every mark stays editable (move, resize, recolour) with unlimited undo. **Text** is the video editor's caption
tool itself: TikTok Sans with an outline, a plate or plain, white, black or any colour from the palette, and the iPhone emoji
gallery; drag a corner to resize — the lines stay as you typed them.

**Crop & extend** is the trick you won't find elsewhere: drag the frame *outwards* and LinearFrame detects the background colour
of the screenshot and fills the new space with it — seamlessly. One click gives you **16:9, 4:3, 1:1 or 9:16** with an even margin,
so two labels from a grey interface become a clean 4K slide:

![Crop & extend](docs/images/extend.png)

### 🎬 A player for practically everything
![Player](docs/images/player.png)

MP4, MOV/HEVC from an iPhone, MKV, WebM, AVI, FLV, TS, AV1, VP9… and audio — MP3, FLAC, M4A, WAV, OGG, Opus. Hardware decoding,
QuickTime-style controls that disappear while you watch, a window that keeps the video's aspect ratio, audio/subtitle tracks,
and **copy or save the frame on screen**. Music shows its cover and the **whole song as a waveform** the moment it opens — click or
drag on it to jump around; cover, title and waveform grow with the window.

**Windows open where you left the last one.** Put a song in the corner of the screen and close it: the next song, film or
picture opens in that corner, just as far from the edges, whatever size its window needs — on the same monitor, too.

### 🖼️ Pictures, too
Open a JPG, PNG, HEIC, WebP… with LinearFrame and it lands in a clean viewer: fitted to the window (never stretched past 100 %),
the wheel zooms where the cursor is, drag to look around, double-click for actual pixels. Phone photos stand the right way up,
a copy as big as you see it appears instantly and every pixel is decoded only when you zoom in. **← →** walk through the
folder without waiting (the next picture is ready before you ask), **Edit** opens the markup editor.

**Live Text**, like on an iPhone: the text in a picture is recognised in the background — the cursor turns into a text cursor over
it, drag to select words (a double-click takes the line), **Ctrl+C** copies them, the text button copies everything. A QR code in
the picture gets a button that opens its link. Neat handwriting is read too; scribbles may not be.

Text recognition runs entirely on your PC, with the models of **PaddleOCR PP-OCRv6**: one finds every line at any angle — in a
screenshot, on a parcel label, on a page shot from the side, a number printed up the side of a barcode — a quick one reads it,
and a thorough one takes a second look at every word the first wasn't sure of. There is no language to choose:

- **Latin letters** — Polish, English, German, French, Spanish, Czech, Turkish and the others (Vietnamese only without some of
  its double accents)
- **Russian, Ukrainian, Bulgarian, Serbian**… · **Greek** · **Arabic, Persian** (Urdu: short pieces) · **Hindi** · **Tamil** ·
  **Telugu** · **Thai** · **Korean** · **Japanese** · **Chinese**

### ✂️ Video editor — cuts, captions, layers, pictures, a banner, any format
![Video editor](docs/images/video-editor.png)

Click ✂️ in the controls (or press **E**) and the editor opens under the video, with the film strip and the waveform:

- **Split** at the playhead and **Delete** pieces — cut out as many fragments as you like. **Join** adds another video after this one.
- **Text** — captions in TikTok's own font (TikTok Sans): white with a black outline by default, a background plate, or plain;
  any size; drag them anywhere on the video (they snap to the middle), double-click to retype. Colour: **white**, **black**,
  or the **colour wheel** — it opens a palette with every colour, the caption follows the mouse over it, and the colours you
  used lately wait underneath. Select a part of the text first and only that part takes the colour. **Aa** switches to a font
  of your own: import `.ttf` / `.otf` files once, they stay in the list.
- **Layers** — duplicate the video (**Format** → the copy button, or **Ctrl+D** with nothing picked up) and the same video is
  there once more, in a frame of its own with its own zoom. A 16:9 stream becomes a 9:16 clip with the
  camera on the upper half and the game on the lower one: the first layer shares the frame with the video — two halves, each
  filled — then the wheel zooms into what the cursor is on (up to 24×, enough for a small camera picture in a corner) and
  dragging moves the video inside its frame. The frame's handles change what part of the picture a layer takes, the knob under
  its top edge moves the whole layer; frames snap to the edges, the middle and each other. Every layer has its bar on the time
  line and can be there for only a part of the video.
- **Picture** — puts a picture (a logo, a meme, a photo) on the video: move it, resize it, trim its bar on the time line.
- **Duplicate** (Ctrl+D) makes a second one of whatever is picked up — a layer, a picture, a caption, an emoji; **Mirror**
  flips a layer, the video itself, a picture or an emoji.
- **The lanes under the film strip are the stack on the video**: the top lane is in front. The banner is always on top, then
  captions and pictures, the layers of the video at the bottom. Drag a bar up or down and it goes in front of or behind the
  others — sideways it moves in time, as before.
- **Emoji** — the smiley next to the caption opens the real iPhone emoji gallery (Apple's artwork, downloaded once): recently
  used first and a search in Polish and English ("serce", "ogień", "fire"…). A caption of just an emoji is a sticker.
- **Banner** — puts your brand banner (a video with transparency, e.g. a ProRes 4444 .mov) at the playhead: the video keeps
  playing for 0.7 s, freezes while the banner plays and moves again 0.4 s before the banner ends. Move it on the video or on the
  timeline, resize it, **Top / Middle / Bottom**. Right-click the button to pick another banner file.
- **Format** — 9:16, 1:1, 4:5, 16:9 or the original; fit or fill, zoom and drag the video inside the frame, blurred or black
  background, resolution.

The preview plays live in the player (the GPU frames the video, the banner runs in a layer of its own; with video layers the
frame is drawn by the very filter graph that makes the file), with undo/redo for everything. **Save as new clip** or **Replace original** (the original goes to the Recycle Bin): cuts of one file are copied
bit for bit — no quality loss, seconds even for 4 GB; everything else is rendered once to MP4 (H.264), on the graphics card when
there is one (NVIDIA, AMD, Intel), frame-exact, with the banner's sound mixed in.

### 📚 Library, settings and quiet automatic updates
| | |
|---|---|
| ![Library](docs/images/library.png) | ![Settings](docs/images/settings-light.png) |

LinearFrame lives in the tray at **0 % CPU**. New versions download in the background, are verified (SHA-256) and installed
**while you're not using the app** — no installer, no admin rights, no server: updates come straight from this repository's Releases.
An update usually downloads only the app itself (a few MB); .NET and the engines are fetched again only when they actually changed.

---

## Download

1. Download **`LinearFrame-x.y.z-win-x64.zip`** from [**Releases**](https://github.com/striktooo/LinearFrame/releases/latest).
2. Unzip the whole folder first (right-click → *Extract all*; it cannot start from inside the ZIP), then run
   **`LinearFrame.exe`**. Nothing to install — the .NET it runs on is in the folder.
3. **The first time, Windows shows a blue window — "Windows protected your PC". Click *More info*, then *Run anyway*.**

<img src="docs/images/first-run.png" width="760" alt="The blue Windows window: 1 - More info, 2 - Run anyway">

<details>
<summary><b>Why does Windows warn — and is it safe?</b></summary>

LinearFrame is not code-signed yet. Microsoft Defender SmartScreen shows this window for every program without a digital
signature until enough people have run that exact file — and for an unsigned program the count starts again with every
version ([Microsoft's description](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)).
It means "this file is not known yet", not "a virus was found": the antivirus part of Defender scans the package like any
other download and finds nothing (every release is checked that way before it is published).

- You see the window **once**. Later versions install themselves from inside the app and never show it.
- Every release is built from the source in this repository, and each ZIP comes with its SHA-256 checksum.
- On PCs where **Smart App Control** is on (many new Windows 11 PCs) there is no *Run anyway*: Windows lets
  `LinearFrame.exe` start, then blocks the unsigned `LinearFrame.dll`, and the app quits without a window (the event
  log says *An Application Control policy has blocked this file*, 0x800711C7). Windows offers no exception for a single
  app, so on such a PC LinearFrame runs only once it is signed. Code signing is planned.
</details>

<details>
<summary><b>Uninstall</b></summary>

Settings → switch off *Start with Windows* (and *HD captures → Remove the driver*, if you installed it), quit the app
(tray icon → *Quit*), then delete the folder and the *LinearFrame* shortcut in the Start menu. If you made LinearFrame the
default app for videos, music or pictures, pick another one in Windows Settings → Default apps. Settings are in
`%APPDATA%\LinearFrame`, logs and caches in `%LOCALAPPDATA%\LinearFrame`, your screenshots in `Pictures\LinearFrame`.
</details>

It starts the moment you sign in to Windows — through a small task of your own in Task Scheduler, no admin rights (programs in
the classic "Run" list are held back by Windows for 20–30 s); switch it off in Settings. To open videos, music or pictures with it by default: *Player → Use LinearFrame for videos, music and pictures*;
every format then gets its own flat icon — a blue film, a pink note, a green picture with the format on a label — so a folder
shows at a glance what is what; video files also get **Edit with LinearFrame** in the classic context menu.

## Keyboard

| Where | Keys |
|---|---|
| Anywhere | **Ctrl+Shift+4** capture (or your own key / mouse button) · **Ctrl+Shift+Backspace** empty the clipboard |
| While selecting | **Ctrl+C / Enter** copy & save · **Ctrl+C+C** add to the clipboard · **T** copy the text · **E** edit · **Ctrl+S** save as · **Esc** cancel · **arrows** nudge · right-click clears |
| Editor | **V P H A T N B** tools · **C** crop & extend · **Ctrl+Z / Ctrl+Shift+Z** · **Ctrl+C** copy · **Ctrl+S** done |
| Player | **Space** pause · **← →** 5 s · **J L** 10 s · **, .** frame step · **↑ ↓** volume · **M** mute · **F** full screen · **Ctrl+C** copy frame · **E** video editor |
| Video editor | **Space** play · **← →** one frame (**Shift** 1 s) · **S** split · **Delete** delete · **T** text · **I** picture · **Ctrl+D** duplicate (nothing picked up: the video, as a layer) · **Ctrl+Z / Ctrl+Y** · **Esc** done / leave |
| Pictures | **← →** previous / next · **wheel** zoom · **double-click**, **0 / 1** whole picture / actual pixels · **Ctrl+C** copy (the selected text first) · **Ctrl+A** select all text · **E** edit · **Esc** close |

Command line: `LinearFrame.exe video.mp4` · `--trim video.mp4` · `--cut video.mp4` · `--capture` · `--settings` · `--exit`

---

## Under the hood

LinearFrame is a single C# / .NET 10 WPF app with a hand-made macOS-style theme (light & dark), talking directly to Win32,
plus battle-tested engines shipped next to the exe: **mpv** for playback, **FFmpeg** for editing and **ONNX Runtime** with
PaddleOCR's models for reading text.

```mermaid
flowchart LR
    subgraph Capture
      HK["RegisterHotKey<br/>Ctrl+Shift+4"] --> BB["GDI BitBlt<br/>monitor under the cursor first"]
      BB --> OV["WPF overlay per monitor<br/>DWM-cloaked until painted"]
      OV -- "Ctrl+C" --> OUT["Clipboard: PNG + DIB<br/>Pictures\LinearFrame"]
      OV -- "E" --> ED["Markup editor"]
      ED --> EX["Lanczos-3 + anti-ringing<br/>vector redraw → Full HD…8K"]
    end
    subgraph Player
      F["file"] --> MPV["libmpv · D3D11 · hwdec<br/>native child window"]
      UI["transparent WPF overlay<br/>(all input, auto-hide)"] -.-> MPV
      ED2["Video editor<br/>EDL preview in mpv"] --> FF["ffmpeg: cuts copied bit for bit,<br/>the rest one filter graph · NVENC/AMF/QSV"]
    end
```

<details>
<summary><b>Capture pipeline</b></summary>

- `RegisterHotKey` on a hidden window — zero polling, zero CPU while waiting. Side mouse buttons need a `WH_MOUSE_LL` hook; it exists
  only while a mouse button is bound, runs on its own thread (the mouse never waits for the UI) and swallows just that click.
- The monitor under the cursor is captured first (GDI `BitBlt` of the DWM-composed desktop, ~30 ms for 1080p) and its overlay
  is shown immediately; the other monitors follow a moment later. Overlay windows are created **DWM-cloaked** and revealed only
  after their first frame is painted, so there's no flash. After start-up a tiny cloaked, click-through overlay is drawn in a
  corner of every monitor, so the overlay's code and WPF's Direct3D device for each screen are ready before you press the
  shortcut (again after a display change and after waking from sleep) — the very first capture is as fast as every later one.
- Click-a-window uses `EnumWindows` + `DWMWA_EXTENDED_FRAME_BOUNDS` (real bounds without the invisible resize border),
  skipping cloaked, click-through and fully transparent overlay windows.
- Everything is in physical pixels; WPF runs Per-Monitor-V2 DPI aware.
</details>

<details>
<summary><b>Start-up: nothing is loaded at the moment you need it</b></summary>

- LinearFrame starts when you sign in and, a few seconds later, goes through the motions once **out of sight**: the capture
  overlay is drawn on every monitor, libmpv and FFmpeg are loaded, a player window plays a one-second silent clip (video
  output, hardware decoder, shaders) and the viewer opens a small picture — in DWM-cloaked windows that never take the
  focus, and never while a game or a film fills the screen. The first screenshot, film or photo after a restart is then as
  quick as the tenth.
- `LinearFrame.exe` is a small launcher (0.2 MB) next to `LinearFrame.dll`, running on its own copy of .NET in the `runtime`
  folder (`AppHostRelativeDotNet` - nothing to install, and it looks nowhere else). Up to 1.2.0 it was one self-contained
  146 MB exe, and that is what made the first screenshot after a restart wait for seconds: an antivirus reads such a file from
  end to end the first time it is touched after a restart and after every update of its definitions (Microsoft Defender:
  about 4 s for this one) — and the exe is touched all the time: WPF asks it for its icon whenever a window is created
  (`ExtractIconEx`), and opening a file with LinearFrame starts it once more. A small exe is read in no time; the libraries
  are checked once, when they load.
- A second start (a file opened from Explorer) only looks for the running copy's lock and hands its command line over with
  `WM_COPYDATA`, before any UI library is loaded — about 0.1 s.
- Windows reads a program without a signature through before **every** start — 0.4 to 0.6 s for the 100 MB of `ffmpeg.exe`,
  and a film strip used to need 48 starts — unless that program is running already. So while FFmpeg is wanted now and then, one
  of them waits for input that never comes (0.2 MB of memory, no processor time; it ends with LinearFrame) and all others are
  there in 15 ms.
</details>

<details>
<summary><b>Text recognition</b></summary>

- Five steps, all on the processor through ONNX Runtime: a detector (PP-OCRv6 tiny) marks every line of text and each one is cut
  out straight; a quick recogniser (PP-OCRv6 tiny) reads them all and says how sure it is of every letter; words with a letter
  below 97 % go to a bigger one (PP-OCRv6 small, five times slower, gets ł, ą and ź right); lines it can make nothing of are
  mostly another script — which one shows in the letters it took them for — and go to that script's own recogniser; small slips
  (0/O, a lost accent) are put right with Windows' spelling dictionaries.
- The models' weights are stored as 16-bit numbers: eleven models in 49 MB, with the same readings. They are loaded when they
  are needed and let go 90 seconds later.
</details>

<details>
<summary><b>HD captures</b></summary>

- The canvas is an indirect-display (IddCx) virtual monitor from the open-source Virtual Display Driver. While idle it is
  detached from the desktop (`ChangeDisplaySettingsEx` with a zero size); for a capture it is attached at 3840×2160 … 7680×4320
  with 200–400 % scaling (`DisplayConfigSetDeviceInfo`, the call the Settings app itself uses). No admin rights after set-up.
- The window that owns the selection comes from the z-order snapshot taken when the screen was frozen. It is moved with
  `SetWindowPos(SWP_ASYNCWINDOWPOS)`; Windows sends it `WM_DPICHANGED`, the app lays itself out at the same logical size with
  N× the pixels, and afterwards it is put back into the exact rectangle it came from.
- The virtual screen is read with `BitBlt` until the picture is stable, then verified against the frozen 1× capture:
  registration (best offset within ±14 px on blurred greyscale), structural similarity (zero-mean normalised correlation)
  and a *detail gain* test — a real N× render has about N times the edge energy of the same picture merely stretched
  (measured: 3.8 for a real 4× render, 0.75 for a stretched one). Stretched or changed content is rejected and the normal
  capture is used, so the result is never a blurry enlargement.
- Big selections are rendered at a lower factor (a whole window at 4× would be a 30-megapixel picture).
- Set-up: the driver ZIP comes from its GitHub release, is checked against a pinned SHA-256 and installed by an elevated
  copy of the app through SetupAPI (what `devcon install` does).
</details>

<details>
<summary><b>Editor & export</b></summary>

- Non-destructive document: original pixels + a *frame* rectangle (crop or extend, may reach beyond the image) + vector annotations.
- **Background detection**: the dominant colour of a two-pixel ring around the image (5-bit quantised histogram) fills extended areas.
- **Pixelate** doesn't store what it hides. The usual mosaic - every square the average of what was under it - can be undone
  where it covers small writing: draw every possible text, pixelate it, see which one matches. Here a square gets only the
  colour of its wider surroundings and a brightness drawn by lot; the self-test plays the attacker and has to fail.
- **Export**: the visible part of the screenshot is resampled with a separable, multi-threaded **Lanczos-3** filter with
  **anti-ringing** (no halos around UI edges), then every annotation is re-drawn as vectors at the target resolution — arrows
  and text stay razor sharp even at 8K. 16:9 frames land exactly on 1920×1080 / 2560×1440 / 3840×2160 / 7680×4320.
- Clipboard gets both a PNG stream (keeps transparency, used by browsers, Discord, Slack, Office) and a classic DIB.
</details>

<details>
<summary><b>Player</b></summary>

- **libmpv** renders into a native child window with its own D3D11 swap chain and hardware decoding (`hwdec=auto-safe`,
  e.g. d3d11va) — the smoothest path on Windows.
- Controls live in a separate transparent WPF window that sits exactly over the video and receives all input
  (resize edges included). While you watch, mpv stops notifying the UI about the playback position, so the UI thread sleeps.
- mpv events are read on a background thread and coalesced into at most ~8 UI updates per second.
</details>

<details>
<summary><b>Video editor</b></summary>

- Three time lines: the clips joined end to end (captions and banners are anchored here, so they stay with "their" moment when
  something before them is cut), the kept pieces (what mpv plays as one EDL timeline) and the finished video (plus the banner
  freezes). A freeze is mpv pausing itself on the exact frame (checked on mpv's event thread) while a clock runs.
- Format preview: mpv renders only into the part of the frame the video covers and `video-zoom`/`video-pan` put the picture where
  it is - the GPU does it, playback stays as smooth as without a format. The blurred background is a WPF layer behind it.
- Video layers: one FFmpeg filter graph (`EditGraph`) puts the frame together - the canvas (black, or a blurred copy of the
  video) and every layer cut out of the clip *before* it is scaled (crop → scale → exact crop), so a camera picture zoomed in
  twenty times costs as much as the small piece it is. The same graph, at the size the frame has on screen, runs inside mpv
  as a `lavfi` video filter (the decoder hands its frames over in memory for it) - what is seen is what is saved. A paused
  mpv needs 80–250 ms for every change (it decodes its frame again), too slow to follow a hand: while a layer is dragged, the
  editor draws the layers itself from the frame under the playhead, with every move of the mouse, and mpv catches up underneath.
- The banner preview is a click-through layered window fed with premultiplied frames that FFmpeg decodes on the fly, at exactly
  the size shown, into a short queue (a handful of frames, however big the window).
- **Copy** (only cuts of one file): one piece = `ffmpeg -ss -t -c copy` (MP4/MOV keep a frame-accurate start thanks to an edit
  list); several pieces = the concat demuxer reading the file's in/out points (every later piece starts on a keyframe, found
  without decoding via `-c copy -f framecrc`). With B-frames such joins aren't frame-exact, so those are rendered instead.
- **Render**: one FFmpeg filter graph - every clip decoded once, frame-exact trims, each freeze read through its own input and
  held with `tpad`, every piece framed onto the canvas (scale/crop/pad or a blurred copy), the banner cropped to the box where it
  really is on its canvas (found once with `alphaextract,bbox`), captions and emoji as pictures from the same drawing code as the
  preview, sound concatenated with silence in freezes and the banner's sound mixed in. Encoder: NVENC → AMF → QSV → x264.
- *Replace original* stops playback, moves the original to the Recycle Bin and restores the file's dates.
</details>

<details>
<summary><b>Automatic updates (no server needed)</b></summary>

1. Twice a day: `GET api.github.com/repos/striktooo/LinearFrame/releases/latest` (just the version number — no telemetry).
2. A newer release → download the smallest package that fits the installed copy and verify it against the published
   `.sha256`: `-app.zip` (only the app's own files, a few MB), `-update.zip` (the app and its .NET) or the full
   `-win-x64.zip`. A smaller package's `.sha256` also lists the files it counts on being installed already (the engines,
   .NET) with their checksums — a copy that has exactly those takes it, any other one takes the next bigger package.
3. While nothing is on screen, the files are swapped in place: Windows lets a running exe/DLL be *renamed*, so the old ones
   become `*.old`, the new ones are copied in, and the app restarts itself (rolling back if anything fails).
4. The new instance cleans up (old binaries, a replaced .NET version). A version guard prevents update loops. It can be
   switched off in Settings.
</details>

<details>
<summary><b>Measured performance</b> (Ryzen 7 5800X, RTX 4070, Windows 11, three 1080p monitors)</summary>

| Scenario | Result |
|---|---|
| Idle in the tray | **0 % CPU**, ~7 MB working set |
| Ctrl+Shift+4 → overlay on screen | **~75–130 ms** (monitor under the cursor), ~250 ms for all three |
| First film after a restart | window with its first picture after **~0.2 s** — like every later one |
| A file opened from Explorer | ~0.1 s until the running app has it |
| A song opened → its whole waveform (3½ min MP3) | **~0.3 s** |
| A film opened in the editor → its film strip (1 min of 1080p60) | full after **~0.7 s**, every picture exact after ~5 s |
| 1080p30 H.264 playback, controls hidden | **~0.6 % of total CPU** (≈10 % of one core, hardware decoding) |
| Lossless cut-out of a 10 s clip | ~2–3 s, clean decode |
| 520×300 screenshot → 8K export | ~2.4 s resample + ~2 s PNG |
</details>

<details>
<summary><b>Privacy</b></summary>

No accounts, no telemetry, no analytics — nothing about you or your files is sent anywhere. LinearFrame goes online for
three things only: the update check against this repository's GitHub Releases and the download of an update (you can switch
it off); the emoji pictures, fetched once from jsDelivr the first time you open the emoji gallery; and the virtual display
driver, fetched from its GitHub repository when you switch HD captures on. Screenshots never leave your PC unless you share them.
</details>

---

## Build from source

Requirements: Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/striktooo/LinearFrame
cd LinearFrame
pwsh scripts/fetch-deps.ps1            # downloads libmpv, ffmpeg, the text models and the current .NET into ./deps
dotnet run --project src/LinearFrame   # run it
pwsh ./build.ps1                       # dist/LinearFrame-<version>-win-x64.zip
```

Self-test (~1 min — capture, resampling, markup, crop & extend, trim/cut of MP4/MKV/MP3 with decode checks, libmpv, the video
editor's time lines, lossless joins and a full render with a banner freeze; it opens a few windows and injects test key presses):

```powershell
src\LinearFrame\bin\Debug\net10.0-windows\LinearFrame.exe --selftest $env:TEMP\lf-test
```

Releases are built by GitHub Actions: push a tag `vX.Y.Z` → the workflow builds the ZIP and publishes it; installed copies
update themselves within half a day.

```
src/LinearFrame/
  Core/      settings, tray, hotkeys, IPC, theme, localisation (PL/EN), updater
  Capture/   screen capture, window detection, selection overlay, floating thumbnail
  Editor/    markup document, tools, crop & extend, exporter (Full HD … 8K)
  Imaging/   pixel buffers, Lanczos resize, background detection, PNG/JPG, clipboard
  Player/    libmpv interop, player window + overlay, ffmpeg helpers
    Edit/    video editor: edit model, timeline, captions, Apple emoji, banner preview, export
  UI/        main window (library / player / settings), icons, controls
  Dev/       self-test and the generator of these README images
```

## Ideas for later

AI upscaling (Real-ESRGAN via DirectML) · scrolling screenshots · screen recording to MP4/GIF ·
pinning a screenshot on top of everything · code signing.

## License

LinearFrame's code is **MIT** — see [LICENSE](LICENSE). The downloadable package also contains mpv and FFmpeg (GPL);
see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Made with care in Poland 🇵🇱.
