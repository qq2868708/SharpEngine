using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Editor;
using SharpEngine.SaveGame;
using SharpEngine.Subsystems;
using SharpEngine.World;
using SharpEngine.Worlds;

internal static class WorldTransitionSaveGameValidation
{
    private sealed class DeferredWorldSwitcherComponent : SharpComponent
    {
        public string? TargetPath;
        public bool SwitchTriggered;
        public bool ClearRuntimeUi = true;
        public bool StopAllAudio;
        public bool SawSelfAliveAfterRequest;
        public bool SawPendingAfterRequest;
        public bool LateUpdateCompleted;
        public bool DisabledCalled;
        public bool UninitializedCalled;

        protected override void OnUpdate(float DeltaSeconds)
        {
            if (SwitchTriggered || string.IsNullOrWhiteSpace(TargetPath))
            {
                return;
            }
            SwitchTriggered = true;
            _ = World.RequestLoadWorld(TargetPath, ClearRuntimeUi, StopAllAudio);
            SawSelfAliveAfterRequest = IsAlive && World.WorldId == "world-a";
            SawPendingAfterRequest = World.HasPendingWorldTransition;
        }

        protected override void OnLateUpdate(float DeltaSeconds)
        {
            if (SwitchTriggered)
            {
                LateUpdateCompleted = true;
            }
        }

        protected override void OnDisable()
        {
            DisabledCalled = true;
        }

        protected override void OnUninitialize()
        {
            UninitializedCalled = true;
        }
    }

    internal static void Run(string SourceRoot, AssetRegistry Assets, Action<bool, string> Check)
    {
        RunWorldTransitionTests(SourceRoot, Assets, Check);
        RunSaveGameTests(Check);
        RunPieWorldTransitionAndSaveIsolationTests(SourceRoot, Check);
    }

