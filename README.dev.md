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
4. **Important:** Select the **`game_engine` rig** before exporting as `.glb` so the character includes accurate per-vertex skin weights for walking, sitting, and weapon attachment. (Unskinned exports still work via automatic humanoid rigging, but embedded `game_engine` skin weights produce cleaner shoulder/hip/finger deformations.)

## 2. GLB Loader Requirements (`LaboratoryCharacterModel.cs`)

`MauiSilkOpenGL/LaboratoryCharacterModel.cs` parses the `.glb` directly at runtime and has the following requirements and behaviors:

- **Format**: Valid glTF 2.0 binary (`.glb`) containing both JSON and `BIN` chunks.
- **Mesh Primitives**:
  - Must use triangle mode (`mode == 4`, or omitted which defaults to `4`).
  - Required attribute: `POSITION` (`VEC3`, float `5126`).
  - Optional attributes: `NORMAL` (`VEC3`, float), `TEXCOORD_0` (`VEC2`, float).
  - If a node has a `skin`, `JOINTS_0` (`VEC4`, `UNSIGNED_BYTE` or `UNSIGNED_SHORT`) and `WEIGHTS_0` (`VEC4`, float) are required.
- **Materials & Textures**:
  - Reads `pbrMetallicRoughness.baseColorTexture`, `pbrMetallicRoughness.baseColorFactor`, `emissiveFactor`, and `alphaMode: "BLEND"`.
  - All textures **must be embedded** in the GLB (`image.bufferView`). External texture URIs throw `InvalidDataException`.
  - Textures are decoded via `StbImageSharp` and downscaled so `max(width, height) <= 512` (`MaximumTextureSize = 512`).
  - **Do not vertically flip** textures: glTF 2.0 UV `(0, 0)` is top-left, which matches `StbImageSharp` row `0` uploaded directly to OpenGL / OpenGL ES (`v = 0`).
  - Opaque textures exported with `alphaMode: "BLEND"` are automatically promoted to opaque; genuinely transparent textures (hair cards, eyelashes, eyebrows) use a two-pass cutout (`alpha >= 0.5`, depth-writing) + soft-edge blend (`0.02 <= alpha < 0.5`) pipeline.
- **Pose, Skinning & Scaling**:
  - Every loaded character is uniformly scaled so its total height (`maximumY - minimumY`) is `1.75f` meters with feet planted at `Y = 0`.
  - Runtime GPU skeletal skinning evaluates up to `28` bones per character every frame (see Section 6).

## 3. Adding Multiple Characters to the Lab Scene

The lab scene automatically discovers and loads every `*.glb` file packaged in `MauiSilkOpenGL/Resources/Raw/Characters/`:

- `LaboratoryCharacterModel.DiscoverAssetPaths()` enumerates all `*.glb` files in the packaged `Characters/` folder on Windows, Android, and Mac Catalyst, sorted alphabetically.
- `LaboratoryCharacterModel.LoadAllSkinned()` loads each discovered `.glb` with a unique texture prefix (`character_0`, `character_1`, ...), normalizes its height to `1.75f` meters, and prepares indexed GPU-skinned buffers.
- `LaboratoryScene.CreateScene()` assigns each character its role based on filename (`soldier*`, `office_female*`, `player`, or static NPC), lays out the room shell and `LabProps/*.glb` furniture, and passes animated instances and textures to both `LaboratoryGlRenderer` (desktop) and `LaboratoryGlesRenderer` (Android).

To add or remove characters from the lab, simply add or remove `.glb` files in `MauiSilkOpenGL/Resources/Raw/Characters/` and rebuild.

## 4. Adding Weapons (`Resources/Raw/Weapons/*.glb`)

The lab scene also discovers every `*.glb` file packaged in `MauiSilkOpenGL/Resources/Raw/Weapons/` (sorted alphabetically) and attaches them to characters' right hands (`hand_r`):

