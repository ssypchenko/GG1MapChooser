#!/usr/bin/env python3
"""Build the Panorama source archive and server preview mapping from GGMCmaps.json."""

import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import struct
import sys
from tempfile import TemporaryDirectory
from urllib.parse import urlencode, urlsplit
from urllib.request import Request, urlopen
from zipfile import ZIP_DEFLATED, ZipFile

try:
    from PIL import Image, ImageOps
except ModuleNotFoundError:
    Image = None
    ImageOps = None


STEAM_DETAILS = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/"
IMAGE_EXTENSIONS = (".png", ".jpg", ".jpeg")
MAP_KEY = re.compile(r"[A-Za-z0-9_-]+\Z")
WORKSHOP_ID = re.compile(r"[1-9][0-9]{0,19}\Z")
MAP_FIELDS = {"ws", "display", "mapid", "minplayers", "maxplayers", "weight"}
TEXTURES = PurePosixPath("panorama/images/custom_game/mappreview")
TEXTURE_DIR = Path(*TEXTURES.parts[1:])
MAP_VOTE_CSS = Path("styles/custom_game/map_votes_template.css")
DEFAULT_KEY = "default"
MAX_IMAGE_BYTES = 16 * 1024 * 1024
PILLOW_REQUIRED = "Pillow is required to prepare images. Install it with: python3 -m pip install Pillow"
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"

VTEX = '''<!-- dmx encoding keyvalues2_noids 4 format vtex 1 -->
"CDmeVtex"
{
    "m_inputTextureArray" "element_array"
    [
        "CDmeInputTexture"
        {
            "m_name" "string" "Source"
            "m_fileName" "string" "%s"
            "m_colorSpace" "string" "srgb"
            "m_typeString" "string" "2D"
        }
    ]
    "m_outputTypeString" "string" "2D"
    "m_outputFormat" "string" "RGBA8888"
    "m_textureOutputChannelArray" "element_array"
    [
        "CDmeTextureOutputChannel"
        {
            "m_inputTextureArray" "string_array" [ "Source" ]
            "m_srcChannels" "string" "rgba"
            "m_dstChannels" "string" "rgba"
            "m_outputColorSpace" "string" "srgb"
        }
    ]
}
'''


def read_map_list(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict) or not data:
        raise ValueError("GGMCmaps.json must contain a non-empty JSON object")

    maps = {}

    def add_map(key, info):
        if not isinstance(key, str) or not MAP_KEY.fullmatch(key) or key.casefold() == DEFAULT_KEY:
            raise ValueError(f"Invalid or reserved map key {key!r}")
        if not isinstance(info, dict):
            raise ValueError(f"Map {key!r} must contain a JSON object")
        raw_id = info.get("mapid")
        workshop_id = str(raw_id).strip() if raw_id not in (None, "") else ""
        if workshop_id and not WORKSHOP_ID.fullmatch(workshop_id):
            print(f"Warning: ignoring invalid Workshop mapid for {key}", file=sys.stderr)
            workshop_id = ""

        previous = maps.get(key)
        if previous and previous["mapid"] and workshop_id and previous["mapid"] != workshop_id:
            raise ValueError(f"Map {key!r} has different Workshop IDs in more than one pool")
        if previous is None:
            maps[key] = {"mapid": workshop_id}
        elif workshop_id and not previous["mapid"]:
            previous["mapid"] = workshop_id

    for key, info in data.items():
        is_pool = (isinstance(info, dict) and not MAP_FIELDS.intersection(info) and
                   all(isinstance(value, dict) for value in info.values()) and
                   (bool(info) or not MAP_KEY.fullmatch(key)))
        if is_pool:
            for map_key, map_info in info.items():
                add_map(map_key, map_info)
        elif isinstance(info, dict):
            add_map(key, info)
        else:
            raise ValueError(f"Entry {key!r} must contain a JSON object")

    if not maps:
        raise ValueError("GGMCmaps.json contains no map entries")
    return maps


def find_local_previews(directory, maps):
    available = {}
    for image in sorted(directory.iterdir(), key=lambda item: item.name.casefold()):
        if image.is_file() and image.suffix.lower() in IMAGE_EXTENSIONS:
            available.setdefault(image.stem.casefold(), []).append(image)

    result = {}
    missing = []
    for key, info in maps.items():
        candidates = available.get(key.casefold(), [])
        image = next((candidate for extension in IMAGE_EXTENSIONS for candidate in candidates
                      if candidate.suffix.lower() == extension), None)
        if image:
            result[key] = image
        elif info["mapid"]:
            missing.append((key, info["mapid"]))
        else:
            result[key] = None
    return result, missing