    private static void RunWorldTransitionTests(
        string SourceRoot,
        AssetRegistry Assets,
        Action<bool, string> Check)
    {
        var TempRoot = Directory.CreateTempSubdirectory("SharpEngine-WorldTransition-");
        try
        {
            var Registry = ComponentRegistry.CreateBuiltin();
            Registry.Register(
                new ComponentDescriptor(
                    "validation.world-switcher",
                    1,
                    typeof(DeferredWorldSwitcherComponent),
                    "Validation/World Switcher",
                    false,
                    Array.Empty<Type>(),
                    Array.Empty<ComponentField>(),
                    () => new DeferredWorldSwitcherComponent(),
                    _ => new JsonObject()),
                "validation",
                "gen-1");
            Registry.ValidateRegistrations();

            var WorldAPath = Path.Combine(TempRoot.FullName, "WorldA.sworld");
            var WorldBPath = Path.Combine(TempRoot.FullName, "WorldB.sworld");
            var CorruptPath = Path.Combine(TempRoot.FullName, "Corrupt.sworld");
            var NotAWorldPath = Path.Combine(TempRoot.FullName, "Notes.txt");

            var SceneA = CreateBasicWorldScene("world-a", "World A", WithCamera: true, Registry: Registry);
            var SwitcherEntity = SceneA.CreateEntity(Registry, "Switcher");
            var SwitcherRecord = SceneA.AddComponent(Registry, SwitcherEntity.EntityId, "validation.world-switcher").Single();
            File.WriteAllText(WorldAPath, SceneA.Serialize());

            var SceneB = CreateBasicWorldScene("world-b", "World B", WithCamera: true, Registry: Registry);
            File.WriteAllText(WorldBPath, SceneB.Serialize());

            File.WriteAllText(CorruptPath, "{ not valid json");
            File.WriteAllText(NotAWorldPath, "hello");

            using var AudioService = new AudioRuntimeService(Assets);
            AudioService.RegisterClip("validation://audio/bgm", new DecodedAudioData(48000, 1, 16, new float[48000]));
            AudioService.RegisterClip("validation://audio/world-sfx", new DecodedAudioData(48000, 1, 16, new float[48000]));

            var UiClearCount = 0;
            var EventOrder = new List<string>();
            WorldTransitionEvent? LastUnloading = null;
            WorldTransitionEvent? LastLoaded = null;

            using var Instance = new RuntimeInstance(Assets, null, null, null, AudioService);
            Instance.OnClearRuntimeUi = () =>
            {
                UiClearCount++;
            };
            Instance.WorldUnloading += Event =>
            {
                LastUnloading = Event;
                EventOrder.Add("unloading:" + Event.PreviousWorldId + "->" + Event.NextWorldId);
            };
            Instance.WorldLoaded += Event =>
            {
                LastLoaded = Event;
                EventOrder.Add("loaded:" + Event.PreviousWorldId + "->" + Event.NextWorldId);
            };

            var WorldA = Instance.CreateWorld(SceneA, Registry);
            var Switcher = (DeferredWorldSwitcherComponent)WorldA.FindComponent(SwitcherRecord.ComponentId)!;
            var BgmVoice = Instance.Audio.PlayClip("validation://audio/bgm", AudioBus.Music, Loop: true);
            var WorldOwnedVoice = Instance.Audio.PlayClip("validation://audio/world-sfx", AudioBus.Sfx, Loop: true);
            WorldA.TrackAudioVoice(WorldOwnedVoice);

            Check(Instance.Audio.IsVoicePlaying(BgmVoice) && Instance.Audio.IsVoicePlaying(WorldOwnedVoice),
                "Persistent BGM and world-owned audio voices start playing before world switch");

            // 1. Deferred world switch triggered inside OnUpdate with ClearRuntimeUi=false, StopAllAudio=false.
            Switcher.TargetPath = WorldBPath;
            Switcher.ClearRuntimeUi = false;
            Switcher.StopAllAudio = false;

            Instance.Tick(RuntimeWorld.FixedDeltaSeconds);

            Check(Switcher.SawSelfAliveAfterRequest && Switcher.SawPendingAfterRequest,
                "RequestLoadWorld inside OnUpdate defers switch until frame boundary while current world stays alive");
            Check(Switcher.LateUpdateCompleted,
                "Current frame LateUpdate completes before deferred world transition executes");
            Check(Switcher.DisabledCalled && Switcher.UninitializedCalled,
                "Previous world components receive OnDisable and OnUninitialize during world teardown");
            Check(EventOrder.Count == 2 &&
                EventOrder[0] == "unloading:world-a->world-b" &&
                EventOrder[1] == "loaded:world-a->world-b",
                "WorldUnloading fires before WorldLoaded with accurate world IDs");
            Check(LastUnloading is not null && LastLoaded is not null &&
                LastUnloading.TransitionId == LastLoaded.TransitionId &&
                string.Equals(LastLoaded.SourcePath, Path.GetFullPath(WorldBPath), StringComparison.OrdinalIgnoreCase),
                "World transition events carry matching TransitionId and canonical SourcePath");
            Check(Instance.ActiveWorld is not null &&
                Instance.ActiveWorld.WorldId == "world-b" &&
                Instance.Worlds.Count == 1 &&
                !Instance.HasPendingWorldTransition &&
                Instance.LastTransitionStatus == WorldTransitionStatus.Succeeded,
                "ActiveWorld switches cleanly to target world after Tick");
            Check(!Instance.Audio.IsVoicePlaying(WorldOwnedVoice),
                "World-owned audio voices are stopped when previous world disposes");
            Check(Instance.Audio.IsVoicePlaying(BgmVoice),
                "Instance-level persistent BGM survives world switch when StopAllAudio is false");
            Check(UiClearCount == 0,
                "Runtime UI is preserved when ClearRuntimeUi is false");

            var OldWorldDisposed = false;
            try
            {
                _ = WorldA.Snapshot();
            }
            catch (ObjectDisposedException)
            {
                OldWorldDisposed = true;
            }
            Check(OldWorldDisposed, "Disposed previous RuntimeWorld rejects post-switch access");

            // 2. Fail-fast validation before teardown keeps current world alive.
            var ActiveBeforeFailures = Instance.ActiveWorld!;
            var EventsBeforeFailures = EventOrder.Count;

            void AssertTransitionRejected(Action QueueAction, string Label)
            {
                QueueAction();
                var Rejected = false;
                try
                {
                    Instance.Tick(RuntimeWorld.FixedDeltaSeconds);
                }
                catch (InvalidDataException)
                {
                    Rejected = true;
                }
                Check(Rejected, "Invalid world transition rejected: " + Label);
                Check(Instance.LastTransitionStatus == WorldTransitionStatus.Rejected &&
                    !string.IsNullOrWhiteSpace(Instance.LastTransitionError) &&
                    !Instance.HasPendingWorldTransition,
                    "Rejected transition records diagnostic status and clears pending slot: " + Label);
                Check(ReferenceEquals(Instance.ActiveWorld, ActiveBeforeFailures) &&
                    Instance.ActiveWorld!.WorldId == "world-b" &&
                    EventOrder.Count == EventsBeforeFailures,
                    "Fail-fast rejection keeps current world intact without firing unload/load: " + Label);
            }

            AssertTransitionRejected(
                () => Instance.RequestLoadWorld("project://worlds/does-not-exist"),
                "missing asset URI");
            AssertTransitionRejected(
                () => Instance.RequestLoadWorld("engine://meshes/cube"),
                "non-World asset type");
            AssertTransitionRejected(
                () => Instance.RequestLoadWorld("../escape.sworld"),
                "path traversal");
            AssertTransitionRejected(
                () => Instance.RequestLoadWorld(NotAWorldPath),
                "non-.sworld extension");
            AssertTransitionRejected(
                () => Instance.RequestLoadWorld(CorruptPath),
                "corrupt JSON world");

            var PrefabScene = CreateBasicWorldScene("prefab-target", "Prefab", WithCamera: false, Registry: Registry);
            PrefabScene.IsPrefab = true;
            AssertTransitionRejected(
                () => Instance.RequestLoadWorld(PrefabScene, Registry),
                "prefab scene rejected as world target");

            // Host validation hook (e.g. GameSession active camera requirement) fails fast before teardown.
            Instance.ValidateTransitionScene = Candidate =>
            {
                var Doc = new WorldDocument(Candidate.Clone(), Registry);
                if (Doc.ActiveCamera is null)
                {
                    throw new InvalidDataException("GAME_CAMERA_REQUIRED: Target World must contain an active camera");
                }
            };
            var NoCameraScene = CreateBasicWorldScene("no-cam", "No Camera", WithCamera: false, Registry: Registry);
            AssertTransitionRejected(
                () => Instance.RequestLoadWorld(NoCameraScene, Registry),
                "host camera requirement");
            Instance.ValidateTransitionScene = null;

            // Current world continues ticking cleanly after rejected transitions.
            var RevisionBeforeTick = ActiveBeforeFailures.Revision;
            Instance.Tick(RuntimeWorld.FixedDeltaSeconds);
            Check(ActiveBeforeFailures.Revision > RevisionBeforeTick,
                "Current world continues ticking normally after failed transitions");

            // 3. CancelPendingWorldTransition prevents queued transition.
            _ = Instance.RequestLoadWorld("engine://worlds/main");
            Check(Instance.HasPendingWorldTransition && Instance.CancelPendingWorldTransition() &&
                !Instance.HasPendingWorldTransition &&
                Instance.LastTransitionStatus == WorldTransitionStatus.Cancelled,
                "Pending world transition can be cancelled before frame boundary");

            // 4. Switch by stable asset ID with ClearRuntimeUi=true and StopAllAudio=true.
            _ = Instance.ActiveWorld!.RequestLoadWorld("engine://worlds/main", ClearRuntimeUi: true, StopAllAudio: true);
            Instance.Tick(RuntimeWorld.FixedDeltaSeconds);
            Check(Instance.ActiveWorld is not null &&
                Instance.LastTransitionStatus == WorldTransitionStatus.Succeeded &&
                Instance.ActiveWorld.WorldId != "world-b",
                "World switches by stable engine:// asset ID");
            Check(!Instance.Audio.IsVoicePlaying(BgmVoice),
                "StopAllAudio=true stops instance-level persistent audio voices");
            Check(UiClearCount == 1,
                "ClearRuntimeUi=true invokes runtime UI clear hook");

            // 5. SaveWorldState on RuntimeWorld captures WorldId and optional SceneSnapshot.
            var SavedDoc = Instance.ActiveWorld!.SaveWorldState(
                "checkpoint_1",
                new JsonObject
                {
                    ["score"] = 420,
                    ["checkpoint"] = "bridge",
                },
                new JsonObject
                {
                    ["displayName"] = "Bridge Checkpoint",
                },
                IncludeSceneSnapshot: true);
            Check(SavedDoc.SlotId == "checkpoint_1" &&
                SavedDoc.WorldId == Instance.ActiveWorld.WorldId &&
                SavedDoc.SceneSnapshot is not null &&
                SavedDoc.ReadSceneSnapshot(Registry) is not null,
                "RuntimeWorld.SaveWorldState captures authoritative worldId and parseable SceneSnapshot");
        }
        finally
        {
            if (TempRoot.Exists)
            {
                TempRoot.Delete(true);
            }
        }
    }