- `LaboratoryWeapon.LoadAll()` loads all `*.glb` files in `Weapons/` with unique texture prefixes (`weapon_0`, `weapon_1`, ...) using `LaboratoryCharacterModel.LoadProp(...)`.
- If one or more weapon `.glb` files are present, characters whose filename starts with `soldier` (case-insensitive) are equipped round-robin from `Weapons/*.glb` on their `hand_r` socket (derived from `hand_r`, `middle_01_r`, and `thumb_01_r`) and patrol the lab.
- Characters whose filename starts with `office_female` are seated automatically at the nearest empty PC desk (`lab_desk_pc.glb` / `lab_chair.glb`) with a typing animation.
- A character named `player.glb` becomes the controllable lab avatar with a third-person orbiting camera clamped inside the room bounds (if omitted, the lab uses first-person view).
- Other characters render stationary in their default rest pose without weapons.
- **Recommended weapon `.glb` conventions** (matching `Weapons/tactical_blaster.glb`):
  - Origin `(0, 0, 0)` at the center of the right-hand grip.
  - `+Z` pointing forward along the barrel, `+Y` pointing up (sights/top), `+X` across the weapon's width.
  - Authored in meters (models within `0.08m`–`1.60m` keep their exact scale; out-of-range exports are auto-scaled to `0.45m`).
  - Materials support `baseColorFactor`, embedded `baseColorTexture`, `alphaMode: "BLEND"`, and `emissiveFactor`.

## 5. Laboratory Furniture & Props (`Resources/Raw/LabProps/*.glb`)

All furniture and equipment in the laboratory are loaded at runtime from `MauiSilkOpenGL/Resources/Raw/LabProps/` via `LaboratoryProps.LoadAll()`:

- Built-in props (`lab_workstation.glb`, `lab_desk_pc.glb`, `lab_chair.glb`, `lab_exam_table.glb`, `lab_cabinet.glb`, `lab_bio_pod.glb`, `lab_server_rack.glb`, `lab_crate.glb`) are instanced at curated room positions matching `LaboratoryModel.Obstacles`.
- Any additional custom `.glb` dropped into `Resources/Raw/LabProps/` is automatically discovered and placed along open perimeter slots in the lab (origin at floor center `Y = 0`, `+Z` front, meters).

## 6. Skeletal Rigging, GPU Skinning & Procedural Animation

To add new animated characters cleanly, follow these rig and animation details used by `LaboratoryCharacterModel.cs`, `LaboratoryCharacterAnimator.cs`, `LaboratoryGlRenderer.cs`, and `LaboratoryGlesRenderer.cs`:

### Expected Skeleton (`game_engine` Rig)
- **Coordinate System & Bone Axes**: HumanGen Web's `game_engine` rig exports all joint nodes with world-aligned rest orientations:
  - `+X` = character's left, `-X` = character's right
  - `+Y` = up
  - `+Z` = forward (facing direction)
- **Active Animated Bones (≤ 28 bones for OpenGL ES 2.0 compatibility)**:
  - `Root`, `pelvis`
  - Legs: `thigh_l`, `calf_l`, `foot_l`, `ball_l`, `thigh_r`, `calf_r`, `foot_r`, `ball_r`
  - Torso & Head: `spine_01`, `spine_02`, `spine_03`, `neck_01`, `head`
  - Arms: `clavicle_l`, `upperarm_l`, `lowerarm_l`, `hand_l`, `clavicle_r`, `upperarm_r`, `lowerarm_r`, `hand_r`
  - For `office_female*` characters, `ball_l/r` and `clavicle_l/r` are collapsed so 8 individual typing finger knuckle bones (`index_01_l/r`, `middle_01_l/r`, `ring_01_l/r`, `pinky_01_l/r`) stay live (`19 + 8 = 27 <= 28`).
- **Finger Bone Collapsing**:
  - The full `game_engine` rig has 53 joints (30 finger joints). OpenGL ES 2.0 guarantees only 128 `vec4` vertex uniforms (~28–30 `mat4` matrices).
  - At load time, static finger poses (`LaboratoryWeapon.RightHandFingerPose` for `soldier*`, or curved `02`/`03` typing arch `OfficeTypingFingerPose` for `office_female*`) are baked into model space first; then collapsed finger joints merge onto their kept parent bone (`hand_l`/`hand_r` or `*_01_*`).
  - This keeps the live uniform palette at `uniform mat4 uBones[28]` (112 `vec4`s + 10 other `vec4`s = 122 < 128), safely within every OpenGL ES 2.0 device's limit.
