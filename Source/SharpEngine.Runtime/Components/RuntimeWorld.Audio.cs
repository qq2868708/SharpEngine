using System.Numerics;
using SharpEngine.Audio;
using SharpEngine.Mathematics;

namespace SharpEngine.Components;

public sealed partial class RuntimeWorld
{
    private readonly HashSet<ulong> OwnedAudioVoices = [];

    public IAudioRuntime Audio
    {
        get
        {
            return Instance.Audio;
        }
    }

    internal void TrackAudioVoice(AudioVoiceHandle Handle)
    {
        if (Handle.IsValid)
        {
            OwnedAudioVoices.Add(Handle.Id);
        }
    }

    internal void UntrackAudioVoice(AudioVoiceHandle Handle)
    {
        if (Handle.IsValid)
        {
            _ = OwnedAudioVoices.Remove(Handle.Id);
        }
    }

    internal void SyncAudio()
    {
        var Listener = ResolveActiveAudioListener();
        if (Listener is not null)
        {
            var Pose = ExtractAudioListenerPose(EntityTransformMath.WorldMatrix(Listener.Entity));
            Audio.SetListener(Pose, Listener.Volume);
        }
        else
        {
            var CameraEntity = ResolveAudioFallbackCameraEntity();
            if (CameraEntity is not null)
            {
                var Pose = ExtractAudioListenerPose(EntityTransformMath.WorldMatrix(CameraEntity));
                Audio.SetListener(Pose, 1.0f);
            }
            else
            {
                Audio.SetListener(AudioListenerPose.Default, 1.0f);
            }
        }

        foreach (var Entity in _entities.Values)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            foreach (var Component in Entity.MutableComponents)
            {
                var Source = Component as AudioSourceComponent;
                if (Source is not null && Source.IsAlive && Source.EffectiveEnabled)
                {
                    Source.SyncVoice();
                }
            }
        }
    }

    private void StopOwnedAudioVoices()
    {
        if (OwnedAudioVoices.Count == 0)
        {
            return;
        }
        var Handles = OwnedAudioVoices.ToArray();
        OwnedAudioVoices.Clear();
        for (var Index = 0; Index < Handles.Length; Index++)
        {
            Audio.StopVoice(new AudioVoiceHandle(Handles[Index]));
        }
    }

    private AudioListenerComponent? ResolveActiveAudioListener()
    {
        AudioListenerComponent? Best = null;
        foreach (var Entity in _entities.Values)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            foreach (var Component in Entity.MutableComponents)
            {
                var Listener = Component as AudioListenerComponent;
                if (Listener is null || !Listener.IsAlive || !Listener.EffectiveEnabled)
                {
                    continue;
                }
                if (Best is null ||
                    Listener.Priority > Best.Priority ||
                    (Listener.Priority == Best.Priority &&
                     string.CompareOrdinal(Listener.ComponentId, Best.ComponentId) < 0))
                {
                    Best = Listener;
                }
            }
        }
        return Best;
    }

    private SharpEntity? ResolveAudioFallbackCameraEntity()
    {
        var PlayerCamera = LocalPlayerController?.ViewCamera;
        if (PlayerCamera is not null && PlayerCamera.IsAlive &&
            PlayerCamera.EffectiveEnabled && PlayerCamera.Entity.ActiveInHierarchy)
        {
            return PlayerCamera.Entity;
        }

        if (!string.IsNullOrWhiteSpace(_identity.ActiveCameraId))
        {
            var IdentityCameraEntity = FindEntity(_identity.ActiveCameraId);
            if (IdentityCameraEntity is not null && IdentityCameraEntity.ActiveInHierarchy)
            {
                var IdentityCamera = IdentityCameraEntity.GetComponent<CameraComponent>();
                if (IdentityCamera is not null && IdentityCamera.IsAlive && IdentityCamera.EffectiveEnabled)
                {
                    return IdentityCameraEntity;
                }
            }
        }

        CameraComponent? BestCamera = null;
        foreach (var Entity in _entities.Values)
        {
            if (!Entity.ActiveInHierarchy)
            {
                continue;
            }
            foreach (var Component in Entity.MutableComponents)
            {
                var Camera = Component as CameraComponent;
                if (Camera is null || !Camera.IsAlive || !Camera.EffectiveEnabled)
                {
                    continue;
                }
                if (BestCamera is null ||
                    string.CompareOrdinal(Camera.ComponentId, BestCamera.ComponentId) < 0)
                {
                    BestCamera = Camera;
                }
            }
        }

        if (BestCamera is not null)
        {
            return BestCamera.Entity;
        }
        return null;
    }

    private static AudioListenerPose ExtractAudioListenerPose(Matrix4x4 WorldMatrix)
    {
        var Decomposed = TransformMath.TryDecompose(WorldMatrix, out var Position, out var Rotation, out _);
        if (Decomposed)
        {
            var Normalized = QuaternionMath.Normalize(Rotation);
            var Forward = Vector3.Transform(-Vector3.UnitZ, Normalized);
            var Up = Vector3.Transform(Vector3.UnitY, Normalized);
            var Right = Vector3.Transform(Vector3.UnitX, Normalized);
            return new AudioListenerPose(Position, Forward, Up, Right);
        }
        return new AudioListenerPose(
            WorldMatrix.Translation,
            -Vector3.UnitZ,
            Vector3.UnitY,
            Vector3.UnitX);
    }
}
