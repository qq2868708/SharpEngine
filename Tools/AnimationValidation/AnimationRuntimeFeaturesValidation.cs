using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.World;

internal static class AnimationRuntimeFeaturesValidation
{
    internal static void Run(string Root, ComponentRegistry Registry, Action<bool, string> Check)
    {
        ValidateStateMachineSchemaAndPlayer(Check);
        ValidateNotifyIntervals(Check);
        ValidatePoseBlender(Check);
        ValidateRuntimeAnimatorFeatures(Registry, Check);
    }

    private static void ValidateStateMachineSchemaAndPlayer(Action<bool, string> Check)
    {
        var Bones = new SkeletonBone[]
        {
            new("root", "Root", null, BoneTransform.Identity),
            new("child", "Child", "root", BoneTransform.Identity),
        };
        SkeletalAnimationAsset MakeClip(string Id, float Offset)
        {
            return new SkeletalAnimationAsset(
                "engine://animations/" + Id,
                Id,
                2.0,
                30f,
                Bones,
                [
                    new BoneTrack("child", "child",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(Offset, 0, 0), Quaternion.Identity, Vector3.One)),
                        new BoneKeyframe(2.0, new BoneTransform(new Vector3(Offset, 0, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                ]);
        }

        var ClipA = MakeClip("rt-a", 0f);
        var ClipB = MakeClip("rt-b", 10f);
        var ClipC = MakeClip("rt-c", 20f);
        var ClipD = MakeClip("rt-d", 30f);
        var Clips = new Dictionary<string, SkeletalAnimationAsset>(StringComparer.OrdinalIgnoreCase)
        {
            [ClipA.AssetId] = ClipA,
            [ClipB.AssetId] = ClipB,
            [ClipC.AssetId] = ClipC,
            [ClipD.AssetId] = ClipD,
        };

        // 1. Default schema round-trip omits default optional fields (byte-identical).
        var DefaultGraphJson = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["kind"] = "animation-state-machine",
            ["assetId"] = "engine://animation-state-machines/rt-default",
            ["name"] = "Default RoundTrip",
            ["initialStateId"] = "A",
            ["parameters"] = new JsonArray(new JsonObject
            {
                ["parameterId"] = "Speed",
                ["defaultValue"] = 0,
            }),
            ["states"] = new JsonArray(
                StateNode("A", ClipA.AssetId),
                StateNode("B", ClipB.AssetId)),
            ["transitions"] = new JsonArray(new JsonObject
            {
                ["transitionId"] = "A-B",
                ["fromStateId"] = "A",
                ["toStateId"] = "B",
                ["exitTime"] = null,
                ["conditions"] = new JsonArray(),
                ["blendDuration"] = 0.5,
                ["blendCurve"] = "Linear",
            }),
        };
        var DefaultRaw = DefaultGraphJson.ToJsonString();
        var DefaultAsset = AnimationStateMachineAsset.Parse(DefaultRaw);
        Check(DefaultAsset.Parameters[0].Type == AnimationParameterType.Float &&
            !DefaultAsset.Transitions[0].CanInterrupt &&
            !DefaultAsset.Transitions[0].CanTransitionToSelf &&
            DefaultAsset.Serialize(false) == DefaultRaw,
            "v2 default parameter type and transition flags omit optional fields for byte-identical round-trip");

        var ExplicitDefaultGraphJson = (JsonObject)DefaultGraphJson.DeepClone();
        ExplicitDefaultGraphJson["parameters"]![0]!["type"] = "Float";
        ExplicitDefaultGraphJson["transitions"]![0]!["canInterrupt"] = false;
        ExplicitDefaultGraphJson["transitions"]![0]!["canTransitionToSelf"] = false;
        var ExplicitDefaultAsset = AnimationStateMachineAsset.Parse(ExplicitDefaultGraphJson.ToJsonString());
        Check(ExplicitDefaultAsset.Serialize(false) == DefaultRaw,
            "explicit default type Float and false transition flags normalize by omitting defaults");

        // 2. Full Milestone C graph: Float/Int/Bool/Trigger, AnyState, CanInterrupt, CanTransitionToSelf.
        var GraphJson = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["kind"] = "animation-state-machine",
            ["assetId"] = "engine://animation-state-machines/rt-full",
            ["name"] = "Runtime Features Graph",
            ["initialStateId"] = "A",
            ["parameters"] = new JsonArray(
                new JsonObject
                {
                    ["parameterId"] = "Speed",
                    ["defaultValue"] = 0,
                },
                new JsonObject
                {
                    ["parameterId"] = "Combo",
                    ["defaultValue"] = 0,
                    ["type"] = "Int",
                },
                new JsonObject
                {
                    ["parameterId"] = "Alive",
                    ["defaultValue"] = 1,
                    ["type"] = "Bool",
                },
                new JsonObject
                {
                    ["parameterId"] = "Attack",
                    ["defaultValue"] = 0,
                    ["type"] = "Trigger",
                },
                new JsonObject
                {
                    ["parameterId"] = "Hurt",
                    ["defaultValue"] = 0,
                    ["type"] = "Trigger",
                },
                new JsonObject
                {
                    ["parameterId"] = "Finish",
                    ["defaultValue"] = 0,
                    ["type"] = "Trigger",
                }),
            ["states"] = new JsonArray(
                StateNode("A", ClipA.AssetId),
                StateNode("B", ClipB.AssetId),
                StateNode("C", ClipC.AssetId),
                StateNode("D", ClipD.AssetId)),
            ["transitions"] = new JsonArray(
                new JsonObject
                {
                    ["transitionId"] = "Any-D-Priority",
                    ["fromStateId"] = AnimationStateMachineAsset.AnyStateId,
                    ["toStateId"] = "D",
                    ["exitTime"] = null,
                    ["conditions"] = new JsonArray(ConditionNode("Finish", "Greater", 0)),
                    ["blendDuration"] = 1.0,
                    ["blendCurve"] = "Linear",
                    ["canInterrupt"] = true,
                    ["canTransitionToSelf"] = false,
                },
                new JsonObject
                {
                    ["transitionId"] = "Any-C-Self",
                    ["fromStateId"] = AnimationStateMachineAsset.AnyStateId,
                    ["toStateId"] = "C",
                    ["exitTime"] = null,
                    ["conditions"] = new JsonArray(ConditionNode("Hurt", "Greater", 0)),
                    ["blendDuration"] = 1.0,
                    ["blendCurve"] = "Linear",
                    ["canInterrupt"] = true,
                    ["canTransitionToSelf"] = true,
                },
                new JsonObject
                {
                    ["transitionId"] = "A-B-Trigger",
                    ["fromStateId"] = "A",
                    ["toStateId"] = "B",
                    ["exitTime"] = null,
                    ["conditions"] = new JsonArray(ConditionNode("Attack", "Greater", 0)),
                    ["blendDuration"] = 1.0,
                    ["blendCurve"] = "Linear",
                },
                new JsonObject
                {
                    ["transitionId"] = "B-A-NonInterrupt",
                    ["fromStateId"] = "B",
                    ["toStateId"] = "A",
                    ["exitTime"] = null,
                    ["conditions"] = new JsonArray(ConditionNode("Speed", "Equal", 0)),
                    ["blendDuration"] = 0.0,
                    ["blendCurve"] = "Linear",
                }),
        };

        var Graph = AnimationStateMachineAsset.Parse(GraphJson.ToJsonString());
        Check(Graph.Parameters[1].Type == AnimationParameterType.Int &&
            Graph.Parameters[2].Type == AnimationParameterType.Bool &&
            Graph.Parameters[3].Type == AnimationParameterType.Trigger &&
            Graph.Transitions[0].FromStateId == AnimationStateMachineAsset.AnyStateId &&
            Graph.Transitions[0].CanInterrupt &&
            !Graph.Transitions[0].CanTransitionToSelf &&
            Graph.Transitions[1].CanTransitionToSelf &&
            AnimationStateMachineAsset.Parse(Graph.Serialize(false)).Serialize(false) == Graph.Serialize(false),
            "typed parameters, AnyState, CanInterrupt and CanTransitionToSelf parse and round-trip deterministically");

        // Reject invalid extensions without silent defaulting.
        foreach (var Mutate in new Action<JsonObject>[]
        {
            Doc => Doc["parameters"]![0]!["type"] = "Vector3",
            Doc => Doc["parameters"]![0]!["type"] = null,
            Doc => Doc["states"]![0]!["stateId"] = "*",
            Doc => Doc["transitions"]![0]!["toStateId"] = "*",
            Doc => Doc["transitions"]![2]!["toStateId"] = "A",
            Doc => Doc["transitions"]![0]!["canInterrupt"] = "yes",
            Doc => Doc["transitions"]![0]!["canTransitionToSelf"] = null,
        })
        {
            var Bad = (JsonObject)GraphJson.DeepClone();
            Mutate(Bad);
            var Rejected = false;
            try
            {
                _ = AnimationStateMachineAsset.Parse(Bad.ToJsonString());
            }
            catch (InvalidDataException)
            {
                Rejected = true;
            }
            Check(Rejected, "invalid state machine parameter type, AnyState target, or transition flag is rejected");
        }

        // 3. Trigger auto-consumption, AnyState priority, interruptible mid-blend cross-fade (zero pop), and CrossFade.
        var Player = new AnimationStateMachinePlayer(Graph, Clips, Bones);
        var CallbackTriggers = new List<string>();
        Player.TriggerConsumed += TriggerId =>
        {
            CallbackTriggers.Add(TriggerId);
        };
        var Values = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["Speed"] = 0,
            ["Combo"] = 1,
            ["Alive"] = 1,
            ["Attack"] = 1,
            ["Hurt"] = 0,
            ["Finish"] = 0,
        };
        Player.Advance(0.25, Values);
        Check(Player.StateId == "B" && Player.IsBlending &&
            Player.ConsumedTriggers.SequenceEqual(["Attack"]) &&
            CallbackTriggers.SequenceEqual(["Attack"]) &&
            Values["Attack"] == 0,
            "trigger transition auto-consumes the trigger parameter and invokes TriggerConsumed");