def workshop_preview_urls(missing):
    if not missing:
        return {}

    ids = sorted({workshop_id for _, workshop_id in missing})
    details = {}
    for start in range(0, len(ids), 50):
        batch = ids[start:start + 50]
        form = {f"publishedfileids[{index}]": workshop_id
                for index, workshop_id in enumerate(batch)}
        form["itemcount"] = len(batch)
        request = Request(STEAM_DETAILS, data=urlencode(form).encode("ascii"))
        try:
            with urlopen(request, timeout=30) as response:
                payload = json.load(response)
            response_data = payload.get("response") if isinstance(payload, dict) else None
            items = (response_data.get("publishedfiledetails")
                     if isinstance(response_data, dict) else None)
            if not isinstance(items, list):
                raise ValueError("Steam returned an unexpected Workshop details response")
            details.update(
                (str(item.get("publishedfileid", "")), item)
                for item in items
                if isinstance(item, dict) and item.get("publishedfileid") is not None
            )
        except (OSError, ValueError, KeyError) as error:
            print(f"Warning: could not read Workshop details: {error}", file=sys.stderr)

    urls = {}
    for key, workshop_id in missing:
        item = details.get(workshop_id, {})
        url = item.get("preview_url") if item.get("result") == 1 else None
        if isinstance(url, str) and urlsplit(url).scheme == "https" and urlsplit(url).netloc:
            urls[key] = url
        else:
            urls[key] = None
    return urls


def download_preview(url):
    if not url:
        return None
    try:
        with urlopen(Request(url, headers={"User-Agent": "GG1MapChooser-PanoramaBuilder/1.0"}), timeout=30) as response:
            if urlsplit(response.geturl()).scheme != "https":
                raise ValueError("Workshop preview redirected away from HTTPS")
            image_data = response.read(MAX_IMAGE_BYTES + 1)
        if not image_data or len(image_data) > MAX_IMAGE_BYTES:
            raise ValueError("Workshop preview is empty or exceeds 16 MiB")
        return image_data
    except (OSError, ValueError) as error:
        print(f"Warning: could not download Workshop preview: {error}", file=sys.stderr)
        return None


def png_dimensions(source):
    if isinstance(source, bytes):
        header = source[:24]
    else:
        with source.open("rb") as image_file:
            header = image_file.read(24)
    if len(header) < 24 or header[:8] != PNG_SIGNATURE or header[12:16] != b"IHDR":
        return None
    return struct.unpack(">II", header[16:24])


def normalise_image(source, destination):
    if Image is None or ImageOps is None:
        if not isinstance(source, bytes) and source.suffix.lower() != ".png":
            raise ValueError(PILLOW_REQUIRED)
        dimensions = png_dimensions(source)
        if dimensions is None:
            print(f"Warning: invalid PNG preview {source}", file=sys.stderr)
            return False
        if dimensions != (320, 180):
            raise ValueError(PILLOW_REQUIRED)
        destination.parent.mkdir(parents=True, exist_ok=True)
        if isinstance(source, bytes):
            destination.write_bytes(source)
        else:
            shutil.copyfile(source, destination)
        return True
    try:
        if isinstance(source, bytes):
            from io import BytesIO
            image = Image.open(BytesIO(source))
        else:
            image = Image.open(source)
        with image:
            thumbnail = ImageOps.fit(ImageOps.exif_transpose(image).convert("RGB"), (320, 180))
            destination.parent.mkdir(parents=True, exist_ok=True)
            thumbnail.save(destination, format="PNG")
    except (OSError, Image.DecompressionBombError) as error:
        print(f"Warning: invalid preview image {source}: {error}", file=sys.stderr)
        return False
    return True


def write_texture(source, key):
    texture = TEXTURES / f"{key}.vtex"
    image = TEXTURES / f"{key}.png"
    texture_file = source / TEXTURE_DIR / f"{key}.vtex"
    texture_file.parent.mkdir(parents=True, exist_ok=True)
    texture_file.write_text(VTEX % image.as_posix(), encoding="utf-8")
    return "s2r://" + texture.as_posix()


