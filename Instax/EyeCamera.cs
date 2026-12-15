using System;
using System.Numerics;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Camera = FFXIVClientStructs.FFXIV.Client.Game.Camera;
using CameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace Instax;

/// <summary>
/// Overrides the game camera so that it sits at the local player's eyes and looks where the head points,
/// and optionally stops the local player from being drawn.
/// </summary>
public sealed unsafe class EyeCamera : IDisposable
{
    // Camera virtual function that pushes the final look-at / position to the scene camera (the one Cammy hooks).
    // Found by signature because its vtable slot moves between game patches (14 before 7.5, 15 after).
    private const string SetCameraLookAtSignature = "40 53 48 83 EC 30 44 8B 89 ?? ?? ?? ?? 48 8B DA";

    private delegate void SetCameraLookAtDelegate(Camera* camera, Vector3* lookAt, Vector3* position, Vector3* a4);
    // Native bools are 1 byte (only AL is meaningful); a managed bool would be marshalled as a 4-byte BOOL
    // and read garbage from the upper bits of EAX. Use byte for every native bool return.
    private delegate byte ShouldDrawGameObjectDelegate(CameraBase* camera, GameObject* gameObject, Vector3* sceneCameraPos, Vector3* lookAtVector);

    private readonly Hook<SetCameraLookAtDelegate> setLookAtHook;
    private readonly Hook<ShouldDrawGameObjectDelegate> shouldDrawHook;

    /// <summary>While true, the camera is placed at the eyes.</summary>
    public bool Active { get; set; }

    /// <summary>Frames rendered with the eye pose since <see cref="Active"/> became true.</summary>
    public int AppliedFrames { get; private set; }

    public EyeCamera()
    {
        var camera = CameraManager.Instance()->Camera;
        if (camera == null)
            throw new InvalidOperationException("Game camera is not available.");

        var address = FindSetCameraLookAt(camera);
        setLookAtHook = Plugin.Interop.HookFromAddress<SetCameraLookAtDelegate>(address, SetCameraLookAtDetour);
        shouldDrawHook = Plugin.Interop.HookFromAddress<ShouldDrawGameObjectDelegate>(
            (nint)CameraBase.MemberFunctionPointers.ShouldDrawGameObject, ShouldDrawGameObjectDetour);

        setLookAtHook.Enable();
        shouldDrawHook.Enable();
    }

    public void Dispose()
    {
        Active = false;
        setLookAtHook.Dispose();
        shouldDrawHook.Dispose();
    }

    private static nint FindSetCameraLookAt(Camera* camera)
    {
        var address = Plugin.SigScanner.ScanText(SetCameraLookAtSignature);

        // Sanity check: it must be one of the camera's own virtual functions.
        var vtbl = *(nint**)camera;
        for (var i = 0; i < 40; i++)
        {
            if (vtbl[i] == address)
            {
                Plugin.Log.Debug($"SetCameraLookAt is camera vfunc {i} at {address:X}");
                return address;
            }
        }

        throw new InvalidOperationException($"SetCameraLookAt signature matched {address:X}, which is not in the camera's vtable.");
    }

    public void ResetFrameCount() => AppliedFrames = 0;