        // Non-interruptible transition B -> A (Speed == 0) must NOT interrupt the active A -> B blend.
        Player.Advance(0.5, Values);
        var HalfPoseBeforeInterrupt = Player.Sample().Get("child").Position.X;
        Check(Player.StateId == "B" && Player.IsBlending &&
            Math.Abs(HalfPoseBeforeInterrupt - 5.0f) < 1e-5f &&
            Math.Abs(Player.NormalizedTime - 0.25) < 1e-6,
            "non-interruptible transitions wait during active blend and NormalizedTime tracks clip progress");

        // Interrupt mid-blend A -> B at weight 0.5 using AnyState -> C (CanInterrupt = true, Trigger Hurt = 1).
        Values["Hurt"] = 1;
        Player.Advance(0.0001, Values);
        var PoseAtInterrupt = Player.Sample().Get("child").Position.X;
        Check(Player.StateId == "C" && Player.IsBlending &&
            Values["Hurt"] == 0 &&
            Player.ConsumedTriggers.SequenceEqual(["Hurt"]) &&
            Math.Abs(PoseAtInterrupt - 5.001f) < 1e-3f,
            "interruptible AnyState transition interrupts active blend continuously with zero pose pop");

        // Advance halfway through the interrupted blend from frozen pose (~5.001) to C (20.0) => ~12.5005.
        Player.Advance(0.5, Values);
        var MidInterruptedPose = Player.Sample().Get("child").Position.X;
        var ExpectedMid = PoseAtInterrupt + (20f - PoseAtInterrupt) * 0.5f;
        Check(Player.StateId == "C" && Player.IsBlending &&
            Math.Abs(MidInterruptedPose - ExpectedMid) < 1e-4f,
            "interrupted blend cross-fades smoothly from FrozenSourcePose to new target state");

