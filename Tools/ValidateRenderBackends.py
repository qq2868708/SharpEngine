"""Bounded Windows integration checks for both host/backend combinations."""

import argparse
import hashlib
import json
from pathlib import Path
import struct
import subprocess


def read_bmp_rgb(path: Path):
    data = path.read_bytes()
    assert data[:2] == b"BM", f"Invalid BMP signature: {path}"
    offset = struct.unpack_from("<I", data, 10)[0]
    width, raw_height, planes, bits = struct.unpack_from("<iiHH", data, 18)
    height = abs(raw_height)
    assert width > 0 and height > 0 and planes == 1 and bits == 32, (
        f"Unexpected BMP header in {path}: {width}x{height} planes={planes} bits={bits}"
    )
    pixel_bytes = data[offset:]
    expected_len = width * height * 4
    assert len(pixel_bytes) == expected_len, (
        f"Unexpected BMP payload length in {path}: {len(pixel_bytes)} != {expected_len}"
    )
    assert len(set(pixel_bytes)) > 32, f"BMP image appears uniform/blank: {path}"
    # Normalize to top-down RGB bytes so top-down and bottom-up BMPs compare identically.
    stride = width * 4
    rows = []
    row_indices = range(height) if raw_height < 0 else range(height - 1, -1, -1)
    for y in row_indices:
        row_start = y * stride
        rows.append(pixel_bytes[row_start:row_start + stride])
    normalized = b"".join(rows)
    return width, height, normalized


def compare_bgra_images(left_bytes: bytes, right_bytes: bytes, threshold: int = 24):
    assert len(left_bytes) == len(right_bytes), "Image byte lengths must match"
    pixel_count = len(left_bytes) // 4
    assert pixel_count > 0
    total_abs_diff = 0
    changed_pixels = 0
    for index in range(0, len(left_bytes), 4):
        db = abs(left_bytes[index] - right_bytes[index])
        dg = abs(left_bytes[index + 1] - right_bytes[index + 1])
        dr = abs(left_bytes[index + 2] - right_bytes[index + 2])
        total_abs_diff += db + dg + dr
        if db > threshold or dg > threshold or dr > threshold:
            changed_pixels += 1
    mad = total_abs_diff / (pixel_count * 3.0)
    changed_ratio = changed_pixels / float(pixel_count)
    return mad, changed_ratio