- **MakeHuman Default 163-Bone Rig Support**:
  - Characters exported with MakeHuman/HumanGen Web's full 163-bone Default rig (`root`, `spine05..01`, `upperleg01.L/R`, `lowerleg01.L/R`, `foot.L/R`, `upperarm01.L/R`, `lowerarm01.L/R`, `wrist.L/R`, etc.) are automatically detected and collapsed onto the same 20 canonical humanoid bone names (`pelvis`, `thigh_l/r`, `calf_l/r`, `foot_l/r`, `spine_01..03`, `neck_01`, `head`, `clavicle_l/r`, `upperarm_l/r`, `lowerarm_l/r`, `hand_l/r`).
  - If HumanGen Web exports a Default-rig `.glb` while a preview pose is active (where `IBM * nodeWorld ≈ Identity` keeps the raw standing A-pose mesh while node rotations carry the preview pose), `LaboratoryCharacterModel` reconstructs translation-only rest worlds so every joint pivot stays aligned with the standing mesh.
- **Auto-Rig Fallback for Unskinned `.glb` Characters**:
  - If a `.glb` in `Characters/` has `skins: 0` (exported without a rig), `LaboratoryCharacterModel` generates an automatic 19-bone humanoid A-pose skeleton (`CreateAutoHumanoidSkeleton`) and smooth distance/capsule weights (`AssignAutoHumanoidWeights`) so the character can still walk.
  - **Best practice:** Always export new characters from HumanGen Web with the **`game_engine`** rig for the cleanest joint bending, seated poses, and exact `hand_r` weapon socket alignment (`hand_r`, `middle_01_r`, `thumb_01_r`).

### Row-Vector Rotation Conventions (`System.Numerics.Matrix4x4`)
All procedural rotations in `LaboratoryCharacterAnimator.cs` use `System.Numerics.Quaternion.CreateFromAxisAngle` multiplied as `local = CreateFromQuaternion(rot) * bone.RestLocal` (row-vector convention):
- **Pitch around `+X`** (`RotX`):
  - Negative angle (`-X`): swings hanging limbs (`-Y`) **forward** (`+Z`), e.g., `thigh` forward (`-26°`), seated `thigh` (`-76°`), elbow bend forward (`-24°` to `-46°`).
  - Positive angle (`+X`): swings hanging limbs (`-Y`) **backward** (`-Z`), e.g., `calf` knee bend (`+6°` to `+48°` walking, `+76°` seated), `thigh` back (`+26°`).
- **Roll around `+Z`** (`RotZ`):
  - Left side (`+X`): negative angle tucks left arm/leg inward toward `-Y` (e.g., `upperarm_l` `-34°`).
  - Right side (`-X`): positive angle tucks right arm/leg inward toward `-Y` (e.g., `upperarm_r` `+34°`).
- **Yaw around `+Y`** (`RotY`):
  - Positive angle rotates `-X` toward `+Z` (right side forward) and `+Z` toward `+X` (curling right-hand fingers inward toward the palm).
  - Negative angle rotates `+X` toward `+Z` (left side forward).

### Filename-Based Roles (`LaboratoryCharacterAnimator.GetRole`)
| Filename pattern in `Resources/Raw/Characters/` | Behavior |
|---|---|
| `soldier*.glb` | Equipped with a `.glb` weapon on `hand_r`, weapon-ready right arm sway, procedural walk & patrol loop |
| `office_female*.glb` | Seated on the nearest empty PC chair (`lab_chair.glb` / `lab_desk_pc.glb`) with lowered pelvis, bent legs, palms-down finger typing, and occasional head glances |
| `woman_boss*.glb` / `boss*.glb` | Seated reclined behind the executive PC desk in the Boss's Office (through the right-wall doorway), with crossed legs up on the table, arms on the chair armrests, watching the PC and occasionally glancing toward the door |
| `player.glb` | Controllable third-person player avatar (`W/S/A/D`, mouse/touch look, `PageUp`/`PageDown`) with camera positioned above and behind the player's head |
| Any other `*.glb` | Placed in open floor grid, stationary in rest pose, unarmed |

### Vertex Buffer Layout (GPU Skinning)
Skinned characters, `.glb` weapons, and `.glb` lab props share one indexed `ushort` vertex format (`16` floats / `64` bytes per vertex):
- `0..2`: `aPosition` (`vec3`)
- `3..5`: `aNormal` (`vec3`)
- `6..7`: `aTexCoord` (`vec2`)
- `8..11`: `aJoints` (`vec4` — compact bone indices `0..27`)
- `12..15`: `aWeights` (`vec4` — normalized blend weights)

For weapons attached to `hand_r`, `RightHandWeaponLocal = RestWeaponSocket * InverseBind[hand_r]` is precomputed at load time; each frame, the weapon's live world matrix is `RightHandWeaponLocal * AnimatedWorld[hand_r] * CharacterWorldTransform`.
