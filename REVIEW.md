# Review: known limits, risks and next steps

An honest list of what this tool does not handle yet. Items are ordered by
how likely they are to cause trouble on a real edit.

Checked against CapCut desktop 9.7.1 on Windows. "Confirmed" means a real
draft file showed the format. "Assumed" means it is a best guess.

## 1. What is confirmed and what is assumed

| Area | Status | Notes |
| --- | --- | --- |
| Splitting a clip into word clips | Confirmed in CapCut | Opened and displayed correctly |
| Disabling a clip (`V`) | Confirmed in CapCut | Only the segment's own `visible` changes, as in two copies of a real draft (enabled and disabled) |
| Cut and trim (`C`, `Q`, `W`) | Confirmed in CapCut | Cut copies the clip the same way Split does |
| Moving clips between tracks | Confirmed in CapCut | Uses the same new-track format as layering |
| Side-by-side layering | Confirmed in CapCut | Only clip positions change |
| Stroke, shadow, background, curve | Format confirmed | Written output matches a CapCut-made file; not yet opened in CapCut |
| Glow | Format confirmed | Copied from a real glow effect; not yet opened in CapCut |
| New text tracks for layers | Format confirmed | `track_render_index` follows track order in a real 3-track file |
| Numbers in the file | Confirmed by tests | Numbers the tool does not change keep their original text; the golden tests check this |
| Font change by file path | Assumed | CapCut's own fonts may also need `font_id` / `font_resource_id` |
| Preview text size | Assumed | Size-to-pixel factor is a guess; set Preview scale once |
| Saving while CapCut is on its home screen | Assumed | Expected to re-read on open; not tested |
| `Timelines` copies | Assumed | Treated as mirrors of the main file when ids match |
| Background style number | Assumed | Only style `2` has been seen |
| Curve range | Assumed | Slider allows -360 to 360; real limits unknown |

First job after publishing: open one project in CapCut for each "not yet
opened" row and record the result here.

## 2. Possible bugs

### Draft files

- **Other project files are not updated.** Only `draft_content.json` (and
  its `Timelines` copies) is written. `draft_meta_info.json`,
  `draft_content.json.bak`, `template-2.tmp` and cover files keep old data
  such as duration. CapCut has not complained so far, but it is unverified.
- **Mirror files are overwritten with the main file's content.** If a
  `Timelines` copy differs from the main file in small ways, those
  differences are lost on save.
- **A mirror that differs in its clip ids is treated as a separate
  timeline.** The user then edits only one of them, and it is unclear which
  one CapCut loads.
- **Render order is renumbered on every text track after any edit,**
  including tracks the user never touched. CapCut itself leaves stale values
  there, so this is probably harmless, but it is more change than needed.
- **Empty text tracks are removed after every edit.** CapCut does the same,
  but a user could have left one on purpose.
- **Project duration only grows.** It is never shortened after deleting or
  trimming clips.
- **Save is not atomic across files.** Each file is replaced safely, but a
  crash between files leaves the main file and its mirrors out of step. The
  backup still allows recovery.

### Splitting and cutting

- **Keyframes are not handled.** A clip with keyframes (`common_keyframes`,
  `keyframe_refs`) is copied to every word, or to both halves of a cut,
  with the original keyframe times, which will be wrong.
- **Time is divided evenly.** Word length and the audio are ignored. Clips
  from auto captions carry real word timings (`words.start_time`), which are
  currently ignored.
- **Words are found by spaces.** Chinese, Japanese and Thai text is not
  split. Punctuation stays attached to its word. A line break counts as a
  space, so multi-line layouts are flattened.
- **Style range units are detected by matching the end of the last range.**
  Text with emoji or other non-ASCII characters and several style ranges
  could pick the wrong unit.
- **Text templates, bubbles and effect presets** are copied as they are.
  Nothing checks that they still make sense on a single word.
- **Animations longer than a word clip are shortened in proportion.** Loop
  animations are not adjusted.

### Layering

- **Groups ignore meaning.** Runs are chosen only by word length and
  adjacency, so a group can straddle the end of one sentence and the start
  of the next.
- **Adjacent means within 1.5 frames.** Clips with a slightly larger gap are
  never grouped.
- **Stacked layout uses the first word's font size for line spacing.**
  Groups with mixed sizes will be spaced unevenly.
- **Side-by-side layout measures words from the font file.** Stroke, letter
  spacing and kerning are ignored. If the font file is missing, each letter
  counts as 0.55 of the font size, so spacing can be off.
- **Group memory lives in a side file keyed by clip id**
  (`_wordlayers_state.json`). If clips are split, deleted or re-created in
  CapCut, locks and groups can silently disappear or point at nothing.
- **Unlayer restores the end times saved at layering.** If a clip was
  trimmed by hand afterwards, unlayer undoes that trim.

### Styles

- **A style change is written to every style range in the clip.** Per-letter
  colours inside one clip are flattened.
- **Editing a clip's text keeps only its first style range.**
- **Paste style copies almost every field of the text material,** including
  fixed width, alignment and curve. That is intended, but it can surprise.
- **Glow depends on a file in CapCut's cache folder** on this computer. If
  the cache is cleared, or the project moves to another PC, the glow may not
  load.
- **Only one glow type is remembered,** the first one the tool ever sees.
- **Glow, background and shadow offsets are not exposed.**
- **Font list:** only `.ttf` and `.otf` files are listed (`.ttc` collections
  are skipped), and the scan stops at 1,500 fonts.

### Window