def create_skinned_parity_project(root: Path, reference_project: Path, configuration: str, fixture_dir: Path) -> Path:
    engine_manifest = json.loads((root / "engine.json").read_text(encoding="utf-8"))
    engine_id = engine_manifest["engineId"]
    engine_version = engine_manifest["version"]

    ref_runtime_manifest = reference_project.parent / f"Binaries/Win64/{configuration}/Game/modules.runtime.json"
    if ref_runtime_manifest.exists():
        engine_plugins_hash = json.loads(ref_runtime_manifest.read_text(encoding="utf-8"))["enginePluginsHash"]
    else:
        engine_plugins_hash = hashlib.sha256(b"[]").hexdigest().upper()

    (fixture_dir / "Content/Assets").mkdir(parents=True, exist_ok=True)
    (fixture_dir / "Content/Worlds").mkdir(parents=True, exist_ok=True)
    binaries_dir = fixture_dir / f"Binaries/Win64/{configuration}/Game"
    binaries_dir.mkdir(parents=True, exist_ok=True)

    world_doc = {
        "schemaVersion": 3,
        "kind": "world",
        "worldId": "skinned-parity-world",
        "name": "Skinned Parity Scene",
        "activeCameraId": "parityCamera",
        "entities": [
            {
                "entityId": "ground",
                "name": "Ground",
                "parentId": None,
                "activeSelf": True,
                "components": [
                    {
                        "componentId": "ground-transform",
                        "typeId": "engine.transform",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Position": [0, 0, 0],
                            "Rotation": [0, 0, 0],
                            "Scale": [12, 1, 12],
                        },
                    },
                    {
                        "componentId": "ground-mesh",
                        "typeId": "engine.mesh-renderer",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Mesh": "engine://meshes/plane",
                            "Material": None,
                            "Color": [0.78, 0.82, 0.88, 1.0],
                        },
                    },
                ],
            },
            {
                "entityId": "mannequin",
                "name": "Animated Mannequin",
                "parentId": None,
                "activeSelf": True,
                "components": [
                    {
                        "componentId": "mannequin-transform",
                        "typeId": "engine.transform",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Position": [0, 0, 0],
                            "Rotation": [0, 35, 0],
                            "Scale": [1, 1, 1],
                        },
                    },
                    {
                        "componentId": "mannequin-mesh",
                        "typeId": "engine.skeletal-mesh",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Mesh": "engine://meshes/uefn-mannequin",
                            "Material": None,
                            "Animation": None,
                            "AnimationTime": 0,
                            "LoopAnimation": True,
                            "Color": [0.86, 0.80, 0.72, 1.0],
                        },
                    },
                    {
                        "componentId": "mannequin-animator",
                        "typeId": "engine.animator",
                        "schemaVersion": 3,
                        "enabled": True,
                        "state": {
                            "Target": "mannequin-mesh",
                            "Clip": "engine://animations/uefn-mannequin-walk",
                            "Time": 0,
                            "Speed": 2.0,
                            "Playing": True,
                            "Loop": True,
                            "Controller": None,
                            "StateId": "",
                            "Parameters": [],
                            "MovementSource": None,
                            "MovementSpeedParameter": "",
                        },
                    },
                ],
            },
            {
                "entityId": "parityCamera",
                "name": "Parity Camera",
                "parentId": None,
                "activeSelf": True,
                "components": [
                    {
                        "componentId": "parityCamera-transform",
                        "typeId": "engine.transform",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Position": [0, 1.5, 3.6],
                            "Rotation": [-15, 0, 0],
                            "Scale": [1, 1, 1],
                        },
                    },
                    {
                        "componentId": "parityCamera-camera",
                        "typeId": "engine.camera",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "FieldOfView": 50,
                            "NearPlane": 0.1,
                            "FarPlane": 100,
                        },
                    },
                ],
            },
            {
                "entityId": "sun",
                "name": "Directional Light",
                "parentId": None,
                "activeSelf": True,
                "components": [
                    {
                        "componentId": "sun-transform",
                        "typeId": "engine.transform",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Position": [0, 0, 0],
                            "Rotation": [-45, -35, 0],
                            "Scale": [1, 1, 1],
                        },
                    },
                    {
                        "componentId": "sun-directional-light",
                        "typeId": "engine.directional-light",
                        "schemaVersion": 2,
                        "enabled": True,
                        "state": {
                            "Color": [1, 1, 1, 1],
                            "Intensity": 1.5,
                            "CastShadows": True,
                            "ShadowBias": 0.0015,
                            "ShadowNormalBias": 0.02,
                        },
                    },
                ],
            },
            {
                "entityId": "sky",
                "name": "Sky Light",
                "parentId": None,
                "activeSelf": True,
                "components": [
                    {
                        "componentId": "sky-transform",
                        "typeId": "engine.transform",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Position": [0, 0, 0],
                            "Rotation": [0, 0, 0],
                            "Scale": [1, 1, 1],
                        },
                    },
                    {
                        "componentId": "sky-light",
                        "typeId": "engine.sky-light",
                        "schemaVersion": 1,
                        "enabled": True,
                        "state": {
                            "Color": [0.85, 0.90, 1.0, 1.0],
                            "Intensity": 0.24,
                        },
                    },
                ],
            },
        ],
    }
    (fixture_dir / "Content/Worlds/SkinnedParity.sworld").write_text(
        json.dumps(world_doc, indent=2), encoding="utf-8"
    )
    (fixture_dir / "Content/Assets/assets.json").write_text(
        json.dumps(
            {
                "schemaVersion": 2,
                "assets": [
                    {
                        "id": "worlds/skinned-parity",
                        "type": "World",
                        "name": "Skinned Parity Scene",
                        "path": "Worlds/SkinnedParity.sworld",
                        "importer": "SharpEngine.WorldJson",
                    }
                ],
            },
            indent=2,
        ),
        encoding="utf-8",
    )

    project_manifest = fixture_dir / "SkinnedParity.sharpproject"
    project_doc = {
        "schemaVersion": 3,
        "projectId": "skinned-parity-validation",
        "displayName": "Skinned Parity Validation",
        "renderBackends": "Both",
        "targets": ["Game"],
        "engine": {
            "id": engine_id,
            "version": engine_version,
            "association": "validation",
            "manifest": "engine.json",
        },
        "modules": [],
        "plugins": [],
        "disabledPlugins": [],
        "assets": {
            "manifest": "Content/Assets/assets.json",
            "root": "Content/Assets",
        },
        "world": {
            "startup": "Content/Worlds/SkinnedParity.sworld",
        },
    }
    project_text = json.dumps(project_doc, indent=2)
    project_manifest.write_text(project_text, encoding="utf-8")
    manifest_hash = hashlib.sha256(project_manifest.read_bytes()).hexdigest()

    runtime_manifest = {
        "schemaVersion": 2,
        "projectId": "skinned-parity-validation",
        "projectManifestHash": manifest_hash,
        "engineId": engine_id,
        "engineVersion": engine_version,
        "enginePluginsHash": engine_plugins_hash,
        "target": "Game",
        "configuration": configuration,
        "platform": "Win64",
        "files": [],
        "plugins": [],
        "modules": [],
    }
    (binaries_dir / "modules.runtime.json").write_text(
        json.dumps(runtime_manifest, indent=2), encoding="utf-8"
    )
    return project_manifest


