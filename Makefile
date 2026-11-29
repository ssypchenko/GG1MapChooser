PYTHON ?= python3
DOTNET ?= dotnet
NODE ?= node
PREVIEW_PORT ?= 4173
PLUGIN_OUT ?= dist/GG1MapChooser
MAP_LIST ?=
PREVIEWS ?= Panorama/panorama/images/custom_game/mappreview
PANORAMA_ARCHIVE ?= dist/ggmc-panorama.zip
PREVIEW_CONFIG ?= dist/GG1MapPreviews.json

.PHONY: help pack_panorama plugin preview_panorama

help:
	@echo 'make preview_panorama [PREVIEW_PORT=4173]'
	@echo 'make plugin [PLUGIN_OUT=dist/GG1MapChooser]'
	@echo 'make pack_panorama MAP_LIST=path/to/GGMCmaps.json [PREVIEWS=path/to/mapPreviews]'
	@echo 'Optional outputs: PANORAMA_ARCHIVE=dist/ggmc-panorama.zip PREVIEW_CONFIG=dist/GG1MapPreviews.json'

plugin:
	"$(DOTNET)" build GG1MapChooser.csproj -c Release --output "$(PLUGIN_OUT)"

preview_panorama:
	"$(NODE)" tools/panorama-viewer/server.mjs "$(PREVIEW_PORT)"

pack_panorama:
	$(if $(strip $(MAP_LIST)),,$(error Set MAP_LIST to the GGMCmaps.json path))
	"$(PYTHON)" scripts/Build-PanoramaAddon.py --map-list "$(MAP_LIST)" --preview-dir "$(PREVIEWS)" --archive "$(PANORAMA_ARCHIVE)" --preview-config "$(PREVIEW_CONFIG)"