    private void SetCameraLookAtDetour(Camera* camera, Vector3* lookAt, Vector3* position, Vector3* a4)
    {
        try
        {
            if (Active && lookAt != null && position != null && camera == CameraManager.Instance()->Camera && TryGetEyePose(out var eye, out var dir))
            {
                var cfg = Plugin.Config;
                eye += dir * cfg.ForwardOffset;
                *position = eye;
                *lookAt = eye + dir;
                AppliedFrames++;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Eye camera failed; disabling for this shot.");
            Active = false;
        }

        setLookAtHook.Original(camera, lookAt, position, a4);
    }

    private byte ShouldDrawGameObjectDetour(CameraBase* camera, GameObject* gameObject, Vector3* sceneCameraPos, Vector3* lookAtVector)
    {
        if (Active && Plugin.Config.HideSelf && gameObject != null && (nint)gameObject == Plugin.Objects.LocalPlayer?.Address)
            return 0;

        return shouldDrawHook.Original(camera, gameObject, sceneCameraPos, lookAtVector);
    }

    // CharacterBase height-scale factors (same offsets Brio uses in BrioCharacterBase).
    private const int ScaleFactor1Offset = 0x2A0;
    private const int ScaleFactor2Offset = 0x2A4;

    /// <summary>
    /// World-space point between the eyes and the direction the head faces.
    /// Bones are read the way Brio does: synced model-space pose per partial skeleton,
    /// then moved to world space with the draw object's position/rotation/scale.
    /// </summary>
    public static bool TryGetEyePose(out Vector3 eye, out Vector3 dir)
    {
        eye = default;
        dir = default;

        var player = Plugin.Objects.LocalPlayer;
        if (player == null)
            return false;

        var go = (GameObject*)player.Address;
        var cb = (CharacterBase*)go->DrawObject;
        if (cb == null || cb->Skeleton == null)
            return false;

        var modelMatrix = ModelToWorld(cb);

        Vector3? eyeL = null, eyeR = null, head = null;
        Quaternion headRot = Quaternion.Identity, headRefRot = Quaternion.Identity;

        var skel = cb->Skeleton;
        for (var p = 0; p < skel->PartialSkeletonCount; p++)
        {
            var pose = BestPose(&skel->PartialSkeletons[p]);
            if (pose == null || pose->Skeleton == null || pose->Skeleton->Bones.Data == null)
                continue;

            var hk = pose->Skeleton;
            for (var i = 0; i < hk->Bones.Length; i++)
            {
                var name = hk->Bones[i].Name.String;
                switch (name)
                {
                    case "j_f_eye_l" when eyeL == null:
                        eyeL = Translation(pose->AccessBoneModelSpace(i, hkaPose.PropagateOrNot.DontPropagate));
                        break;
                    case "j_f_eye_r" when eyeR == null:
                        eyeR = Translation(pose->AccessBoneModelSpace(i, hkaPose.PropagateOrNot.DontPropagate));
                        break;
                    case "j_kao" when head == null:
                        var t = pose->AccessBoneModelSpace(i, hkaPose.PropagateOrNot.DontPropagate);
                        head = Translation(t);
                        headRot = Quaternion.Normalize(new Quaternion(t->Rotation.X, t->Rotation.Y, t->Rotation.Z, t->Rotation.W));
                        headRefRot = ReferenceModelRotation(hk, i);
                        break;
                }
            }
        }

        if (head == null && (eyeL == null || eyeR == null))
            return false;

        // Direction in model space: the head's current rotation relative to its bind pose, applied to model-forward (+Z).
        var forwardModel = Vector3.UnitZ;
        if (Plugin.Config.FollowHeadRotation && head != null)
            forwardModel = Vector3.Transform(Vector3.UnitZ, headRot * Quaternion.Inverse(headRefRot));

        dir = Vector3.TransformNormal(forwardModel, modelMatrix);
        if (dir.LengthSquared() < 1e-8f)
            return false;
        dir = Vector3.Normalize(dir);

        if (Plugin.Config.PitchOffset != 0f)
        {
            var right = Vector3.Cross(Vector3.UnitY, dir);
            if (right.LengthSquared() > 1e-6f)
            {
                right = Vector3.Normalize(right);
                // Rotating about "right" by a negative angle tilts the forward vector upwards.
                var pitch = Quaternion.CreateFromAxisAngle(right, -Plugin.Config.PitchOffset * MathF.PI / 180f);
                dir = Vector3.Normalize(Vector3.Transform(dir, pitch));
            }
        }

        if (eyeL != null && eyeR != null)
        {
            eye = Vector3.Transform((eyeL.Value + eyeR.Value) * 0.5f, modelMatrix);
        }
        else
        {
            // No face skeleton loaded: approximate the eyes from the head bone (model-space offsets, so they scale with the character).
            var headModel = head!.Value + new Vector3(0, 0.08f, 0) + forwardModel * 0.08f;
            eye = Vector3.Transform(headModel, modelMatrix);
        }

        return true;
    }

    /// <summary>Model-space to world-space matrix, as Brio builds it for its bone overlay.</summary>
    private static Matrix4x4 ModelToWorld(CharacterBase* cb)
    {
        var obj = &cb->DrawObject.Object;
        var scaleFactor = *(float*)((byte*)cb + ScaleFactor1Offset) * *(float*)((byte*)cb + ScaleFactor2Offset);
        if (!float.IsFinite(scaleFactor) || scaleFactor <= 0f)
            scaleFactor = 1f;

        var scale = new Vector3(obj->Scale.X, obj->Scale.Y, obj->Scale.Z) * scaleFactor;
        var rot = Quaternion.Normalize(new Quaternion(obj->Rotation.X, obj->Rotation.Y, obj->Rotation.Z, obj->Rotation.W));

        var m = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rot);
        m.M41 = obj->Position.X;
        m.M42 = obj->Position.Y;
        m.M43 = obj->Position.Z;
        return m;
    }

    /// <summary>First non-null Havok pose of a partial skeleton (Brio's "best pose").</summary>
    private static hkaPose* BestPose(FFXIVClientStructs.FFXIV.Client.Graphics.Render.PartialSkeleton* partial)
    {
        for (var i = 0; i < 4; i++)
        {
            var pose = partial->GetHavokPose(i);
            if (pose != null)
                return pose;
        }
        return null;
    }

    private static Vector3 Translation(FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf* t)
        => new(t->Translation.X, t->Translation.Y, t->Translation.Z);

    /// <summary>Model-space rotation of a bone in the skeleton's reference (bind) pose.</summary>
    private static Quaternion ReferenceModelRotation(hkaSkeleton* skeleton, int bone)
    {
        var rot = Quaternion.Identity;
        var guard = 0;
        for (var i = bone; i >= 0 && i < skeleton->ReferencePose.Length && guard++ < 512; i = skeleton->ParentIndices[i])
        {
            var q = skeleton->ReferencePose[i].Rotation;
            rot = new Quaternion(q.X, q.Y, q.Z, q.W) * rot;
        }
        return Quaternion.Normalize(rot);
    }
}