    private static void RunSaveGameTests(Action<bool, string> Check)
    {
        var TempRoot = Directory.CreateTempSubdirectory("SharpEngine-SaveGame-");
        try
        {
            var SaveDir = Path.Combine(TempRoot.FullName, "Saved", "SaveGames");
            var FileStorage = new FileSaveGameStorage(SaveDir);
            var Service = new SaveGameService(FileStorage);

            // 1. Atomic write, load, tryLoad, exists, listSlots, delete.
            Check(!Service.Exists("slot_01"), "Non-existent slot reports Exists=false");
            var FoundMissing = Service.TryLoad("slot_01", out var MissingDoc);
            Check(!FoundMissing && MissingDoc is null, "TryLoad on missing valid slot returns false");

            var SavedFirst = Service.Save(
                "slot_01",
                "world-alpha",
                new JsonObject
                {
                    ["zeta"] = 2,
                    ["alpha"] = 1,
                    ["nested"] = new JsonObject
                    {
                        ["b"] = true,
                        ["a"] = "ok",
                    },
                },
                new JsonObject
                {
                    ["chapter"] = "Prologue",
                });
            Check(Service.Exists("slot_01") && SavedFirst.SchemaVersion == 1 && SavedFirst.WorldId == "world-alpha",
                "FileSaveGameStorage saves and reports Exists=true");

            var SavedPath = FileStorage.ResolveSlotPath("slot_01");
            var RawBytes = File.ReadAllBytes(SavedPath);
            var HasUtf8Bom = RawBytes.Length >= 3 && RawBytes[0] == 0xEF && RawBytes[1] == 0xBB && RawBytes[2] == 0xBF;
            var RawText = Encoding.UTF8.GetString(RawBytes);
            Check(!HasUtf8Bom && !RawText.Contains('\r'),
                "FileSaveGameStorage writes UTF-8 without BOM and LF line endings");
            Check(Directory.GetFiles(SaveDir, "*.tmp").Length == 0,
                "Atomic save leaves zero temporary files behind");

            // Deterministic serialization regardless of JsonObject key insertion order.
            var DeterministicDocA = new SaveGameDocument
            {
                SchemaVersion = 1,
                SlotId = "det_slot",
                WorldId = "world-det",
                SavedUtc = "2026-01-01T00:00:00.0000000Z",
                Metadata = new JsonObject
                {
                    ["z"] = "last",
                    ["a"] = "first",
                },
                Payload = new JsonObject
                {
                    ["second"] = 2,
                    ["first"] = 1,
                },
            };
            var DeterministicDocB = new SaveGameDocument
            {
                SchemaVersion = 1,
                SlotId = "det_slot",
                WorldId = "world-det",
                SavedUtc = "2026-01-01T00:00:00.0000000Z",
                Metadata = new JsonObject
                {
                    ["a"] = "first",
                    ["z"] = "last",
                },
                Payload = new JsonObject
                {
                    ["first"] = 1,
                    ["second"] = 2,
                },
            };
            Check(DeterministicDocA.Serialize() == DeterministicDocB.Serialize(),
                "SaveGameDocument serializes deterministically regardless of property insertion order");

            // Stray .tmp file is ignored by ListSlots().
            File.WriteAllText(Path.Combine(SaveDir, "orphan.sav.json.deadbeef.tmp"), "{corrupt");
            var SecondPayload = new JsonObject
            {
                ["hp"] = 99,
            };
            _ = Service.Save("slot_02-Main", "world-beta", SecondPayload);
            var Slots = Service.ListSlots();
            Check(Slots.Count == 2 &&
                Slots[0].SlotId == "slot_01" &&
                Slots[1].SlotId == "slot_02-Main" &&
                Slots[0].SizeBytes > 0 &&
                Slots[0].Metadata["chapter"]?.GetValue<string>() == "Prologue",
                "ListSlots returns sorted canonical slot metadata and ignores stray .tmp files");

            var Loaded = Service.Load("slot_01");
            Check(Loaded.Payload["alpha"]!.GetValue<int>() == 1 &&
                Loaded.Payload["nested"]!["a"]!.GetValue<string>() == "ok",
                "Load round-trips nested payload accurately");

            // Overwrite atomically.
            var OverwritePayload = new JsonObject
            {
                ["alpha"] = 99,
            };
            _ = Service.Save("slot_01", "world-alpha", OverwritePayload);
            Check(Service.Load("slot_01").Payload["alpha"]!.GetValue<int>() == 99 &&
                Directory.GetFiles(SaveDir, "slot_01*.tmp").Length == 0,
                "Atomic overwrite updates slot cleanly with no leftover temp file");

            Check(Service.Delete("slot_01") && !Service.Delete("slot_01") && !Service.Exists("slot_01"),
                "Delete removes existing slot once and updates Exists");

            // 2. Invalid slotId rejection (regex ^[A-Za-z0-9_-]{1,64}$).
            var InvalidSlotIds = new[]
            {
                "",
                "   ",
                ".",
                "..",
                "../escape",
                "..\\escape",
                "nested/slot",
                "nested\\slot",
                "slot.sav",
                "slot with space",
                "slot:colon",
                new string('a', 65),
            };
            foreach (var BadSlotId in InvalidSlotIds)
            {
                var Rejected = false;
                try
                {
                    _ = Service.Save(BadSlotId, "world-a", new JsonObject());
                }
                catch (InvalidDataException)
                {
                    Rejected = true;
                }
                Check(Rejected, $"SaveGame rejects invalid slotId '{BadSlotId}'");
            }
            var MaxLengthSlotId = new string('A', 64);
            var MaxLengthPayload = new JsonObject
            {
                ["ok"] = true,
            };
            _ = Service.Save(MaxLengthSlotId, "world-a", MaxLengthPayload);
            Check(Service.Exists(MaxLengthSlotId), "SaveGame accepts 64-character canonical slotId");

            // 3. Duplicate key and non-finite validation.
            var DuplicateKeyRejected = false;
            try
            {
                _ = SaveGameDocument.Parse(
                    "{\"schemaVersion\":1,\"slotId\":\"dup\",\"worldId\":\"w\",\"savedUtc\":\"2026-01-01T00:00:00Z\",\"metadata\":{},\"payload\":{\"x\":1,\"x\":2}}");
            }
            catch (InvalidDataException)
            {
                DuplicateKeyRejected = true;
            }
            Check(DuplicateKeyRejected, "SaveGameDocument.Parse rejects duplicate JSON keys");

            var NonFiniteRejected = false;
            try
            {
                var NonFinitePayload = new JsonObject
                {
                    ["bad"] = float.NaN,
                };
                _ = Service.Save("nan_slot", "world-a", NonFinitePayload);
            }
            catch (InvalidDataException)
            {
                NonFiniteRejected = true;
            }
            Check(NonFiniteRejected, "SaveGame rejects non-finite float values");

            // 4. MemorySaveGameStorage + sequential schema migration chain (v1 -> v2 -> v3).
            var MemoryStorage = new MemorySaveGameStorage();
            var V1Service = new SaveGameService(MemoryStorage, CurrentSchemaVersion: 1);
            _ = V1Service.Save(
                "hero_save",
                "world-v1",
                new JsonObject
                {
                    ["gold"] = 100,
                },
                new JsonObject
                {
                    ["label"] = "Old Save",
                });

            var V3Service = new SaveGameService(MemoryStorage, CurrentSchemaVersion: 3);
            var MissingMigrationRejected = false;
            try
            {
                _ = V3Service.Load("hero_save");
            }
            catch (InvalidDataException Error)
            {
                MissingMigrationRejected = Error.Message.Contains("SAVEGAME_MIGRATION_MISSING", StringComparison.Ordinal);
            }
            Check(MissingMigrationRejected, "Loading older schema without registered migration fails fast");

            var MigrationSteps = new List<int>();
            V3Service.RegisterMigration(1, Doc =>
            {
                MigrationSteps.Add(1);
                Doc.Payload["currency"] = Doc.Payload["gold"]!.GetValue<int>() * 10;
                Doc.Payload.Remove("gold");
                return Doc;
            });
            V3Service.RegisterMigration(2, Doc =>
            {
                MigrationSteps.Add(2);
                Doc.Payload["migratedToV3"] = true;
                return Doc;
            });

            var ExpectedMigrationOrder = new[]
            {
                1,
                2,
            };
            var Migrated = V3Service.Load("hero_save");
            Check(Migrated.SchemaVersion == 3 &&
                MigrationSteps.SequenceEqual(ExpectedMigrationOrder) &&
                Migrated.Payload["currency"]!.GetValue<int>() == 1000 &&
                Migrated.Payload["migratedToV3"]!.GetValue<bool>() &&
                !Migrated.Payload.ContainsKey("gold"),
                "SaveGameService runs sequential schema migrations from v1 -> v2 -> v3");

            // Reject future schema version (v4 loaded by v3 service).
            var V4Service = new SaveGameService(MemoryStorage, CurrentSchemaVersion: 4);
            var FuturePayload = new JsonObject
            {
                ["future"] = true,
            };
            _ = V4Service.Save("future_save", "world-v4", FuturePayload);
            var FutureRejected = false;
            try
            {
                _ = V3Service.Load("future_save");
            }
            catch (InvalidDataException Error)
            {
                FutureRejected = Error.Message.Contains("SAVEGAME_UNSUPPORTED_SCHEMA", StringComparison.Ordinal);
            }
            Check(FutureRejected, "SaveGameService rejects future schema versions without silent downgrade");
        }
        finally
        {
            if (TempRoot.Exists)
            {
                TempRoot.Delete(true);
            }
        }
    }