def assert_zero_vulkan_validation_errors(output: str, case_name: str, expect_validation_on: bool):
    if expect_validation_on:
        assert "validation=on" in output, f"{case_name}: Vulkan validation was not enabled\n{output}"
    forbidden_markers = (
        "[Vulkan][VALIDATION]",
        "VUID-",
        "Validation Error:",
        "UNASSIGNED-CoreValidation",
    )
    for marker in forbidden_markers:
        assert marker not in output, f"{case_name}: Vulkan validation error detected ({marker})\n{output}"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, required=True)
    parser.add_argument("--editor-executable", type=Path)
    parser.add_argument("--configuration", default="Debug", choices=["Debug", "Development", "Shipping"])
    parser.add_argument("--render-backends", default="Both", choices=["OpenGL", "Both"])
    parser.add_argument("--target", default="Both", choices=["Editor", "Game", "Both"])
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    project = args.project.resolve(strict=True)
    evidence = root / "Saved/Validation/RenderBackends" / args.configuration / args.render_backends
    evidence.mkdir(parents=True, exist_ok=True)
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = 0
    results = []

    def run(target, name, arguments, code=0, contains=None, timeout=30):
        executable = (args.editor_executable.resolve(strict=True) if target == "Editor" and args.editor_executable else
                      root / f"Binaries/Win64/{args.configuration}/{target}/Engine.exe")
        completed = subprocess.run([str(executable), *arguments], cwd=root, startupinfo=startup,
                                   capture_output=True, timeout=timeout)
        output = (completed.stdout + completed.stderr).decode("utf-8", errors="replace")
        (evidence / f"{target}-{name}.log").write_text(output, encoding="utf-8")
        assert completed.returncode == code, f"{target}/{name}: exit {completed.returncode}\n{output}"
        if contains:
            assert contains in output, f"{target}/{name}: missing {contains}\n{output}"
        result = {"target": target, "case": name, "exitCode": completed.returncode}
        results.append(result)
        print(f"PASS {target}/{name}", flush=True)
        return result, output

    targets = ("Editor", "Game") if args.target == "Both" else (args.target,)
    for target in targets:
        run(target, "invalid", ["--render-backend=invalid"], 2, "RENDER_BACKEND_INVALID")
        run(target, "missing", ["--render-backend"], 2, "RENDER_BACKEND_REQUIRED")
        run(target, "conflict", ["--render-backend=opengl", "--render-backend=vulkan"], 2,
            "RENDER_BACKEND_CONFLICT" if args.render_backends == "Both" else "RENDER_BACKEND_UNAVAILABLE")
        if args.render_backends == "OpenGL":
            run(target, "unavailable", ["--render-backend=vulkan"], 2, "RENDER_BACKEND_UNAVAILABLE")
        base = ["--project", str(project), "--hidden" if target == "Game" else "--mcp-isolated"]
        for name, selection, expected in (("opengl", ["--render-backend=opengl"], "opengl"),
                                          ("vulkan", ["--render-backend", "vulkan"], "vulkan"),
                                          ("default", [], "opengl")):
            if name == "vulkan" and args.render_backends == "OpenGL":
                continue
            screenshot = evidence / f"{target}-{name}.bmp"
            screenshot.unlink(missing_ok=True)
            result, output = run(target, name, base + selection + ["--frames", "12", "--screenshot", str(screenshot)],
                                 contains=f"Graphics backend initialized: {expected}")
            assert "Game UI initialized" in output if target == "Game" else "First frame presented" in output
            assert "screenshot failed" not in output.lower()
            width, height, _ = read_bmp_rgb(screenshot)
            result.update(backend=expected, width=width, height=height, screenshot=str(screenshot))

    for mode in (("--render-offscreen", "--null-rhi") if "Game" in targets else ()):
        run("Game", mode[2:] + "-conflict", ["--render-backend=opengl", mode], 2, "RENDER_BACKEND_CONFLICT")
        run("Game", mode[2:], ["--project", str(project), mode, "--frames", "1"], contains="completed frames=1 submitted=1")

    if "Game" in targets:
        parity_project = create_skinned_parity_project(
            root, project, args.configuration, evidence / "SkinnedParityProject"
        )
        parity_base = ["--project", str(parity_project), "--hidden", "--no-audio"]
        frame_early = 2
        frame_late = 18

        gl_frames = {}
        for frame_count in (frame_early, frame_late):
            shot = evidence / f"Game-skinned-opengl-f{frame_count}.bmp"
            shot.unlink(missing_ok=True)
            res, out = run(
                "Game",
                f"skinned-opengl-f{frame_count}",
                parity_base + ["--render-backend=opengl", "--frames", str(frame_count), "--screenshot", str(shot)],
                contains="Graphics backend initialized: opengl",
                timeout=45,
            )
            assert "screenshot failed" not in out.lower()
            w, h, pixels = read_bmp_rgb(shot)
            gl_frames[frame_count] = (w, h, pixels)
            res.update(backend="opengl", frames=frame_count, width=w, height=h, screenshot=str(shot))

        gl_anim_mad, gl_anim_changed = compare_bgra_images(
            gl_frames[frame_early][2], gl_frames[frame_late][2], threshold=16
        )
        assert gl_anim_changed > 0.002 and gl_anim_mad > 0.25, (
            f"OpenGL skinned animation silhouette did not move between frames {frame_early} and {frame_late}: "
            f"mad={gl_anim_mad:.3f}, changed={gl_anim_changed:.5f}"
        )

        if args.render_backends == "Both":
            vk_validation_args = ["--render-validation=on"] if args.configuration == "Debug" else []
            vk_frames = {}
            for frame_count in (frame_early, frame_late):
                shot = evidence / f"Game-skinned-vulkan-f{frame_count}.bmp"
                shot.unlink(missing_ok=True)
                res, out = run(
                    "Game",
                    f"skinned-vulkan-f{frame_count}",
                    parity_base + ["--render-backend=vulkan"] + vk_validation_args +
                    ["--frames", str(frame_count), "--screenshot", str(shot)],
                    contains="Graphics backend initialized: vulkan",
                    timeout=45,
                )
                assert "screenshot failed" not in out.lower()
                assert_zero_vulkan_validation_errors(
                    out, f"Game/skinned-vulkan-f{frame_count}", args.configuration == "Debug"
                )
                w, h, pixels = read_bmp_rgb(shot)
                vk_frames[frame_count] = (w, h, pixels)
                res.update(
                    backend="vulkan",
                    frames=frame_count,
                    validationErrors=0,
                    width=w,
                    height=h,
                    screenshot=str(shot),
                )

            vk_anim_mad, vk_anim_changed = compare_bgra_images(
                vk_frames[frame_early][2], vk_frames[frame_late][2], threshold=16
            )
            assert vk_anim_changed > 0.002 and vk_anim_mad > 0.25, (
                f"Vulkan skinned animation silhouette did not move between frames {frame_early} and {frame_late}: "
                f"mad={vk_anim_mad:.3f}, changed={vk_anim_changed:.5f}"
            )

            assert gl_frames[frame_late][:2] == vk_frames[frame_late][:2], (
                f"OpenGL and Vulkan screenshot dimensions differ: "
                f"{gl_frames[frame_late][:2]} vs {vk_frames[frame_late][:2]}"
            )
            gl_vk_mad, gl_vk_diff_ratio = compare_bgra_images(
                gl_frames[frame_late][2], vk_frames[frame_late][2], threshold=24
            )
            assert gl_vk_mad < 12.0 and gl_vk_diff_ratio < 0.08, (
                f"OpenGL vs Vulkan skinned+shadow visual parity mismatch on frame {frame_late}: "
                f"mad={gl_vk_mad:.3f}, diff_ratio={gl_vk_diff_ratio:.5f}"
            )
            results.append(
                {
                    "target": "Game",
                    "case": "skinned-gl-vk-parity",
                    "exitCode": 0,
                    "openglAnimChangedRatio": round(gl_anim_changed, 6),
                    "vulkanAnimChangedRatio": round(vk_anim_changed, 6),
                    "glVkMad": round(gl_vk_mad, 4),
                    "glVkDiffRatio": round(gl_vk_diff_ratio, 6),
                    "vulkanValidationErrors": 0,
                }
            )
            print(
                f"PASS Game/skinned-gl-vk-parity (mad={gl_vk_mad:.3f}, diff={gl_vk_diff_ratio:.5f})",
                flush=True,
            )

        offscreen_frames = {}
        for frame_count in (frame_early, frame_late):
            shot = evidence / f"Game-skinned-offscreen-f{frame_count}.bmp"
            shot.unlink(missing_ok=True)
            res, out = run(
                "Game",
                f"skinned-offscreen-f{frame_count}",
                ["--project", str(parity_project), "--render-offscreen", "--no-audio",
                 "--frames", str(frame_count), "--screenshot", str(shot)],
                contains=f"completed frames={frame_count} submitted={frame_count}",
                timeout=60,
            )
            assert "failed to write" not in out.lower()
            w, h, pixels = read_bmp_rgb(shot)
            offscreen_frames[frame_count] = (w, h, pixels)
            res.update(backend="offscreen", frames=frame_count, width=w, height=h, screenshot=str(shot))

        off_anim_mad, off_anim_changed = compare_bgra_images(
            offscreen_frames[frame_early][2], offscreen_frames[frame_late][2], threshold=16
        )
        assert off_anim_changed > 0.002 and off_anim_mad > 0.25, (
            f"Offscreen CPU-skinned animation silhouette did not move between frames {frame_early} and {frame_late}: "
            f"mad={off_anim_mad:.3f}, changed={off_anim_changed:.5f}"
        )
        results.append(
            {
                "target": "Game",
                "case": "skinned-offscreen-animation",
                "exitCode": 0,
                "offscreenAnimChangedRatio": round(off_anim_changed, 6),
                "offscreenAnimMad": round(off_anim_mad, 4),
            }
        )
        print(
            f"PASS Game/skinned-offscreen-animation (changed={off_anim_changed:.5f}, mad={off_anim_mad:.3f})",
            flush=True,
        )

    (evidence / "results.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    print(f"PASS {len(results)} host/backend integration cases; evidence: {evidence}")


if __name__ == "__main__":
    main()
