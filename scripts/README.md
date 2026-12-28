# Preparing Panorama resources

Run the commands from the GG1MapChooser source directory with Python 3.10+ and GNU Make. Use a flat folder of images named after internal map keys, such as `de_mirage.png`. Both flat and pooled map lists are supported.

```sh
make pack_panorama MAP_LIST="/path/to/GGMCmaps.json" PREVIEWS="/path/to/pictures"
```

The command generates `dist/ggmc-panorama.zip` and `dist/GG1MapPreviews.json` together. It refuses to overwrite either file. Use `PANORAMA_ARCHIVE` and `PREVIEW_CONFIG` to choose new output paths for a later build.

## Pictures

- Use PNG, JPG or JPEG files. The builder prefers local images. For missing pictures with a `mapid`, it requests preview information from Steam Workshop. Supply all images locally to avoid these requests.
- Use a 320 × 180 PNG for direct copying. JPEGs, resizing and Workshop downloads require Pillow. Images are normalised to 320 × 180 pixels. The script regenerates each `.vtex` descriptor.
- Include `default.png` in the picture folder to replace the repository fallback. The release uses the neutral image in `examples/previews/`. Missing pictures share that default.
- Use letters, digits, underscores and hyphens for map keys. The name `default` is reserved. If a map appears in several pools, keep its Workshop ID consistent.

## Install the pair

1. Extract the ZIP into the content directory of your addon. Keep `panorama/` at its root, with `layout/custom_game/`, `styles/custom_game/` and `images/custom_game/mappreview/` inside it.
2. Compile in CS2 Workshop Tools on Windows, publish your own addon and load the same build on the server and clients.
3. Put the paired `GG1MapPreviews.json` in `csgo/cfg/` beside the map list. The JSON maps keys to `s2r://panorama/images/custom_game/mappreview/` texture paths. The generated stylesheet must match the JSON.

The builder prepares source files only. It does not inspect FTP servers or game map folders, build a VPK inventory or compile the addon. `make plugin` builds the plugin separately. `make preview_panorama` starts the local viewer.
