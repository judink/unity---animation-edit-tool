# Humanoid Animation Edit Tool

A lightweight Unity Editor window for visually previewing and editing Humanoid
`AnimationClip` poses and keyframes.

## Features

- Select Humanoid bones directly from the tool or Scene view
- Preview clips frame by frame on a Humanoid `Animator`
- Edit the selected bone's local rotation
- Insert or remove keys for one bone or the full Humanoid pose
- Edit Humanoid muscle and root curves
- Play, pause, loop, scrub, and jump between keys
- Inspect keyed bones in a compact dope sheet
- Create an editable `.anim` copy of an imported or read-only clip

## Requirements

- Unity 2022.3 or newer
- A GameObject with an `Animator` and a valid Humanoid Avatar

## Install

In Unity, open **Window > Package Manager**, click **+**, choose
**Add package from git URL**, and enter:

```text
https://github.com/judink/unity---animation-edit-tool.git
```

You can also add this entry to `Packages/manifest.json`:

```json
"com.judink.animation-edit-tool": "https://github.com/judink/unity---animation-edit-tool.git"
```

## Usage

1. Select a character with a valid Humanoid `Animator` in the Hierarchy.
2. Open **Window > Animation > Humanoid Pose Editor**.
3. Assign an `AnimationClip` to **Editable Clip**.
4. Scrub the timeline, select a bone, adjust its local rotation, and insert a key.

FBX-embedded clips are normally read-only. Use **Create Editable Copy** before
editing them. Work on a duplicate of important animation assets until the result
has been verified.

## Scope

The package edits Unity Humanoid muscle/root curves. It does not modify source
FBX files, retarget avatars, or provide IK rig generation.

## License

[MIT](LICENSE)