    private static void RunPieWorldTransitionAndSaveIsolationTests(
        string SourceRoot,
        Action<bool, string> Check)
    {
        var PreviousRoot = Environment.GetEnvironmentVariable("SHARPENGINE_ROOT");
        var PreviousManifest = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
        Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", SourceRoot);
        Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", null);
        var Editor = new EditorRuntime(0, 800, 600, 0);
        try
        {
            Editor.Initialize();
            var AuthoringWorldId = Editor.World!.Data.WorldId;
            var AuthoringEntityIds = Editor.World.Entities.Select(Entity => Entity.Id).ToArray();

            Editor.InvokeUiAction("editor.play");
            Check(Editor.Instance is not null && Editor.RuntimeWorld is not null,
                "PIE starts a RuntimeInstance and active RuntimeWorld");
            Check(Editor.Instance!.SaveGame.Storage is MemorySaveGameStorage,
                "PIE uses isolated memory SaveGame storage");

            var PiePayload = new JsonObject
            {
                ["progress"] = 7,
            };
            _ = Editor.RuntimeWorld!.SaveWorldState("pie_slot", PiePayload);
            Check(Editor.Instance.SaveGame.Exists("pie_slot"),
                "PIE RuntimeWorld can write and read isolated PIE save slots");

            var AlternateScene = CreateBasicWorldScene("pie-next-world", "PIE Next World", WithCamera: true, Registry: Editor.Components!);
            _ = Editor.RuntimeWorld.RequestLoadWorld(AlternateScene, Editor.Components);
            Editor.Update(0.016f);

            Check(Editor.RuntimeWorld is not null &&
                Editor.RuntimeWorld.WorldId == "pie-next-world" &&
                Editor.World is not null &&
                Editor.World.Data.WorldId == "pie-next-world",
                "PIE world transition updates RuntimeWorld and preview WorldDocument");

            // Invalid transition inside PIE must not crash Editor and must preserve current PIE world.
            _ = Editor.RuntimeWorld!.RequestLoadWorld("engine://worlds/does-not-exist");
            Editor.Update(0.016f);
            Check(Editor.Instance.LastTransitionStatus == WorldTransitionStatus.Rejected &&
                Editor.RuntimeWorld is not null &&
                Editor.RuntimeWorld.WorldId == "pie-next-world",
                "Rejected PIE world transition keeps Editor and current PIE world alive");

            Editor.InvokeUiAction("editor.stop");
            Check(Editor.RuntimeWorld is null && Editor.Instance is null,
                "PIE Stop disposes RuntimeInstance and RuntimeWorld");
            Check(Editor.World is not null &&
                Editor.World.Data.WorldId == AuthoringWorldId &&
                Editor.World.Entities.Select(Entity => Entity.Id).SequenceEqual(AuthoringEntityIds),
                "PIE Stop restores original authoring World untouched even after runtime world switches");

            Editor.InvokeUiAction("editor.play");
            Check(!Editor.Instance!.SaveGame.Exists("pie_slot"),
                "Fresh PIE session starts with clean isolated SaveGame storage");
            Editor.InvokeUiAction("editor.stop");
        }
        finally
        {
            Editor.Shutdown();
            Environment.SetEnvironmentVariable("SHARPENGINE_ROOT", PreviousRoot);
            Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", PreviousManifest);
        }
    }

    private static SceneData CreateBasicWorldScene(
        string WorldId,
        string Name,
        bool WithCamera,
        ComponentRegistry Registry)
    {
        var Scene = new SceneData
        {
            WorldId = WorldId,
            Name = Name,
        };
        var Ground = Scene.CreateEntity(Registry, "Ground");
        _ = Scene.AddComponent(Registry, Ground.EntityId, "engine.mesh-renderer");
        if (WithCamera)
        {
            var Camera = Scene.CreateEntity(Registry, "MainCamera");
            _ = Scene.AddComponent(Registry, Camera.EntityId, "engine.camera");
            Scene.ActiveCameraId = Camera.EntityId;
        }
        Scene.Validate(Registry);
        return Scene;
    }
}
