# CapCut Word Layers

A small window for CapCut desktop projects that turns a text clip into
word-by-word captions: one clip per word, short words stacked into layers,
with a timeline you can edit by hand.

Built and tested against CapCut desktop 9.7.1 on Windows. CapCut's project
format is undocumented, so other versions may behave differently.

This is an unofficial tool. It is not affiliated with or endorsed by CapCut
or Bytedance.

## Run it

1. Close CapCut.
2. Start `WordLayers.exe`. It is one file and needs nothing else installed.
3. Pick a project, edit, press **Save**, then open CapCut.

Every save first copies the project files into `_wordlayers_backups` inside
the project folder. **Restore backup** puts the newest copy back.

If you close the window with unsaved changes, it asks whether to save.

## What it does

| Action | Key | Effect |
| --- | --- | --- |
| Split into words | `S` | One clip per word, back to back, same style and animation |
| Layer short words | `G` | Runs of short words stay on screen together, each on its own track |
| Unlayer | `U` | Puts a layered group back the way it was |
| Cut | `C` | Cuts clips in two at the playhead |
| Trim left / right | `Q` / `W` | Removes the part of a clip left / right of the playhead |
| Disable / enable | `V` | Hides clips the same way CapCut's own disable does |
| Delete | `D` or `Delete` | Removes the selected clips |
| Lock / unlock | `L` | Split, layer, cut, trim, disable and style changes skip locked clips; they show striped with a padlock |
| Copy / paste style | `Ctrl+Shift+C` / `Ctrl+Shift+V` | Copies a clip's whole look, including effects with no controls here |

Split, layer, unlayer, cut and trim use the selected clips, or every clip
when nothing is selected. The other actions need a selection.

You can also drag clips to move or trim them (all selected clips move
together, also to another track), drag text in the preview to place it, and
change font, size, color and effects in the side panel. Layering can stack
words top to bottom or place them side by side. The **Keys and mouse**
section of the side panel lists every key.

## Good to know

- The preview shows text only, and sizes and effects are approximate. If
  text looks bigger or smaller than in CapCut, change **Preview scale** in
  the Layering section once.
- Stroke, shadow, glow, background and curve have controls. Glow needs one
  example first: add glow to any text clip in CapCut once and open that
  project here. The tool remembers it for every project after that.
- CapCut does not re-read a project that is open in its editor, and it
  overwrites the file when it saves. Go back to CapCut's home screen (or close
  CapCut) before saving here. The window warns you if CapCut is running.
- Nothing leaves your computer. The tool has no network access.
- If something fails, see `%LOCALAPPDATA%\WordLayers\wordlayers.log`.

## Development

Needs the .NET 10 SDK on Windows. No other packages.

Run the window from source:

    dotnet run --project src/WordLayers.App

Run the tests (close CapCut first):

    dotnet run --project tests/WordLayers.Tests

Build the single `WordLayers.exe` into `publish/`:

    dotnet publish src/WordLayers.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish

After cloning, turn on the repository's git hooks once:

    git config core.hooksPath .githooks

The older Python version (`wordlayers.pyw`, `engine.py`, `ui.html`) is still
in the repository and will be removed once the C# version has been checked
in CapCut.

Known limits and planned work are in `REVIEW.md`.