        // Chained second mid-blend interruption via higher-priority AnyState -> D when both Finish and Hurt are set!
        Values["Finish"] = 1;
        Values["Hurt"] = 1;
        Player.Advance(0.0001, Values);
        var PoseAtSecondInterrupt = Player.Sample().Get("child").Position.X;
        Check(Player.StateId == "D" && Player.IsBlending &&
            Values["Finish"] == 0 && Values["Hurt"] == 1 &&
            Math.Abs(PoseAtSecondInterrupt - MidInterruptedPose) < 0.01f,
            "AnyState transitions respect declared priority order and support chained mid-blend interruption without popping");

        // Complete blend to D.
        Values["Hurt"] = 0;
        Player.Advance(1.0, Values);
        Check(Player.StateId == "D" && !Player.IsBlending &&
            Math.Abs(Player.Sample().Get("child").Position.X - 30f) < 1e-5f,
            "interrupted blend finishes cleanly at target pose");

        // CanTransitionToSelf == false on Any-D-Priority prevents D -> D even when Finish == 1.
        Values["Finish"] = 1;
        Player.Advance(0.2, Values);
        Check(Player.StateId == "D" && !Player.IsBlending && Values["Finish"] == 1 && Player.ConsumedTriggers.Count == 0,
            "AnyState transition with CanTransitionToSelf false does not re-enter active state");
        Values["Finish"] = 0;

        // CanTransitionToSelf == true on Any-C-Self allows re-entering C from C.
        Player.Seek("C", 0.5);
        Values["Hurt"] = 1;
        Player.Advance(0.1, Values);
        Check(Player.StateId == "C" && Player.IsBlending && Player.Time == 0 && Values["Hurt"] == 0,
            "AnyState transition with CanTransitionToSelf true re-triggers active state smoothly");