- **Edits on large projects are not instant.** With 12,000 clips (30 MB),
  a nudge plus refresh takes about 105 to 130 ms (it was about 200 ms;
  the target is 150 ms), with occasional spikes to about 250 ms. Undo and
  redo take under 1 ms (they were about 150 ms). What is left is mostly the
  tidy-up after each edit (25 to 50 ms) and building the view (70 to 95 ms).
  Split, layer, unlayer, cut, trim, style, paste style and delete still copy
  the whole draft before the edit (about 60 to 75 ms on this project).
- **Undo can keep up to 50 full copies of the draft in memory.** Nudge,
  move, edge trim, text edits, lock and disable keep only the clips they
  touch, but the edits listed above keep a full copy each. Large projects
  (tens of MB) can still use a lot of memory.
- **Settings changes are not part of undo,** although the re-layout they
  trigger is.
- **After an undo back to the saved state the project still shows as
  unsaved.**
- **Two windows on the same project** are not prevented. A save is refused
  when the file changed on disk since it was opened, so the second save
  asks first, but nothing merges the two.
- **Preview gaps:** no video frame, no curve, no letter spacing, no
  automatic line wrapping, no animation. Stroke, shadow and glow sizes are
  approximate.

## 3. Edge cases not yet tested

- Vertical 1080x1920 projects (text size and offsets were only seen at
  1920x1080).
- Projects with video, audio, stickers and effects tracks between text
  tracks.
- Clips with speed changes, or a `source_timerange` that is not null.
- Rotated or scaled text in layered groups.
- Very short clips where a word would get less than one frame.
- A project with more than one timeline.
- Text with only punctuation, only emoji, or leading and trailing spaces.
- Project folders with non-English names or very long paths.
- Drafts stored on OneDrive or another synced folder (file locks, sync
  conflicts with the backup folder).
- Drop-frame frame rates (29.97, 59.94) and frame snapping.
- A draft that CapCut is writing at the moment the tool reads it.

## 4. Security and privacy

- **No server and no network.** The window calls the engine directly.
  Nothing listens on a port, and the tool never contacts the internet.
- **Font files are read by path from the draft.** Only `.ttf` and `.otf`
  files on local drives are opened. Network paths are refused, because
  opening one could leak Windows login hashes to a remote machine.
- **Draft files are treated as data, never as code.** Still, a draft from
  someone else is untrusted input: its font paths and text reach the
  window. Keep treating them as plain data.
- **"Open" accepts any folder path** and will write a backup folder and
  state file there when saving.
- **Draft files contain personal data:** a device id, a hashed MAC address
  and the Windows user name inside paths. Never commit a real
  `draft_content.json` or a backup folder. `.gitignore` already excludes
  them; test fixtures must be made up.
- **No third-party packages.** Only the .NET SDK and WPF, so there is no
  supply-chain exposure beyond .NET itself.
- **Backups pile up inside the project folder** and are never pruned. They
  can be uploaded by cloud sync or shared along with the project by
  accident.

## 5. Real-world use

- **CapCut updates itself.** The draft format can change without notice,
  and some versions encrypt drafts. Read `platform.app_version` on open and
  warn when the version has not been tested.
- **This is unofficial.** Editing project files is not something CapCut
  supports. Check CapCut's terms before promoting the tool, and keep the
  "not affiliated" note in the README.
- **Pro effects stay Pro.** Copying a Pro glow onto more clips does not
  bypass CapCut's export rules.
- **Client work:** always try a new feature on a duplicate of the project
  first. Backups protect the draft file, not media or other project files.
- **The window is Windows only.** On a Mac only the `wordlayers` command
  works; a window there would need a different toolkit.
- **Mac projects: split and stacked layering are confirmed in CapCut.** One
  real project with auto captions opened and displayed correctly in CapCut
  10.0.0 for Mac. Side-by-side layering is not yet checked there. The file
  name (`draft_info.json`), folder and `Timelines` copies come from real
  projects made by CapCut 9.4.0 to 10.0.0 for Mac.
- **The exe is about 140 MB** because it carries .NET with it. It is not
  code-signed, so Windows SmartScreen may warn on first start.
- **CapCut is a trademark.** The tool is called Word Layers and mentions
  CapCut only to say what it works with. Keep it that way, along with the
  "not affiliated" note in the README.

## 6. Requested changes

Reported after using the tool on real projects (2026-11-10). Done in the C#
version: dragging the whole selection, side-by-side layering, collapsible
side panel, `C` / `Q` / `W` keys, resizable panels, icons, playback bar and
app icon. Still open:

1. **Screenshots in the README.** The repository has no images. Add a
   screenshot of the main window and a short before/after of a layered
   group. Take them from a made-up or throwaway project so no real paths,
   names or device data show.

## 7. Improvements, roughly in order of value

1. **Use real word timings** when a clip has them (auto captions), instead
   of dividing time evenly.
2. **Version check on open,** with a clear warning for untested CapCut
   versions.
3. **Sentence-aware grouping:** never group across `.`, `?`, `!` or a long
   pause.
4. **Reload when the project file changes on disk,** to shorten the loop
   with CapCut.
5. **Emphasis rules:** make long or chosen words larger or a different
   colour automatically.
6. **Layering presets** that save a whole set of settings and styles by
   name.
7. **Ripple move and visible snap guides** in the timeline.
8. **Backup pruning** (keep the last N) and a backup list to restore from.
9. **Autosave of unsaved edits** to a recovery file.
10. **Curve and letter spacing in the preview;** a still video frame as the
    preview background.
11. **Keyframe support** when splitting and cutting.
12. **Tests that drive the window,** plus a Windows run in GitHub Actions.
13. **Smaller undo records for the remaining edits** (split, layer, cut,
    trim, style, delete). The frequent small edits already keep only what
    they touch. Next speed targets: the tidy-up after each edit and
    building the view.