def build_sources(template, preview_dir, local_previews, maps, urls, staging):
    panorama = staging / "panorama"
    shutil.copytree(template / "panorama", panorama,
                    ignore=shutil.ignore_patterns(".DS_Store"))
    textures = panorama / TEXTURE_DIR
    if textures.exists():
        shutil.rmtree(textures)
    textures.mkdir(parents=True)

    default_image = next(
        (candidate for candidate in sorted(preview_dir.iterdir(), key=lambda item: item.name.casefold())
         if candidate.is_file() and candidate.stem.casefold() == DEFAULT_KEY and
         candidate.suffix.lower() == ".png"),
        None,
    )
    bundled_default = template / "panorama" / TEXTURE_DIR / "default.png"
    if default_image is None or not normalise_image(default_image, textures / "default.png"):
        default_image = bundled_default
        if not normalise_image(default_image, textures / "default.png"):
            raise ValueError(f"Could not read fallback image {default_image}")
    fallback = write_texture(panorama, DEFAULT_KEY)

    local_count = 0
    workshop_count = 0
    preview_map = {}
    for key in maps:
        source = local_previews[key]
        is_local = source is not None
        if source is None and urls.get(key):
            source = download_preview(urls[key])

        if source is not None and normalise_image(source, textures / (key + ".png")):
            uri = write_texture(panorama, key)
            preview_map[key] = uri
            if is_local:
                local_count += 1
            else:
                workshop_count += 1
        else:
            preview_map[key] = fallback

    rules = []
    for uri in sorted(set(preview_map.values()) - {fallback}):
        digest = hashlib.sha256(uri.encode("utf-8")).hexdigest()
        rules.append(f'.map-preview.preview-{digest} {{ background-image: url("{uri}"); }}')
    css_path = panorama / MAP_VOTE_CSS
    css_text = css_path.read_text(encoding="utf-8")
    css_text = re.sub(
        r'(?m)^\.map-preview\.preview-[0-9a-f]{64} \{ background-image: url\("s2r://panorama/images/custom_game/mappreview/[A-Za-z0-9_-]+\.vtex"\); \}\s*\n?',
        "",
        css_text,
    )
    css_path.write_text(css_text.rstrip() + "\n\n" + "\n".join(rules) + "\n", encoding="utf-8")
    return preview_map, local_count, workshop_count


def build(map_list, preview_dir, archive, preview_config):
    if archive.resolve() == preview_config.resolve():
        raise ValueError("The Panorama archive and JSON output must be different files")
    if archive.suffix.lower() != ".zip":
        raise ValueError("The Panorama archive must use the .zip extension")
    if archive.name == "GG1MapPreviews.json":
        raise ValueError("The Panorama ZIP cannot be named GG1MapPreviews.json")
    if archive.exists() or preview_config.exists():
        raise FileExistsError("An output file already exists. Choose a new ZIP and JSON path.")
    if not preview_dir.is_dir():
        raise ValueError(f"Preview directory not found: {preview_dir}")

    maps = read_map_list(map_list)
    local_previews, missing = find_local_previews(preview_dir, maps)
    if (Image is None or ImageOps is None) and missing:
        raise ValueError(PILLOW_REQUIRED)
    urls = workshop_preview_urls(missing)
    template = Path(__file__).resolve().parent.parent / "Panorama"
    archive.parent.mkdir(parents=True, exist_ok=True)
    preview_config.parent.mkdir(parents=True, exist_ok=True)

    with TemporaryDirectory(prefix="ggmc-panorama-build-", dir=archive.parent) as directory:
        staging = Path(directory)
        preview_map, local_count, workshop_count = build_sources(
            template, preview_dir, local_previews, maps, urls, staging)
        json_stage = staging / "GG1MapPreviews.json"
        json_stage.write_text(json.dumps(preview_map, indent=2, ensure_ascii=False) + "\n",
                              encoding="utf-8")
        archive_stage = staging / archive.name
        with ZipFile(archive_stage, "x", compression=ZIP_DEFLATED) as output:
            for file in sorted((staging / "panorama").rglob("*")):
                if file.is_file():
                    output.write(file, file.relative_to(staging).as_posix())

        if archive.exists() or preview_config.exists():
            raise FileExistsError("An output file appeared during the build. No output was replaced.")
        archive_created = False
        config_created = False
        try:
            with archive.open("xb") as output:
                archive_created = True
                with archive_stage.open("rb") as source:
                    shutil.copyfileobj(source, output)
            with preview_config.open("xb") as output:
                config_created = True
                with json_stage.open("rb") as source:
                    shutil.copyfileobj(source, output)
        except BaseException:
            if archive_created:
                archive.unlink(missing_ok=True)
            if config_created:
                preview_config.unlink(missing_ok=True)
            raise

    fallback_count = len(maps) - local_count - workshop_count
    print(f"Created {archive} and {preview_config}")
    print(f"Maps: {len(maps)}. Local images: {local_count}. Workshop images: {workshop_count}. Fallbacks: {fallback_count}.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--map-list", type=Path, required=True, help="GGMCmaps.json from the server")
    parser.add_argument("--preview-dir", type=Path, required=True, help="flat directory of local PNG, JPG, or JPEG previews")
    parser.add_argument("--archive", type=Path, required=True, help="new ZIP containing panorama/ at its root")
    parser.add_argument("--preview-config", type=Path, required=True, help="new server-side GG1MapPreviews.json")
    args = parser.parse_args()
    try:
        build(args.map_list, args.preview_dir, args.archive, args.preview_config)
    except (OSError, ValueError, json.JSONDecodeError) as error:
        print(f"Error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