        // Explicit CrossFade with duration and curve override.
        Player.CrossFade("A", 0.5, "SmoothStep");
        Check(Player.StateId == "A" && Player.IsBlending && Player.Time == 0,
            "CrossFade starts a smooth blend with explicit duration and curve override");
        Player.Advance(0.5, Values);
        Check(Player.StateId == "A" && !Player.IsBlending &&
            Math.Abs(Player.Sample().Get("child").Position.X) < 1e-5f,
            "CrossFade finishes cleanly at the requested state");
    }

    private static void ValidateNotifyIntervals(Action<bool, string> Check)
    {
        var Notifies = new AnimationNotify[]
        {
            new("point", "Spark", 0.25, 0.0),
            new("start", "StepStart", 0.0, 0.15),
            new("mid", "HitWindow", 0.4, 0.2),
            new("tail", "StepTail", 0.9, 0.1),
        };

        // Non-looping half-open (prev, curr] with no boundary double-fire.
        var First = AnimationNotifyTracker.EvaluateInterval(Notifies, 1.0, "clip://test", 0.0, 0.4, false, "Attack", true);
        Check(First.Count == 4 &&
            First[0].NotifyId == "start" && First[0].Kind == AnimationNotifyEventKind.Begin &&
            First[1].NotifyId == "start" && First[1].Kind == AnimationNotifyEventKind.End &&
            First[2].NotifyId == "point" && First[2].Kind == AnimationNotifyEventKind.Triggered &&
            First[3].NotifyId == "mid" && First[3].Kind == AnimationNotifyEventKind.Begin &&
            First[3].StateId == "Attack",
            "non-looping notify interval emits Begin, End, and Triggered in deterministic chronological order");

        var Second = AnimationNotifyTracker.EvaluateInterval(Notifies, 1.0, "clip://test", 0.4, 0.6, false, "Attack", false);
        Check(Second.Count == 1 && Second[0].NotifyId == "mid" && Second[0].Kind == AnimationNotifyEventKind.End,
            "consecutive (prev, curr] notify intervals do not double-fire events on the shared boundary");

        // Looping wrap-around (0.85, 0.20] crosses 1.0 -> 0.0 cleanly.
        var Wrapped = AnimationNotifyTracker.EvaluateInterval(Notifies, 1.0, "clip://test", 0.85, 0.20, true, "Walk", false);
        Check(Wrapped.Count == 4 &&
            Wrapped[0].NotifyId == "tail" && Wrapped[0].Kind == AnimationNotifyEventKind.Begin &&
            Wrapped[1].NotifyId == "tail" && Wrapped[1].Kind == AnimationNotifyEventKind.End &&
            Wrapped[2].NotifyId == "start" && Wrapped[2].Kind == AnimationNotifyEventKind.Begin &&
            Wrapped[3].NotifyId == "start" && Wrapped[3].Kind == AnimationNotifyEventKind.End,
            "looping wrap-around notify interval fires tail and wrapped head notifies in exact order");

        // Multi-cycle advance fires across two complete loops.
        var Multi = AnimationNotifyTracker.EvaluateAdvance(
            [new AnimationNotify("step", "Footstep", 0.5, 0.1)],
            1.0,
            "clip://test",
            0.2,
            2.0,
            true);
        Check(Multi.Count == 4 &&
            Multi[0].Kind == AnimationNotifyEventKind.Begin &&
            Multi[1].Kind == AnimationNotifyEventKind.End &&
            Multi[2].Kind == AnimationNotifyEventKind.Begin &&
            Multi[3].Kind == AnimationNotifyEventKind.End,
            "multi-cycle notify advance evaluates every loop cycle deterministically");
    }

    private static void ValidatePoseBlender(Action<bool, string> Check)
    {
        var Bones = new SkeletonBone[]
        {
            new("root", "Root", null, BoneTransform.Identity),
            new("pelvis", "Pelvis", "root", BoneTransform.Identity),
            new("leg_l", "LeftLeg", "pelvis", BoneTransform.Identity),
            new("spine", "Spine", "root", BoneTransform.Identity),
            new("arm_r", "RightArm", "spine", BoneTransform.Identity),
        };
        var Skeleton = new SkeletonAsset("engine://skeletons/layer-test", "Layer Test Skeleton", Bones);
        var UpperMask = AnimationBoneMask.FromBoneSubtree(Skeleton, "spine");
        Check(UpperMask.GetWeight("root") == 0f &&
            UpperMask.GetWeight("pelvis") == 0f &&
            UpperMask.GetWeight("leg_l") == 0f &&
            UpperMask.GetWeight("spine") == 1f &&
            UpperMask.GetWeight("arm_r") == 1f,
            "AnimationBoneMask.FromBoneSubtree isolates upper-body descendants and zeroes all other bones");

        var BasePose = new SkeletalPose(0.5,
        [
            ("root", BoneTransform.Identity),
            ("pelvis", new BoneTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One)),
            ("leg_l", new BoneTransform(new Vector3(2, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f), Vector3.One)),
            ("spine", new BoneTransform(new Vector3(0, 2, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f), Vector3.One)),
            ("arm_r", new BoneTransform(new Vector3(1, 3, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f), Vector3.One)),
        ]);

        var OverridePose = new SkeletalPose(0.2,
        [
            ("root", new BoneTransform(new Vector3(99, 0, 0), Quaternion.Identity, Vector3.One)),
            ("pelvis", new BoneTransform(new Vector3(99, 0, 0), Quaternion.Identity, Vector3.One)),
            ("leg_l", new BoneTransform(new Vector3(99, 0, 0), Quaternion.Identity, Vector3.One)),
            ("spine", new BoneTransform(new Vector3(0, 5, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f), Vector3.One)),
            ("arm_r", new BoneTransform(new Vector3(4, 6, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.0f), Vector3.One)),
        ]);

        var AdditivePose = new SkeletalPose(0.1,
        [
            ("root", new BoneTransform(new Vector3(50, 0, 0), Quaternion.Identity, Vector3.One)),
            ("spine", new BoneTransform(new Vector3(0, 0, 2), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f), new Vector3(1.2f, 1.2f, 1.2f))),
            ("arm_r", new BoneTransform(new Vector3(0, 0, 4), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.2f), Vector3.One)),
        ]);

        var Blended = AnimationPoseBlender.BlendLayers(
            Skeleton,
            BasePose,
            [
                new AnimationLayerSample(OverridePose, 1.0f, AnimationLayerBlendMode.Override, UpperMask),
                new AnimationLayerSample(AdditivePose, 0.5f, AnimationLayerBlendMode.Additive, UpperMask),
            ]);

        Check(Vector3.Distance(Blended.Get("leg_l").Position, new Vector3(2, 0, 0)) < 1e-5f &&
            Vector3.Distance(Blended.Get("pelvis").Position, new Vector3(0, 1, 0)) < 1e-5f &&
            Vector3.Distance(Blended.Get("root").Position, Vector3.Zero) < 1e-5f,
            "upper-body masked Override and Additive layers leave lower-body and root bones untouched");

        var Spine = Blended.Get("spine");
        var ExpectedSpineRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.8f);
        Check(Vector3.Distance(Spine.Position, new Vector3(0, 5, 1)) < 1e-5f &&
            Math.Abs(Quaternion.Dot(Spine.Rotation, ExpectedSpineRot)) > 0.9999f &&
            Math.Abs(Spine.Scale.X - 1.1f) < 1e-5f,
            "upper-body Override plus half-weight Additive blends position, rotation delta, and scale ratio accurately");

        var Arm = Blended.Get("arm_r");
        var ExpectedArmRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.1f);
        Check(Vector3.Distance(Arm.Position, new Vector3(4, 6, 2)) < 1e-5f &&
            Math.Abs(Quaternion.Dot(Arm.Rotation, ExpectedArmRot)) > 0.9999f,
            "additive layer composes deltas across masked child bones");
    }

    private static void ValidateRuntimeAnimatorFeatures(ComponentRegistry Registry, Action<bool, string> Check)
    {
        var Fixture = Directory.CreateTempSubdirectory("SharpEngine-AnimRuntimeFeatures-");
        try
        {
            File.WriteAllText(Path.Combine(Fixture.FullName, "engine.json"), "{}");
            var Content = Directory.CreateDirectory(Path.Combine(Fixture.FullName, "Content/Assets"));

            var Bones = new SkeletonBone[]
            {
                new("root", "Root", null, BoneTransform.Identity),
                new("pelvis", "Pelvis", "root", BoneTransform.Identity),
                new("leg_l", "LeftLeg", "pelvis", BoneTransform.Identity),
                new("spine", "Spine", "root", BoneTransform.Identity),
                new("arm_r", "RightArm", "spine", BoneTransform.Identity),
            };
            var Skeleton = new SkeletonAsset("engine://skeletons/hero", "Hero Skeleton", Bones);
            var MeshAsset = new SkeletalMeshAsset(
                "engine://meshes/hero",
                "Hero Mesh",
                Skeleton.AssetId,
                Bones,
                [
                    new AssetVector3(0, 0, 0),
                    new AssetVector3(1, 0, 0),
                    new AssetVector3(0, 1, 0),
                ],
                [0, 1, 2],
                [
                    BoneInfluences.Four(0, 0, 0, 0, 1, 0, 0, 0),
                    BoneInfluences.Four(2, 0, 0, 0, 1, 0, 0, 0),
                    BoneInfluences.Four(4, 0, 0, 0, 1, 0, 0, 0),
                ]);

            var WalkClip = new SkeletalAnimationAsset(
                "engine://animations/hero-walk",
                "Hero Walk",
                1.0,
                30f,
                Bones,
                [
                    new BoneTrack("leg", "leg_l",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One)),
                        new BoneKeyframe(1.0, new BoneTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                    new BoneTrack("arm", "arm_r",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(2, 0, 0), Quaternion.Identity, Vector3.One)),
                        new BoneKeyframe(1.0, new BoneTransform(new Vector3(2, 0, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                ],
                Skeleton.AssetId,
                null,
                null,
                [
                    new AnimationNotify("step-head", "FootstepHead", 0.05, 0.10),
                    new AnimationNotify("step-tail", "FootstepTail", 0.85, 0.15),
                ]);

            var AttackClip = new SkeletalAnimationAsset(
                "engine://animations/hero-attack",
                "Hero Attack",
                1.0,
                30f,
                Bones,
                [
                    new BoneTrack("leg", "leg_l",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(3, 0, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                    new BoneTrack("arm", "arm_r",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(10, 0, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                ],
                Skeleton.AssetId,
                null,
                null,
                [
                    new AnimationNotify("hit", "HitWindow", 0.1, 0.5),
                ]);

            var WaveClip = new SkeletalAnimationAsset(
                "engine://animations/hero-wave",
                "Hero Wave",
                1.0,
                30f,
                Bones,
                [
                    new BoneTrack("leg", "leg_l",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(99, 0, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                    new BoneTrack("arm", "arm_r",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(5, 0, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                ],
                Skeleton.AssetId);

            var AimAdditiveClip = new SkeletalAnimationAsset(
                "engine://animations/hero-aim-add",
                "Hero Aim Additive",
                1.0,
                30f,
                Bones,
                [
                    new BoneTrack("arm", "arm_r",
                    [
                        new BoneKeyframe(0, new BoneTransform(new Vector3(0, 4, 0), Quaternion.Identity, Vector3.One)),
                    ]),
                ],
                Skeleton.AssetId);

            var ControllerJson = new JsonObject
            {
                ["schemaVersion"] = 2,
                ["kind"] = "animation-state-machine",
                ["assetId"] = "engine://animation-state-machines/hero",
                ["name"] = "Hero Controller",
                ["initialStateId"] = "Walk",
                ["parameters"] = new JsonArray(
                    new JsonObject
                    {
                        ["parameterId"] = "Speed",
                        ["defaultValue"] = 0,
                    },
                    new JsonObject
                    {
                        ["parameterId"] = "Combo",
                        ["defaultValue"] = 0,
                        ["type"] = "Int",
                    },
                    new JsonObject
                    {
                        ["parameterId"] = "Alert",
                        ["defaultValue"] = 0,
                        ["type"] = "Bool",
                    },
                    new JsonObject
                    {
                        ["parameterId"] = "Attack",
                        ["defaultValue"] = 0,
                        ["type"] = "Trigger",
                    }),
                ["states"] = new JsonArray(
                    StateNode("Walk", WalkClip.AssetId),
                    StateNode("Attack", AttackClip.AssetId)),
                ["transitions"] = new JsonArray(
                    new JsonObject
                    {
                        ["transitionId"] = "Any-Attack",
                        ["fromStateId"] = AnimationStateMachineAsset.AnyStateId,
                        ["toStateId"] = "Attack",
                        ["exitTime"] = null,
                        ["conditions"] = new JsonArray(ConditionNode("Attack", "Greater", 0)),
                        ["blendDuration"] = 0.5,
                        ["blendCurve"] = "Linear",
                        ["canInterrupt"] = true,
                    }),
            };

            File.WriteAllText(Path.Combine(Content.FullName, "hero.sskeleton"), Skeleton.Serialize());
            File.WriteAllText(Path.Combine(Content.FullName, "hero.sskeletalmesh"), MeshAsset.Serialize());
            File.WriteAllText(Path.Combine(Content.FullName, "walk.sskeletalanimation"), WalkClip.Serialize());
            File.WriteAllText(Path.Combine(Content.FullName, "attack.sskeletalanimation"), AttackClip.Serialize());
            File.WriteAllText(Path.Combine(Content.FullName, "wave.sskeletalanimation"), WaveClip.Serialize());
            File.WriteAllText(Path.Combine(Content.FullName, "aim.sskeletalanimation"), AimAdditiveClip.Serialize());
            File.WriteAllText(Path.Combine(Content.FullName, "hero.sanimationstatemachine"), ControllerJson.ToJsonString());
            File.WriteAllText(Path.Combine(Content.FullName, "assets.json"), new JsonObject
            {
                ["schemaVersion"] = 2,
                ["assets"] = new JsonArray(
                    AssetEntry("skeletons/hero", "Skeleton", "hero.sskeleton"),
                    AssetEntry("meshes/hero", "SkeletalMesh", "hero.sskeletalmesh"),
                    AssetEntry("animations/hero-walk", "SkeletalAnimation", "walk.sskeletalanimation"),
                    AssetEntry("animations/hero-attack", "SkeletalAnimation", "attack.sskeletalanimation"),
                    AssetEntry("animations/hero-wave", "SkeletalAnimation", "wave.sskeletalanimation"),
                    AssetEntry("animations/hero-aim-add", "SkeletalAnimation", "aim.sskeletalanimation"),
                    AssetEntry("animation-state-machines/hero", "AnimationStateMachine", "hero.sanimationstatemachine")),
            }.ToJsonString());

            var Assets = AssetRegistry.Load(Fixture.FullName);
            var Data = new SceneData();
            var Entity = Data.CreateEntity(Registry, "Hero");
            var MeshRecord = Data.AddComponent(Registry, Entity.EntityId, "engine.skeletal-mesh", new JsonObject
            {
                ["Mesh"] = MeshAsset.AssetId,
            }).Single();
            var AnimatorRecord = Data.AddComponent(Registry, Entity.EntityId, "engine.animator", new JsonObject
            {
                ["Target"] = MeshRecord.ComponentId,
                ["Controller"] = "engine://animation-state-machines/hero",
            }).Single();

            Check(AnimatorRecord.SchemaVersion == 3 && AnimatorRecord.State.Count == 11,
                "AnimatorComponent retains SchemaVersion 3 and exact 11 serialized fields");

            using var Runtime = new RuntimeWorld(Data, Registry, Assets);
            var Animator = (AnimatorComponent)Runtime.FindComponent(AnimatorRecord.ComponentId)!;

            var DispatchedNotifies = new List<AnimationNotifyEvent>();
            Animator.NotifyTriggered += Item =>
            {
                DispatchedNotifies.Add(Item);
            };

            // Gameplay API typed parameter getters/setters + ResetTrigger.
            Animator.SetFloat("Speed", 3.5f);
            Animator.SetInt("Combo", 2);
            Animator.SetBool("Alert", true);
            Animator.SetTrigger("Attack");
            Animator.ResetTrigger("Attack");
            Check(Math.Abs(Animator.GetFloat("Speed") - 3.5f) < 1e-6f &&
                Animator.GetInt("Combo") == 2 &&
                Animator.GetBool("Alert") &&
                !Animator.GetBool("Attack") &&
                Animator.CurrentStateId == "Walk" &&
                !Animator.IsInTransition,
                "AnimatorComponent gameplay API sets/gets Float, Int, Bool and resets Trigger cleanly");

            // Runtime loop-wrap notify dispatch.
            Runtime.Tick(0.8f);
            DispatchedNotifies.Clear();
            Runtime.Tick(0.4f);
            Check(Animator.FrameNotifies.Count == 4 &&
                DispatchedNotifies.Count == 4 &&
                Animator.FrameNotifies[0].NotifyId == "step-tail" &&
                Animator.FrameNotifies[0].Kind == AnimationNotifyEventKind.Begin &&
                Animator.FrameNotifies[1].NotifyId == "step-tail" &&
                Animator.FrameNotifies[1].Kind == AnimationNotifyEventKind.End &&
                Animator.FrameNotifies[2].NotifyId == "step-head" &&
                Animator.FrameNotifies[2].Kind == AnimationNotifyEventKind.Begin &&
                Animator.FrameNotifies[3].NotifyId == "step-head" &&
                Animator.FrameNotifies[3].Kind == AnimationNotifyEventKind.End &&
                Math.Abs(Animator.NormalizedTime - 0.2) < 1e-5,
                "AnimatorComponent dispatches FrameNotifies and NotifyTriggered across loop wrap without misses or duplicates");

            // Trigger fires Attack via AnyState and auto-consumes back to false.
            Animator.SetTrigger("Attack");
            Runtime.Tick(0.1f);
            Check(Animator.CurrentStateId == "Attack" && Animator.IsInTransition && !Animator.GetBool("Attack"),
                "AnimatorComponent SetTrigger fires transition and auto-consumes the trigger");

            // Advance into Attack HitWindow notify, then CrossFade back to Walk and verify active notify flushes End.
            Runtime.Tick(0.2f);
            Check(Animator.FrameNotifies.Any(Item => Item.NotifyId == "hit" && Item.Kind == AnimationNotifyEventKind.Begin),
                "state machine state emits Begin notify while playing");
            Animator.CrossFade("Walk", 0.4, "SmoothStep");
            Check(Animator.CurrentStateId == "Walk" && Animator.IsInTransition,
                "AnimatorComponent CrossFade starts a smooth transition immediately");
            Animator.PlayState("Walk", 0.0);
            Runtime.Tick(0f);
            Check(Animator.CurrentStateId == "Walk" && !Animator.IsInTransition && Math.Abs(Animator.NormalizedTime) < 1e-6,
                "AnimatorComponent PlayState jumps directly to the requested state and cancels blending");

            // Runtime upper-body masked Override + Additive layer stack on AnimatorComponent.
            var UpperMask = AnimationBoneMask.FromBoneSubtree(Skeleton, "spine");
            Animator.SetLayerClip("upper", WaveClip.AssetId, 1.0f, AnimationLayerBlendMode.Override, UpperMask);
            Animator.SetLayerClip("aim", AimAdditiveClip.AssetId, 0.5f, AnimationLayerBlendMode.Additive, UpperMask);
            Runtime.Tick(0.1f);
            var MeshFrame = Runtime.Frame.Get<SkeletonFrameState>(MeshRecord.ComponentId)!.ToJson();
            var BonesJson = MeshFrame["localPose"]!["bones"]!.AsArray();
            var LegPos = ReadPos(BonesJson, "leg_l");
            var ArmPos = ReadPos(BonesJson, "arm_r");
            Check(Vector3.Distance(LegPos, new Vector3(1, 0, 0)) < 1e-5f &&
                Vector3.Distance(ArmPos, new Vector3(5, 2, 0)) < 1e-5f,
                "AnimatorComponent blends masked Override and Additive layers before Target.SetPose");

            // SetLayerWeight updates blend weight live.
            Animator.SetLayerWeight("aim", 1.0f);
            Runtime.Tick(0.1f);
            ArmPos = ReadPos(Runtime.Frame.Get<SkeletonFrameState>(MeshRecord.ComponentId)!.ToJson()["localPose"]!["bones"]!.AsArray(), "arm_r");
            Check(Vector3.Distance(ArmPos, new Vector3(5, 4, 0)) < 1e-5f,
                "AnimatorComponent SetLayerWeight adjusts live layer influence");

            // ClearLayer removes layers and restores base pose.
            Check(Animator.ClearLayer("upper") && Animator.ClearLayer("aim") && !Animator.ClearLayer("missing"),
                "AnimatorComponent ClearLayer removes active layers and returns false for unknown IDs");
            Runtime.Tick(0.1f);
            ArmPos = ReadPos(Runtime.Frame.Get<SkeletonFrameState>(MeshRecord.ComponentId)!.ToJson()["localPose"]!["bones"]!.AsArray(), "arm_r");
            Check(Vector3.Distance(ArmPos, new Vector3(2, 0, 0)) < 1e-5f,
                "clearing all runtime layers restores the base animation pose");
        }
        finally
        {
            Fixture.Delete(true);
        }
    }

    private static Vector3 ReadPos(JsonArray BonesJson, string BoneId)
    {
        var Bone = BonesJson.Single(Item => Item!["boneId"]!.GetValue<string>() == BoneId)!;
        var Pos = Bone["position"]!.AsArray();
        return new Vector3(Pos[0]!.GetValue<float>(), Pos[1]!.GetValue<float>(), Pos[2]!.GetValue<float>());
    }

    private static JsonObject StateNode(string StateId, string ClipId)
    {
        return new JsonObject
        {
            ["stateId"] = StateId,
            ["clipId"] = ClipId,
            ["loop"] = true,
            ["speed"] = 1,
        };
    }

    private static JsonObject ConditionNode(string ParameterId, string Comparison, double Value)
    {
        return new JsonObject
        {
            ["parameterId"] = ParameterId,
            ["comparison"] = Comparison,
            ["value"] = Value,
        };
    }

    private static JsonObject AssetEntry(string Id, string Type, string Name)
    {
        return new JsonObject
        {
            ["id"] = Id,
            ["type"] = Type,
            ["path"] = "Assets/" + Name,
        };
    }
}
