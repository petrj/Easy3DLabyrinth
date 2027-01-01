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

Currently, the lab renderer loads a single hardcoded character:

- `MauiSilkOpenGL/LaboratoryCharacterModel.cs` hardcodes `AssetPath = "Characters/lab_human_female.glb"`.
- `MauiSilkOpenGL/LaboratoryScene.cs` (`CreateMesh`) calls `AddHumanoid` twice with that same `CharacterAsset` at `(-1.35f, 0, 0)` and `(1.35f, 0, 0)`, applying a tint only to texture `"character:7"`.
- `MauiSilkOpenGL/OpenGL/LaboratoryGlRenderer.cs` and `MauiSilkOpenGL/Platforms/Android/LaboratoryGlesRenderer.cs` upload all textures exposed by `LaboratoryScene.CharacterTextures`.

To support multiple distinct characters (e.g. a soldier, different body types, different hairstyles):
1. Place each exported `.glb` in `MauiSilkOpenGL/Resources/Raw/Characters/`.
2. Update `LaboratoryCharacterModel.Load` to accept an asset path (and prefix texture names per asset, e.g. `"{assetKey}:{imageIndex}"`, so texture keys in `LaboratoryScene.CharacterTextures` do not collide).
3. Update `LaboratoryScene` to load each `LaboratoryCharacterAsset`, expose all of their textures through `CharacterTextures`, and pass the desired asset into `AddHumanoid`.
4. Remove or parameterize the hardcoded `"character:7"` shirt-tint check and the `1.75f` height normalization if characters should keep distinct heights or have different material indices.
