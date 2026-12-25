# Retained UI Showcase (`Examples/UiShowcase`)

RPG/Sci-Fi Command & Inventory Dashboard exercising SharpEngine's pure-C# Retained UI extensibility, expressiveness, layout, theming, drag-and-drop, virtualization, modal stack, and Cook contracts.

## Pillars Demonstrated

1. **Custom Self-Drawn `[UiWidget]` Extensions** (zero engine edits, using `UiCanvasDrawList`):
   - `RadialGaugeWidget` (`showcase.radial-gauge`) — segmented arc gauge with glow, tip dot, and numeric readout.
   - `SparklineChartWidget` (`showcase.sparkline`) — live telemetry waveform + translucent bar chart driven by runtime ticks.
2. **Custom Reusable `[UiBehavior]` Extensions**:
   - `InteractiveAccentBehavior` (`showcase.interactive-accent`) — smooth hover/press scale + pulsing border feedback.
   - `InventoryItemDragBehavior` (`showcase.inventory-drag`) & `EquipmentSlotDropBehavior` (`showcase.equipment-drop`) — real drag-and-drop from inventory/quick-deck to equipment slots.
3. **Component Reuse (`WidgetUse` + Parameter Overrides + `Slot`)**:
   - `Content/UI/StatCard.sui` + `StatCardController` instantiated 3 times with distinct parameter overrides and injected `Slot` badges/progress bar.
4. **Live Theme Switching, Controls, Animations, Context Menu & Modal Stack**:
   - `ShowcaseDark.suitheme` <-> `ShowcaseLight.suitheme` live swap + 5-state `ShowcaseStyles.suistyle`.
   - Virtualized `ListView` (500 items) + live `TextInput` search + `Select` category filter.
   - `Slider`, `ProgressBar`, `NumberInput`, `CheckBox`, `ColorPicker`, `TreeView`, `UiPopupMenu`, declarative `UiAnimations`, and `UiScreenStackPresenter` Modal (`ConfirmModal.sui`).
   - Source-generated `[UiViewModel]`, `[UiController]`, and `[UiBehavior]` zero-reflection contracts.

## Build & Run

```powershell
pwsh Tools/SharpEngineProject.ps1 -Command Build -Project Examples/UiShowcase/UiShowcase.sharpproject -Target Game
pwsh Tools/SharpEngineProject.ps1 -Command Build -Project Examples/UiShowcase/UiShowcase.sharpproject -Target Editor
dotnet run --project Tools/UiShowcaseValidation/SharpEngine.UiShowcaseValidation.csproj
```
