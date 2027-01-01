# Developer Notes: Laboratory Characters

This document explains how 3D human characters are generated, exported, and loaded in the laboratory scene.

## 1. Generating Characters (HumanGen Web)

The current character asset (`MauiSilkOpenGL/Resources/Raw/Characters/lab_human_female.glb`) was generated with **HumanGen Web** (based on MakeHuman / mpfb2):

- Web generator: https://nastyffm.github.io/HumanGenWeb/
- Source repository: https://github.com/NastyFFM/HumanGenWeb
- License (per `MauiSilkOpenGL/Resources/Raw/Characters/NOTICE.txt`): MakeHuman/mpfb2 mesh, morph targets, and bundled assets are CC0; the HumanGen Web app code is MIT.

### Customizing a Character
HumanGen Web is configured interactively in the browser UI (there are no CLI/URL generation parameters used by this project):
1. Choose base body settings (e.g., gender, age, weight/build, muscle, proportions).
2. Select head/face details, eyes, skin, and hairstyle (e.g., short or long hair).
3. Select clothing/outfit presets.
   - If a specific outfit (such as a soldier uniform) is not available in HumanGen Web's bundled presets, create or dress the character in Blender with MPFB2/MakeHuman assets and export it as a glTF 2.0 binary (`.glb`) file.
4. Select the rig (the existing model uses `game_engine`) and export as `.glb`.

## 2. GLB Loader Requirements (`LaboratoryCharacterModel.cs`)

`MauiSilkOpenGL/LaboratoryCharacterModel.cs` parses the `.glb` directly at runtime and has the following requirements and behaviors:

- **Format**: Valid glTF 2.0 binary (`.glb`) containing both JSON and `BIN` chunks.
- **Mesh Primitives**:
  - Must use triangle mode (`mode == 4`, or omitted which defaults to `4`).
  - Required attribute: `POSITION` (`VEC3`, float `5126`).
  - Optional attributes: `NORMAL` (`VEC3`, float), `TEXCOORD_0` (`VEC2`, float).
  - If a node has a `skin`, `JOINTS_0` (`VEC4`, `UNSIGNED_BYTE` or `UNSIGNED_SHORT`) and `WEIGHTS_0` (`VEC4`, float) are required.
- **Materials & Textures**:
  - Only `pbrMetallicRoughness.baseColorTexture`, `pbrMetallicRoughness.baseColorFactor`, and `alphaMode: "BLEND"` are read.
  - All textures **must be embedded** in the GLB (`image.bufferView`). External texture URIs throw `InvalidDataException`.
  - Textures are decoded via `StbImageSharp` and downscaled so `max(width, height) <= 512` (`MaximumTextureSize = 512`).
  - **Do not vertically flip** textures: glTF 2.0 UV `(0, 0)` is top-left, which matches `StbImageSharp` row `0` uploaded directly to OpenGL / OpenGL ES (`v = 0`).
- **Pose & Scaling**:
  - Skeletal animation is **not** evaluated at runtime; skinning is baked into the rest pose on load.
  - Every loaded character is uniformly scaled so its total height (`maximumY - minimumY`) is `1.75f` meters.

## 3. Adding Multiple Characters to the Lab Scene

The lab scene automatically discovers and loads every `*.glb` file packaged in `MauiSilkOpenGL/Resources/Raw/Characters/`:

- `LaboratoryCharacterModel.DiscoverAssetPaths()` enumerates all `*.glb` files in the packaged `Characters/` folder on Windows, Android, and Mac Catalyst, sorted alphabetically.
- `LaboratoryCharacterModel.LoadAll()` loads each discovered `.glb` with a unique texture prefix (`character_0`, `character_1`, ...) and normalizes its height to `1.75f` meters.
- `LaboratoryScene.CreateMesh()` places all discovered characters into the lab in centered rows facing the player spawn, returning the combined vertex buffer, batches, and character textures to both `LaboratoryGlRenderer` (desktop) and `LaboratoryGlesRenderer` (Android).

To add or remove characters from the lab, simply add or remove `.glb` files in `MauiSilkOpenGL/Resources/Raw/Characters/` and rebuild.

## 4. Adding Weapons (`Resources/Raw/Weapons/*.glb`)

The lab scene also discovers every `*.glb` file packaged in `MauiSilkOpenGL/Resources/Raw/Weapons/` (sorted alphabetically) and attaches them to characters' right hands (`hand_r`):

- `LaboratoryWeapon.LoadAll()` loads all `*.glb` files in `Weapons/` with unique texture prefixes (`weapon_0`, `weapon_1`, ...) using `LaboratoryCharacterModel.LoadProp(...)`.
- If one or more weapon `.glb` files are present, characters whose filename starts with `lab_` (case-insensitive) are posed with `LaboratoryWeapon.RightHandPose` and equipped round-robin from `Weapons/*.glb` on their `hand_r` socket (derived from `hand_r`, `middle_01_r`, and `thumb_01_r`). Other characters (and all characters when `Weapons/` has no `.glb` files) render in their default rest pose without weapons.
- **Recommended weapon `.glb` conventions** (matching `Weapons/tactical_blaster.glb`):
  - Origin `(0, 0, 0)` at the center of the right-hand grip.
  - `+Z` pointing forward along the barrel, `+Y` pointing up (sights/top), `+X` across the weapon's width.
  - Authored in meters (models within `0.08m`–`1.60m` keep their exact scale; out-of-range exports are auto-scaled to `0.45m`).
  - Materials support `baseColorFactor`, embedded `baseColorTexture`, `alphaMode: "BLEND"`, and `emissiveFactor`.

## 5. Laboratory Furniture & Props (`Resources/Raw/LabProps/*.glb`)

All furniture and equipment in the laboratory are loaded at runtime from `MauiSilkOpenGL/Resources/Raw/LabProps/` via `LaboratoryProps.LoadAll()`:

- Built-in props (`lab_workstation.glb`, `lab_desk_pc.glb`, `lab_chair.glb`, `lab_exam_table.glb`, `lab_cabinet.glb`, `lab_bio_pod.glb`, `lab_server_rack.glb`, `lab_crate.glb`) are instanced at curated room positions matching `LaboratoryModel.Obstacles`.
- Any additional custom `.glb` dropped into `Resources/Raw/LabProps/` is automatically discovered and placed along open perimeter slots in the lab (origin at floor center `Y = 0`, `+Z` front, meters).
