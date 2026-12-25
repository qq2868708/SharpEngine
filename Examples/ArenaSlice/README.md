# Arena Vertical Slice (`Examples/ArenaSlice`)

End-to-end SharpEngine schema 3 vertical slice demo exercising every major engine subsystem together:

- **PBR Rendering, Directional Shadows & Multi-Light**: Formal `.stexture` v1 assets (Albedo, Normal, MetallicRoughness PNGs) wired into `.smaterial` v2 PBR materials, lit by a shadow-casting `DirectionalLightComponent` v2, `SkyLightComponent`, warm `PointLightComponent`, and cool `SpotLightComponent`.
- **Deterministic Rigid Body Physics & Contact/Trigger Events**: A dynamic PBR crate drops onto a sloped ramp (`OnCollisionEnter`), slides into an emerald goal trigger zone (`OnTriggerEnter`), and increments the live score via `ArenaGameController`, accompanied by a bouncing dynamic physics orb.
- **Runtime Audio**: Procedural PCM16 WAV clips wrapped in canonical `.saudio` v1 descriptors (`project://audio/score-chime` and `project://audio/arena-ambience`), an `AudioListenerComponent` on the main camera, ambient startup playback, and spatial/SFX one-shot chimes on score.
- **AI Navigation**: A `NavSurfaceComponent` covering the arena floor with a patrolling `NavAgentComponent` navigating around a solid `BoxColliderComponent` obstacle wall.
- **Pure C# Retained UI HUD**: `.suitheme`, `.suistyle`, and `.sui` v2 overlay (`project://ui/arena-hud`) bound to `ArenaHudViewModel` (`[UiViewModel("arena.hud", 1)]`) showing live score, physics hits, AI navigation status, and audio voice counts.

## Build, Cook & Validate

```powershell
# Build Game & Server targets
& .\Tools\SharpEngineProject.ps1 -Command Build -ProjectFile .\Examples\ArenaSlice\ArenaSlice.sharpproject -Target Game -EngineRoot .
& .\Tools\SharpEngineProject.ps1 -Command Build -ProjectFile .\Examples\ArenaSlice\ArenaSlice.sharpproject -Target Server -EngineRoot .

# Run automated end-to-end vertical slice validation
dotnet run --project .\Tools\VerticalSliceValidation\SharpEngine.VerticalSliceValidation.csproj
```
